using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Audio;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Library;

/// <summary>One song file's read: its tags (cleaned), how the read ended, whether it needed more than the first read, and the bytes read.</summary>
internal sealed record SongTagFileResult(SongTags? Tags, VorbisReadOutcome Outcome, bool Grown, int BytesRead);

/// <summary>
/// Reads the library's song tags in the background (docs/design/song-tags.md): one pass at a time over every song file,
/// each resolved as seeking and the waveform resolve it (<see cref="SongSource"/>), cached in memory by full path, size
/// and last write, so an unchanged file is never read again. Nothing is written anywhere. <see cref="Request"/>,
/// <see cref="Poll"/> and <see cref="Cancel"/> run on the framework thread and do no IO; all file access is in the pass.
/// Log lines carry counts only, never a path, a name or a tag.
/// </summary>
internal sealed class SongTagStore
{
    private readonly ILogSink log;
    private readonly Func<Func<SongTagIndex?>, Task<SongTagIndex?>> run;
    private readonly Func<string, (long Length, DateTime LastWriteUtc)?> stat;
    private readonly Func<string, SongTagFileResult> read;

    // Background-only (one pass at a time): full path → what that file held at that size and last write.
    private readonly Dictionary<string, (long Length, DateTime LastWriteUtc, SongTags? Tags, VorbisReadOutcome Outcome)> cache =
        new(StringComparer.OrdinalIgnoreCase);

    // Framework thread.
    private Task<SongTagIndex?>? running;
    private CancellationTokenSource? runningCts;
    private (string ModRoot, IReadOnlyList<(string Mod, string Source)> Sources)? queued;
    private bool stopped;

    /// <param name="run">Runs a pass (default <see cref="Task.Run{TResult}(Func{TResult})"/>); tests pass a synchronous or deferred one.</param>
    /// <param name="stat">A file's size and last write; null when it is missing. May throw an IO error.</param>
    /// <param name="read">Reads one file's tags (default <see cref="SongTagFile.Read"/>). May throw an IO error.</param>
    public SongTagStore(ILogSink log, Func<Func<SongTagIndex?>, Task<SongTagIndex?>>? run = null,
                        Func<string, (long Length, DateTime LastWriteUtc)?>? stat = null, Func<string, SongTagFileResult>? read = null)
    {
        this.log = log;
        this.run = run ?? Task.Run;
        this.stat = stat ?? StatFile;
        this.read = read ?? SongTagFile.Read;
    }

    /// <summary>The last finished pass's tags (framework thread); empty until one finishes.</summary>
    public SongTagIndex Current { get; private set; } = SongTagIndex.Empty;

    internal Task? Running => running;

    /// <summary>A pass over this library's song files: queued (never started here), and a running pass is cancelled.</summary>
    public void Request(string modRoot, SongLibrary library)
    {
        if (stopped) return;
        queued = (modRoot, library.SongSources());
        runningCts?.Cancel();   // stale: it stops at its next file and never publishes
    }

    /// <summary>
    /// Publishes a finished pass that wasn't cancelled, then starts a queued pass when none runs, and publishes that one
    /// at once if the runner already finished it (a synchronous runner). True when <see cref="Current"/> changed.
    /// </summary>
    public bool Poll()
    {
        bool changed = Drain();
        if (running == null && queued is { } q && !stopped)
        {
            queued = null;
            runningCts = new CancellationTokenSource();
            var token = runningCts.Token;
            try { running = run(() => Pass(q.ModRoot, q.Sources, token)); }
            catch (InvalidOperationException) { running = Task.FromResult<SongTagIndex?>(null); }   // a runner that can't start: nothing published
            changed |= Drain();
        }
        return changed;
    }

    /// <summary>For unload, and final: cancels the running pass, drops a queued one, and starts none again. Returns the running task.</summary>
    public Task? Cancel()
    {
        stopped = true;
        queued = null;
        runningCts?.Cancel();
        return running;
    }

    private bool Drain()
    {
        if (running is not { IsCompleted: true } done) return false;
        running = null;
        bool cancelled = runningCts?.IsCancellationRequested ?? true;
        runningCts?.Dispose();   // its pass has finished: nothing reads it any more
        runningCts = null;
        if (done.IsFaulted) log.Debug("[Pickles] Song tags: the pass failed (" + done.Exception!.GetBaseException().GetType().Name + ").");
        if (cancelled || stopped || !done.IsCompletedSuccessfully || done.Result is not { } index) return false;
        if (index.SameAs(Current)) return false;
        Current = index;
        return true;
    }

    // Background. Every file access of the store happens here.
    private SongTagIndex? Pass(string modRoot, IReadOnlyList<(string Mod, string Source)> sources, CancellationToken token)
    {
        var found = new Dictionary<(string Mod, string Source), SongTags>(SongTagIndex.KeyComparer);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int files = 0, tagged = 0, readCount = 0, reused = 0, noTags = 0, overCap = 0, grown = 0, ioErrors = 0;
        foreach (var (mod, source) in sources)
        {
            if (token.IsCancellationRequested) return null;
            files++;
            SongTags? tags = null;
            VorbisReadOutcome outcome = VorbisReadOutcome.NoTags;
            try
            {
                // A bad path, outside the mod folder or through a link (TryResolve catches path errors itself): no tags.
                if (!SongSource.TryResolve(modRoot, mod, source, out string full)) { noTags++; continue; }
                (long Length, DateTime LastWriteUtc)? s;
                try { s = stat(full); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ioErrors++;
                    tags = CarryForward(full, visited);
                    continue;
                }
                if (s is not { } now) { noTags++; continue; }   // missing: no tags, nothing kept
                visited.Add(full);
                if (cache.TryGetValue(full, out var hit) && hit.Length == now.Length && hit.LastWriteUtc == now.LastWriteUtc)
                {
                    reused++;
                    (tags, outcome) = (hit.Tags, hit.Outcome);
                }
                else
                {
                    SongTagFileResult r;
                    try { r = read(full); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        ioErrors++;   // locked mid-save: keep what it had, read it again next time
                        tags = CarryForward(full, visited);
                        continue;
                    }
                    readCount++;
                    if (r.Grown) grown++;
                    (tags, outcome) = (r.Tags, r.Outcome);
                    cache[full] = (now.Length, now.LastWriteUtc, tags, outcome);
                }
                if (tags != null) tagged++;
                else if (outcome == VorbisReadOutcome.OverCap) overCap++;
                else noTags++;
            }
            finally
            {
                if (tags != null) found[(mod, source)] = tags;
            }
        }
        if (token.IsCancellationRequested) return null;
        var stale = new List<string>();
        foreach (var k in cache.Keys)
            if (!visited.Contains(k)) stale.Add(k);
        foreach (var k in stale) cache.Remove(k);   // memory stays bounded by the current library
        log.Debug($"[Pickles] Song tags: {files} files, {tagged} tagged, {readCount} read, {reused} reused, {noTags} without tags, "
                  + $"{overCap} over the size cap, {grown} needed a longer read, {ioErrors} read errors.");
        return new SongTagIndex(found);
    }

    // An IO error: the file keeps the tags it had (not pruned, no new size or last write, so it is read again next pass).
    private SongTags? CarryForward(string full, HashSet<string> visited)
    {
        if (!cache.TryGetValue(full, out var hit)) return null;
        visited.Add(full);
        return hit.Tags;
    }

    private static (long Length, DateTime LastWriteUtc)? StatFile(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
    }
}

/// <summary>
/// One song file's tags, read in growing steps into one pooled buffer: the first <see cref="VorbisCommentReader.FirstReadBytes"/>,
/// then as far as the parsed pages need (the editor's tags come after any cover art), never past the reader's cap or
/// <see cref="VorbisCommentReader.MaxReadBytes"/>. The handle shares write and delete, so the editor's saves are never blocked.
/// </summary>
internal static class SongTagFile
{
    private const FileShare Sharing = FileShare.ReadWrite | FileShare.Delete;

    public static SongTagFileResult Read(string fullPath)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, Sharing, 1, FileOptions.None);
        int size = (int)Math.Min(fs.Length, VorbisCommentReader.MaxReadBytes);
        if (size <= 0) return new SongTagFileResult(null, VorbisReadOutcome.NoTags, false, 0);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            int bytesRead = Fill(fs, buffer, 0, Math.Min(size, VorbisCommentReader.FirstReadBytes));
            bool grown = false;
            while (true)
            {
                // Only what was read: a pooled buffer is larger and holds an earlier file's bytes.
                var outcome = VorbisCommentReader.TryRead(buffer.AsSpan(0, bytesRead), out string? title, out string? artist, out int want);
                if (outcome != VorbisReadOutcome.NoTags || want <= bytesRead || bytesRead >= size)
                {
                    var tags = outcome == VorbisReadOutcome.Tagged ? SongTags.From(title, artist) : null;
                    if (outcome == VorbisReadOutcome.Tagged && tags == null) outcome = VorbisReadOutcome.NoTags;
                    return new SongTagFileResult(tags, outcome, grown, bytesRead);
                }
                int target = Math.Min(size, want);   // the reader's step: at least 64 KB more, never past its cap
                int asked = target - bytesRead;
                int got = Fill(fs, buffer, bytesRead, asked);
                grown = true;
                bytesRead += got;
                if (got < asked) size = bytesRead;   // the file got shorter: parse what is there, once more
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static int Fill(Stream s, byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buffer, offset + total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }
}
