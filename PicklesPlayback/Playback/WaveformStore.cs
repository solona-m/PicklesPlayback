using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Playback;

/// <summary>How a lookup ended.</summary>
internal enum WaveformOutcome { Found, NoFile, Invalid, ReadError, Changed, Fault, UnsafeSource, TooBig, Cancelled }

/// <summary>A finished lookup. <see cref="Final"/>: nothing the editor writes can change it, so no recheck.</summary>
internal sealed record WaveformLookupResult(WaveformOutcome Outcome, WaveformEnvelope? Envelope = null, bool Final = false,
                                            string? Detail = null)
{
    public static WaveformLookupResult Retry(WaveformOutcome outcome, string? detail = null) => new(outcome, Detail: detail);
    public static WaveformLookupResult Stop(WaveformOutcome outcome) => new(outcome, Final: true);
}

/// <summary>
/// Finds the playing song's envelope in the editor's waveform folder (docs/design/waveform.md, the reader): picks the
/// song's .scd by the contract's rule, hashes it, and reads <c>&lt;sha256&gt;.json</c>. <see cref="Get"/> runs on the UI
/// thread and only reads state; all IO is one background lookup at a time. A hash is cached per (path, size, last
/// write), so rechecks while the editor works never re-hash an unchanged file. Handles are short: the editor can't
/// replace a file we hold open. Log lines never carry a path, a name, a hash or an exception's message.
/// </summary>
internal sealed class WaveformStore : IWaveformSource, IDisposable
{
    public static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(5);
    private const int HashChunk = 1024 * 1024;
    private const FileShare Sharing = FileShare.ReadWrite | FileShare.Delete;   // never block the editor's writes

    private readonly string? directory;
    private readonly IClock clock;
    private readonly ILogSink log;
    private readonly Func<Func<WaveformLookupResult>, Task<WaveformLookupResult>> run;
    private readonly long maxSourceBytes;
    private readonly Func<string, (long Length, DateTime LastWriteUtc)> stat;
    private readonly int maxCachedHashes;
    private readonly Action? onOpened;
    private readonly CancellationTokenSource root = new();   // cancelled on Dispose, never disposed: a lookup may still read it

    // Background-only (one lookup at a time): full path → the hash of the bytes it had at that size and last write.
    private readonly Dictionary<string, (long Length, DateTime LastWriteUtc, string Hash)> hashes = new(StringComparer.OrdinalIgnoreCase);

    // UI thread.
    private Song? lastSong;
    private string? lastRoot;
    private Key? key;
    private bool started, answered, finalMiss;
    private WaveformEnvelope? envelope;
    private TimeSpan? nextCheckAt;
    private Task<WaveformLookupResult>? running;
    private Key? runningKey;
    private CancellationTokenSource? runningCts;
    private (Key? Key, WaveformOutcome Outcome, string? Detail)? lastLogged;
    private bool disposed;
    private int hashCount;

    private readonly record struct Key(string ModRoot, string ModDirectory, string Source);

    public WaveformStore(string? directory, IClock clock, ILogSink log,
                         Func<Func<WaveformLookupResult>, Task<WaveformLookupResult>>? run = null,
                         long maxSourceBytes = SongSource.MaxBytes,
                         Func<string, (long Length, DateTime LastWriteUtc)>? stat = null,
                         int maxCachedHashes = 512, Action? onOpened = null)
    {
        this.directory = directory;
        this.clock = clock;
        this.log = log;
        this.run = run ?? Task.Run;
        this.maxSourceBytes = maxSourceBytes;
        this.stat = stat ?? StatFile;
        this.maxCachedHashes = Math.Max(1, maxCachedHashes);
        this.onOpened = onOpened;
        if (directory == null) log.Debug("[Pickles] Waveform: no Documents folder, so no waveforms.");
    }

    /// <summary><c>Documents\Pickles Playlist Editor\waveforms</c>, or null when there's no Documents folder.</summary>
    public static string? DefaultDirectory()
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrEmpty(docs) ? null : Path.Combine(docs, "Pickles Playlist Editor", "waveforms");
    }

    internal Task? Running => running;
    internal int HashCount => Volatile.Read(ref hashCount);
    internal CancellationToken RunningToken => runningCts?.Token ?? CancellationToken.None;

    public WaveformLookup Get(Song? song, string? modRoot)
    {
        if (disposed || directory == null) return default;
        try
        {
            Drain();
            if (!ReferenceEquals(song, lastSong) || !ReferenceEquals(modRoot, lastRoot))
            {
                lastSong = song;
                lastRoot = modRoot;
                var next = KeyOf(song, modRoot);
                if (next != key)   // by value: a rescan's new Song with the same file resets nothing
                {
                    key = next;
                    envelope = null;
                    started = answered = false;
                    finalMiss = next == null;
                    nextCheckAt = null;
                    runningCts?.Cancel();   // a stale lookup stops at its next chunk; the new one starts once it's done
                }
            }
            if (running == null && key != null && !finalMiss && envelope == null
                && (!started || (nextCheckAt is { } due && clock.Now >= due)))
                Start(key.Value);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or AggregateException)
        {
            log.Debug("[Pickles] Waveform: lookup state error (" + e.GetType().Name + ").");
        }
        return new WaveformLookup(envelope, key != null && envelope == null && !answered);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        root.Cancel();
    }

    private static Key? KeyOf(Song? song, string? modRoot)
    {
        if (song == null || modRoot == null) return null;
        string? source = SongSource.PickSource(song.SongFiles);
        return source == null ? null : new Key(modRoot, song.Key.ModDirectory, source);
    }

    private void Start(Key k)
    {
        started = true;
        nextCheckAt = null;
        runningKey = k;
        runningCts = CancellationTokenSource.CreateLinkedTokenSource(root.Token);
        var token = runningCts.Token;
        try { running = run(() => Lookup(k, token)); }
        catch (Exception e) when (e is InvalidOperationException or OutOfMemoryException) { running = Task.FromException<WaveformLookupResult>(e); }
    }

    private void Drain()
    {
        if (running is not { IsCompleted: true } done) return;
        running = null;
        var cts = runningCts;
        runningCts = null;
        var k = runningKey;
        runningKey = null;
        bool cancelled = cts?.IsCancellationRequested ?? false;
        cts?.Dispose();   // its task has finished: nothing reads it any more
        WaveformLookupResult result = done.Status switch
        {
            TaskStatus.RanToCompletion => done.Result,
            TaskStatus.Canceled => new WaveformLookupResult(WaveformOutcome.Cancelled),
            _ => WaveformLookupResult.Retry(WaveformOutcome.Fault, done.Exception?.GetBaseException().GetType().Name),
        };
        if (cancelled || result.Outcome == WaveformOutcome.Cancelled || k != key) return;   // stale: neither applied nor logged
        answered = true;
        if (result.Outcome == WaveformOutcome.Found) envelope = result.Envelope;
        else if (result.Final) finalMiss = true;
        else nextCheckAt = clock.Now + RecheckInterval;
        Log(result);
    }

    private void Log(WaveformLookupResult r)
    {
        var entry = (key, r.Outcome, r.Detail);
        if (lastLogged == entry) return;   // rechecks with the same answer add nothing
        lastLogged = entry;
        string detail = r.Detail != null ? " (" + r.Detail + ")" : "";
        string text = r.Outcome switch
        {
            WaveformOutcome.Found => "found the song's waveform.",
            WaveformOutcome.NoFile => "the editor hasn't written this song's waveform yet.",
            WaveformOutcome.Invalid => "the song's waveform file isn't usable" + detail + ".",
            WaveformOutcome.ReadError => "couldn't read the song's file" + detail + ".",
            WaveformOutcome.Changed => "the song's file changed while it was read.",
            WaveformOutcome.Fault => "the lookup failed" + detail + ".",
            WaveformOutcome.UnsafeSource => "the song's file is outside its mod folder or behind a link.",
            WaveformOutcome.TooBig => "the song's file is too big to hash.",
            _ => "no waveform for this song.",
        };
        string line = "[Pickles] Waveform: " + text;
        if (r.Outcome == WaveformOutcome.Invalid) log.Info(line);
        else log.Debug(line);
    }

    // Background. Every file access of the store happens here.
    private WaveformLookupResult Lookup(Key k, CancellationToken token)
    {
        try
        {
            if (!SongSource.TryResolve(k.ModRoot, k.ModDirectory, k.Source, out string full))
                return WaveformLookupResult.Stop(WaveformOutcome.UnsafeSource);
            var s1 = stat(full);
            string hash;
            if (hashes.TryGetValue(full, out var cached) && cached.Length == s1.Length && cached.LastWriteUtc == s1.LastWriteUtc)
                hash = cached.Hash;
            else
            {
                if (s1.Length > maxSourceBytes) return WaveformLookupResult.Stop(WaveformOutcome.TooBig);
                byte[] digest;
                using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, Sharing, 4096, FileOptions.SequentialScan))
                {
                    onOpened?.Invoke();
                    if (fs.Length != s1.Length) return WaveformLookupResult.Retry(WaveformOutcome.Changed);
                    digest = Hash(fs, token);
                    Interlocked.Increment(ref hashCount);
                }
                var s2 = stat(full);   // taken from the path after the handle closed: a replace at any point shows here
                if (s2 != s1) return WaveformLookupResult.Retry(WaveformOutcome.Changed);
                hash = Convert.ToHexStringLower(digest);
                if (hashes.Count >= maxCachedHashes) hashes.Clear();
                hashes[full] = (s1.Length, s1.LastWriteUtc, hash);
            }
            token.ThrowIfCancellationRequested();
            string json = Path.Combine(directory!, hash + ".json");
            if (!File.Exists(json)) return WaveformLookupResult.Retry(WaveformOutcome.NoFile);
            var bytes = ReadCapped(json, WaveformEnvelope.MaxFileBytes);
            if (bytes == null) return WaveformLookupResult.Retry(WaveformOutcome.Invalid, nameof(WaveformProblem.TooBig));
            var env = WaveformEnvelope.Parse(bytes, out var problem);   // the file is already closed
            return env != null ? new WaveformLookupResult(WaveformOutcome.Found, env)
                               : WaveformLookupResult.Retry(WaveformOutcome.Invalid, problem.ToString());
        }
        catch (OperationCanceledException) { return new WaveformLookupResult(WaveformOutcome.Cancelled); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return WaveformLookupResult.Retry(WaveformOutcome.ReadError, e.GetType().Name);
        }
    }

    private static byte[] Hash(FileStream fs, CancellationToken token)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[HashChunk];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int n = fs.Read(buffer, 0, buffer.Length);
            if (n <= 0) break;
            sha.AppendData(buffer, 0, n);
        }
        return sha.GetHashAndReset();
    }

    /// <summary>The whole file in memory, its handle closed on return; null when over <paramref name="cap"/> bytes.</summary>
    internal static byte[]? ReadCapped(string path, int cap)
    {
        var buffer = new byte[cap + 1];
        int total = 0;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, Sharing))
        {
            int n;
            while (total < buffer.Length && (n = fs.Read(buffer, total, buffer.Length - total)) > 0) total += n;
        }
        return total > cap ? null : buffer.AsSpan(0, total).ToArray();
    }

    private static (long Length, DateTime LastWriteUtc) StatFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException();
        return (info.Length, info.LastWriteTimeUtc);
    }
}
