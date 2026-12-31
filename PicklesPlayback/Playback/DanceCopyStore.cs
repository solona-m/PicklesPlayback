using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.TitleVfx;

namespace PicklesPlayback.Playback;

/// <summary>A dance file's copy that also calls the DJ mod's effects (<see cref="DjEffects"/>), as full paths.</summary>
/// <param name="File">Null: it needs none (it makes the calls itself), or none could be made (<paramref name="Failed"/>).</param>
/// <param name="WithoutWings">For a Step Dance file: the one for when that emote's shared timeline calls the wings.</param>
internal sealed record DanceCopy(string? File, string? WithoutWings = null, bool Failed = false)
{
    public static readonly DanceCopy NotNeeded = new((string?)null), CantMake = new(null, Failed: true);

    public bool Is(string file) => string.Equals(file, File, StringComparison.OrdinalIgnoreCase) || string.Equals(file, WithoutWings, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Makes the copies of the queue's dances that lack the DJ mod's effect calls, in the background (docs/design/dances-and-vfx.md,
/// "The DJ mod's effects on other dances"). They live in a <c>Cue-cumber dance</c> folder in Penumbra's mod folder, so sync plugins
/// share them, and are named by their content: the same dance is the same file for every song and session. Nothing here deletes
/// one that may be mapped, also by a second game client: only those unused for a week are swept. A mod's own file is only read,
/// under the rules seeking uses. <see cref="Request"/>, <see cref="Poll"/>, <see cref="Of"/>, <see cref="SweepLeftovers"/> and
/// <see cref="Cancel"/> run on the framework thread and do no IO. Log lines carry counts only.
/// </summary>
internal sealed class DanceCopyStore
{
    public const string FolderName = "Cue-cumber dance";
    private const string Prefix = "dance-", Ext = ".pap", PartExt = ".part";
    public const long MaxSourceBytes = 32L << 20, MaxSessionBytes = 512L << 20;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60), Unused = TimeSpan.FromDays(7), Stale = TimeSpan.FromHours(12);

    private sealed record Known(long Length, DateTime LastWriteUtc, bool Step, DanceCopy Copy, DateTime? RetryAt = null);

    private readonly ILogSink log;
    private readonly Func<Func<Dictionary<(string Mod, string Source), DanceCopy>?>, Task<Dictionary<(string Mod, string Source), DanceCopy>?>> run;
    private readonly Func<DateTime> utcNow;
    private readonly long maxSource, maxSession;
    private readonly int maxPathBytes;

    // Background only, one pass at a time.
    private readonly Dictionary<string, Known> cache = new(StringComparer.OrdinalIgnoreCase);   // by the source's full path; a dance may come back
    private readonly HashSet<string> swept = new(StringComparer.OrdinalIgnoreCase);
    private long written;

    // Framework thread.
    private Dictionary<(string Mod, string Source), DanceCopy> current = new(DanceMusicStore.KeyComparer);
    private Task<Dictionary<(string Mod, string Source), DanceCopy>?>? running;
    private (string ModRoot, IReadOnlyList<(string Mod, string Source, bool Step)> Files)? queued;
    private string? sweepRoot;
    private readonly CancellationTokenSource stop = new();

    /// <param name="run">Runs a pass (default: a worker); tests pass a synchronous or deferred one.</param>
    public DanceCopyStore(ILogSink log, Func<Func<Dictionary<(string Mod, string Source), DanceCopy>?>, Task<Dictionary<(string Mod, string Source), DanceCopy>?>>? run = null,
                          Func<DateTime>? utcNow = null, long maxSource = MaxSourceBytes, long maxSession = MaxSessionBytes, int maxPathBytes = TitleVfxFileStore.MaxPathBytes)
    {
        this.log = log;
        this.run = run ?? Task.Run;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        (this.maxSource, this.maxSession, this.maxPathBytes) = (maxSource, maxSession, maxPathBytes);
    }

    /// <summary>A dance file's copy, or null: not ready yet.</summary>
    public DanceCopy? Of(string mod, string source) => current.GetValueOrDefault((mod, source));

    /// <summary>The files to have copies of from now on, the most urgent first. Step: it is a Step Dance's loop. A running pass finishes first.</summary>
    public void Request(string modRoot, IReadOnlyList<(string Mod, string Source, bool Step)> files)
    {
        if (!stop.IsCancellationRequested) queued = (modRoot, files);
    }

    /// <summary>Clears copies unused for a week, once per root; no request or result is lost.</summary>
    public void SweepLeftovers(string modRoot) => sweepRoot = modRoot;

    /// <summary>Publishes a finished pass and starts what is due.</summary>
    public void Poll()
    {
        Drain();
        if (running != null || stop.IsCancellationRequested) return;
        var token = stop.Token;
        if (queued is { } q)
        {
            queued = null;
            running = run(() => Pass(q.ModRoot, q.Files, token));
        }
        else if (sweepRoot is { } root)
        {
            sweepRoot = null;
            running = run(() => { Sweep(root, new HashSet<string>()); return null; });
        }
        Drain();
    }

    /// <summary>For unload, and final. Returns the running task. The copies stay: they may still be mapped.</summary>
    public Task? Cancel()
    {
        queued = null;
        stop.Cancel();
        return running;
    }

    private void Drain()
    {
        if (running is not { IsCompleted: true } done) return;
        running = null;
        if (done.IsFaulted) log.Debug("[Pickles] Dance copies: the pass failed (" + done.Exception!.GetBaseException().GetType().Name + ").");
        if (!stop.IsCancellationRequested && done.IsCompletedSuccessfully && done.Result is { } made) current = made;
    }

    // ------------------------------------------------------------------ background: every file access happens below

    private Dictionary<(string Mod, string Source), DanceCopy>? Pass(string modRoot, IReadOnlyList<(string Mod, string Source, bool Step)> files, CancellationToken token)
    {
        var made = new Dictionary<(string Mod, string Source), DanceCopy>(DanceMusicStore.KeyComparer);
        long before = written;
        try
        {
            foreach (var (mod, source, step) in files)
            {
                token.ThrowIfCancellationRequested();
                made[(mod, source)] = Copy(modRoot, mod, source, step, token);
            }
        }
        catch (OperationCanceledException) { return null; }
        Sweep(modRoot, made.Values.SelectMany(c => new[] { c.File, c.WithoutWings }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase));
        log.Debug($"[Pickles] Dance copies: {files.Count} dance files, {made.Values.Count(c => c.File != null)} with a copy, {made.Values.Count(c => c.Failed)} without one they need, {(written - before) >> 10} KB written.");
        return made;
    }

    private DanceCopy Copy(string modRoot, string mod, string source, bool step, CancellationToken token)
    {
        string full = "";
        long length = 0;
        DateTime changed = default;
        DanceCopy Keep(DanceCopy copy, DateTime? retryAt = null)
        {
            cache[full] = new Known(length, changed, step, copy, retryAt);
            return copy;
        }
        try
        {
            if (!SongSource.TryResolve(modRoot, mod, source, out full) || new FileInfo(full) is not { Exists: true } info) return DanceCopy.CantMake;
            (length, changed) = (info.Length, info.LastWriteTimeUtc);
            if (cache.TryGetValue(full, out var k) && k.Length == length && k.LastWriteUtc == changed && (k.Step || !step)
                && !(k.RetryAt <= utcNow()) && new[] { k.Copy.File, k.Copy.WithoutWings }.OfType<string>().All(Touch))
                return k.Copy;
            if (DjEffects.HasSlots(new TmbTimeline(PapFile.ReadTimeline(full)))) return Keep(DanceCopy.NotNeeded);   // often: without reading the animation
            if (length > maxSource) return Keep(DanceCopy.CantMake);
            token.ThrowIfCancellationRequested();
            var pap = PapFile.Parse(Read(full));
            var timeline = pap.Timeline;
            if (DjEffects.AddTo(timeline, wings: true) is not { } with) return Keep(DanceCopy.NotNeeded);
            string file = Save(modRoot, pap.WithTimeline(with), token);
            return Keep(new DanceCopy(file, step ? Save(modRoot, pap.WithTimeline(DjEffects.AddTo(timeline, wings: false)!), token) : null));
        }
        catch (WingFormatException) { return Keep(DanceCopy.CantMake); }   // until the file changes
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Dance copies: one couldn't be made: " + e.GetType().Name);
            return full.Length == 0 ? DanceCopy.CantMake : Keep(DanceCopy.CantMake, utcNow() + RetryAfter);
        }
    }

    private byte[] Read(string full)
    {
        using var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (s.Length > maxSource) throw new WingFormatException("too large");
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    private string Save(string modRoot, byte[] bytes, CancellationToken token)
    {
        string dir = Path.Combine(modRoot, FolderName), file = Path.Combine(dir, Prefix + Name(bytes) + Ext);
        string part = Path.ChangeExtension(file, "." + Guid.NewGuid().ToString("N") + PartExt);
        if (Encoding.UTF8.GetByteCount(part) >= maxPathBytes) throw new WingFormatException("the copy's path is too long");
        if (!SeekFileStore.FolderUsable(dir, checkMeta: true)) throw new IOException();
        if (Holds(file, bytes) && Touch(file)) return file;
        if (written + bytes.Length > maxSession)   // until the plugin loads again; a copy that is there already costs nothing
        {
            log.Debug("[Pickles] Dance copies: the session's limit is reached.");
            throw new WingFormatException("the session's limit is reached");
        }
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(dir);
        if (!SeekFileStore.FolderUsable(dir, checkMeta: true)) throw new IOException();   // made into a link (or a mod) since
        try
        {
            File.WriteAllBytes(part, bytes);
            written += bytes.Length;
            File.Move(part, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(part); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { /* swept in a week */ }
            if (!Holds(file, bytes)) throw;   // else another game client made the same one meanwhile
        }
        return file;
    }

    private static string Name(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes))[..24];

    private static bool Holds(string file, byte[] bytes) =>
        new FileInfo(file) is { Exists: true } i && (i.Attributes & FileAttributes.ReparsePoint) == 0 && i.Length == bytes.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes);

    // It is there; and still in use, for the sweep. Rarely written: sync plugins read a file again when its time changes.
    private bool Touch(string file)
    {
        if (new FileInfo(file) is not { Exists: true } i) return false;
        try { if (utcNow() - i.LastWriteTimeUtc > Stale) File.SetLastWriteTimeUtc(file, utcNow()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* made again if it is swept */ }
        return true;
    }

    private void Sweep(string modRoot, IReadOnlySet<string> wanted)
    {
        if (string.IsNullOrWhiteSpace(modRoot) || !swept.Add(Path.TrimEndingDirectorySeparator(modRoot))) return;
        try
        {
            string dir = Path.Combine(modRoot, FolderName);
            if (!Directory.Exists(dir) || !SeekFileStore.FolderUsable(dir, checkMeta: true)) return;
            foreach (string f in Directory.GetFiles(dir, Prefix + "*").Where(f => Path.GetExtension(f).ToLowerInvariant() is Ext or PartExt && !wanted.Contains(f)))
                if (utcNow() - File.GetLastWriteTimeUtc(f) > Unused)
                    try { File.Delete(f); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use: the next session tries again */ }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Dance copies: old ones couldn't be cleared: " + e.GetType().Name);
        }
    }
}
