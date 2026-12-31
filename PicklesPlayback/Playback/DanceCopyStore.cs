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

    /// <summary>The copy again, standing at a venue's booth. Null: not ready yet.</summary>
    public DanceMove? Move { get; init; }

    public bool Is(string file) => Same(file, File) || Same(file, WithoutWings) || IsMoved(file);
    public bool IsMoved(string file) => Same(file, Move?.File) || Same(file, Move?.WithoutWings);
    public bool IsWithoutWings(string file) => Same(file, WithoutWings) || Same(file, Move?.WithoutWings);

    /// <summary>The file to play; the unmoved one where there is no moved one.</summary>
    public string? Pick(bool moved, bool withoutWings) => (moved ? withoutWings ? Move?.WithoutWings : Move?.File : null) ?? (withoutWings ? WithoutWings : File);

    /// <summary>
    /// The file for a dance path, and whether the dance goes on with it. The place at a booth is chosen when a dance starts: another
    /// file would start one that goes on again, and the song. It follows the booth only when the loop starts again anyway.
    /// </summary>
    /// <param name="now">What the path has now.</param>
    /// <param name="restarts">The loop starts again whatever is chosen.</param>
    public (string File, bool GoesOn) Choose(string? now, bool restarts, bool venue, bool withoutWings, Func<string, bool> exists)
    {
        string At(bool booth) => Pick(booth, withoutWings) is { } f && (!booth || exists(f)) ? f : Pick(false, withoutWings)!;
        if (restarts || now == null || !Is(now)) return (At(venue), false);
        string same = At(IsMoved(now));
        return Same(same, now) ? (same, true) : (At(venue), false);   // the wings variant changes, or the file is gone
    }

    private static bool Same(string file, string? own) => string.Equals(file, own, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What became of moving a <see cref="DanceCopy"/> to a venue's booth (<see cref="DanceFit"/>).</summary>
/// <param name="File">There for Moved; also when only the variant without the wings, asked for later, couldn't be made.</param>
internal sealed record DanceMove(MoveOutcome Outcome, string? File = null, string? WithoutWings = null);

/// <summary>
/// Makes the copies of the queue's dances that lack the DJ mod's effect calls, in the background (docs/design/dances-and-vfx.md,
/// "The DJ mod's effects on other dances"). They live in a <c>Cue-cumber dance</c> folder in Penumbra's mod folder, so sync plugins
/// share them, and are named by their content: the same dance is the same file for every song and session. Nothing here deletes
/// one that may be mapped, also by a second game client: only those unused for a week are swept. A mod's own file is only read,
/// under the rules seeking uses. Once a pass is done, its copies are moved to where a venue's booth wants them ("Standing at a
/// venue's booth"), one per run, so a new request never waits for more than one. <see cref="Request"/>, <see cref="Poll"/>, <see cref="Of"/>, <see cref="SweepLeftovers"/> and
/// <see cref="Cancel"/> run on the framework thread and do no IO. Log lines carry counts only.
/// </summary>
internal sealed class DanceCopyStore
{
    public const string FolderName = "Cue-cumber dance";
    private const string Prefix = "dance-", Ext = ".pap", PartExt = ".part";
    public const long MaxSourceBytes = 32L << 20, MaxSessionBytes = 512L << 20, MaxMovedBytes = 256L << 20;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60), Unused = TimeSpan.FromDays(7), Stale = TimeSpan.FromHours(12);

    private sealed record Known(long Length, DateTime LastWriteUtc, bool Step, DanceCopy Copy, DateTime? RetryAt = null);

    private readonly ILogSink log;
    private readonly Func<Func<Dictionary<(string Mod, string Source), DanceCopy>?>, Task<Dictionary<(string Mod, string Source), DanceCopy>?>> run;
    private readonly Func<DateTime> utcNow;
    private readonly long maxSource, maxSession, maxMoved;
    private readonly int maxPathBytes;
    private readonly Action<TimeSpan> wait;

    private sealed class LimitReachedException : Exception;

    // Background only, one run at a time.
    private readonly Dictionary<string, Known> cache = new(StringComparer.OrdinalIgnoreCase);   // by the source's full path; a dance may come back
    private readonly HashSet<string> swept = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DanceMove Move, DateTime? RetryAt)> moves = new(StringComparer.OrdinalIgnoreCase);   // by the unmoved copy's path
    private long written, writtenMoved;

    // Framework thread.
    private Dictionary<(string Mod, string Source), DanceCopy> current = new(DanceMusicStore.KeyComparer);
    private Task<Dictionary<(string Mod, string Source), DanceCopy>?>? running;
    private (string ModRoot, IReadOnlyList<(string Mod, string Source, bool Step)> Files)? queued;
    private (string ModRoot, IReadOnlyList<(string Mod, string Source, bool Step)> Files)? asked;   // the last pass's: what to move, in its order
    private bool mayMove;   // results came since nothing was left to move: a long queue isn't searched every frame
    private string? sweepRoot;
    private readonly CancellationTokenSource stop = new();

    /// <param name="run">Runs a pass (default: a worker); tests pass a synchronous or deferred one.</param>
    public DanceCopyStore(ILogSink log, Func<Func<Dictionary<(string Mod, string Source), DanceCopy>?>, Task<Dictionary<(string Mod, string Source), DanceCopy>?>>? run = null,
                          Func<DateTime>? utcNow = null, long maxSource = MaxSourceBytes, long maxSession = MaxSessionBytes, int maxPathBytes = TitleVfxFileStore.MaxPathBytes,
                          long maxMoved = MaxMovedBytes, Action<TimeSpan>? wait = null)
    {
        this.wait = wait ?? (t => stop.Token.WaitHandle.WaitOne(t));
        this.log = log;
        this.run = run ?? Task.Run;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        (this.maxSource, this.maxSession, this.maxPathBytes, this.maxMoved) = (maxSource, maxSession, maxPathBytes, maxMoved);
    }

    /// <summary>A dance file's copy, or null: not ready yet.</summary>
    public DanceCopy? Of(string mod, string source) => current.GetValueOrDefault((mod, source));

    /// <summary>The files to have copies of from now on, the most urgent first. Step: it is a Step Dance's loop. What runs finishes first.</summary>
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
            asked = q;
            running = run(() => Pass(q.ModRoot, q.Files, token));
        }
        else if (sweepRoot is { } root)
        {
            sweepRoot = null;
            running = run(() => { Sweep(root, new HashSet<string>()); return null; });
        }
        else if (mayMove && asked is { } a)
        {
            var all = current;   // replaced, never changed
            if (a.Files.Select(f => Of(f.Mod, f.Source)).FirstOrDefault(c => c is { File: not null } && (c.Move == null || !Fits(c.Move, c))) is { } copy) running = run(() => MoveOne(a.ModRoot, copy, all, token));
            else mayMove = false;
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
        if (!stop.IsCancellationRequested && done.IsCompletedSuccessfully && done.Result is { } made) (current, mayMove) = (made, true);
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
                var copy = Copy(modRoot, mod, source, step, token);
                made[(mod, source)] = copy.File == null ? copy : copy with { Move = KnownMove(copy) };
            }
        }
        catch (OperationCanceledException) { return null; }
        Sweep(modRoot, made.Values.SelectMany(c => new[] { c.File, c.WithoutWings, c.Move?.File, c.Move?.WithoutWings }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase));
        log.Debug($"[Pickles] Dance copies: {files.Count} dance files, {made.Values.Count(c => c.File != null)} with a copy, {made.Values.Count(c => c.Failed)} without one they need, {made.Values.Count(c => c.Move?.File != null)} also at a booth, {(written - before) >> 10} KB written.");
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
            var pap = PapFile.Parse(Read(full, maxSource));
            var timeline = pap.Timeline;
            if (DjEffects.AddTo(timeline, wings: true) is not { } with) return Keep(DanceCopy.NotNeeded);
            string file = Save(modRoot, pap.WithTimeline(with), ref written, maxSession, token);
            return Keep(new DanceCopy(file, step ? Save(modRoot, pap.WithTimeline(DjEffects.AddTo(timeline, wings: false)!), ref written, maxSession, token) : null));
        }
        catch (Exception e) when (e is WingFormatException or LimitReachedException) { return Keep(DanceCopy.CantMake); }   // until the file changes
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Dance copies: one couldn't be made: " + e.GetType().Name);
            return full.Length == 0 ? DanceCopy.CantMake : Keep(DanceCopy.CantMake, utcNow() + RetryAfter);
        }
    }

    // Null: not tried, or worth another try: its time has come, or a file is gone.
    private DanceMove? KnownMove(DanceCopy copy)
    {
        if (!moves.TryGetValue(copy.File!, out var k)) return null;
        bool again = k.RetryAt <= utcNow();
        if (new[] { k.Move.File, k.Move.WithoutWings }.OfType<string>().All(Touch) && !(again && k.Move.File == null))
            return again ? k.Move with { Outcome = MoveOutcome.Moved } : k.Move;   // so that it doesn't fit
        moves.Remove(copy.File!);
        return null;
    }

    // False: moved before the variant without the wings was asked for. It stays in use until both are there, or a dance on it would start again.
    private static bool Fits(DanceMove move, DanceCopy copy) => move.Outcome != MoveOutcome.Moved || move.WithoutWings != null || copy.WithoutWings == null;

    private Dictionary<(string Mod, string Source), DanceCopy>? MoveOne(string modRoot, DanceCopy copy, Dictionary<(string Mod, string Source), DanceCopy> all, CancellationToken token)
    {
        DanceMove move;
        DateTime? retryAt = null;
        try { move = Moved(modRoot, copy, token); }
        catch (OperationCanceledException) { return null; }
        catch (LimitReachedException) { move = new DanceMove(MoveOutcome.LimitReached); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Debug("[Pickles] Dance copies: one couldn't be moved: " + e.GetType().Name);
            (move, retryAt) = (new DanceMove(MoveOutcome.NotWritten), utcNow() + RetryAfter);
        }
        catch (Exception e)   // whatever else one file causes: the dances after it still get theirs
        {
            if (e is not WingFormatException) log.Debug("[Pickles] Dance copies: one can't be moved: " + e.GetType().Name);
            move = new DanceMove(MoveOutcome.Unreadable);
        }
        if (move.File == null) move = move with { File = copy.Move?.File };
        moves[copy.File!] = (move, retryAt);
        return all.ToDictionary(c => c.Key, c => string.Equals(c.Value.File, copy.File, StringComparison.OrdinalIgnoreCase) && (c.Value.Move == null || Fits(move, c.Value)) ? c.Value with { Move = move } : c.Value,
                                DanceMusicStore.KeyComparer);
    }

    // Moved in the bytes just read, which are this app's own copy. Both variants have the same animation.
    private DanceMove Moved(string modRoot, DanceCopy copy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] bytes = Read(copy.File!, maxSource + PapFile.MaxTimeline);
        var pap = PapFile.Parse(bytes);
        if (pap.Animations > 1) return new DanceMove(MoveOutcome.Unreadable);
        var outcome = DanceFit.Move(bytes.AsSpan(pap.Havok), out _);   // not bytes[..]: that is a copy
        if (outcome != MoveOutcome.Moved) return new DanceMove(outcome);
        string file = Save(modRoot, bytes, ref writtenMoved, maxMoved, token);
        if (string.Equals(file, copy.File, StringComparison.OrdinalIgnoreCase)) return new DanceMove(MoveOutcome.Unreadable);
        return new DanceMove(outcome, file, copy.WithoutWings is { } without
            ? Save(modRoot, pap.WithTimeline(PapFile.ReadTimeline(without)), ref writtenMoved, maxMoved, token) : null);
    }

    private static byte[] Read(string full, long max)
    {
        using var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (s.Length > max) throw new WingFormatException("too large");
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    // Another game client may be making the same file at this moment: then it is in use, and there a moment later.
    private string Save(string modRoot, byte[] bytes, ref long spent, long limit, CancellationToken token)
    {
        for (int tries = 1; ; tries++)
            try { return SaveOnce(modRoot, bytes, ref spent, limit, token); }
            catch (Exception e) when (tries < SaveTries && (e.HResult & 0xFFFF) is SharingViolation or LockViolation or AccessDenied) { wait(SaveWait); }
    }

    private const int SaveTries = 5, SharingViolation = 32, LockViolation = 33, AccessDenied = 5;
    private static readonly TimeSpan SaveWait = TimeSpan.FromMilliseconds(20);

    private string SaveOnce(string modRoot, byte[] bytes, ref long spent, long limit, CancellationToken token)
    {
        string dir = Path.Combine(modRoot, FolderName), file = Path.Combine(dir, Prefix + Name(bytes) + Ext);
        string part = Path.ChangeExtension(file, "." + Guid.NewGuid().ToString("N") + PartExt);
        if (Encoding.UTF8.GetByteCount(part) >= maxPathBytes) throw new WingFormatException("the copy's path is too long");
        if (!SeekFileStore.FolderUsable(dir, checkMeta: true)) throw new IOException();
        if (Holds(file, bytes) && Touch(file)) return file;
        if (spent + bytes.Length > limit)   // until the plugin loads again; a copy that is there already costs nothing
        {
            log.Debug("[Pickles] Dance copies: the session's limit is reached.");
            throw new LimitReachedException();
        }
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(dir);
        if (!SeekFileStore.FolderUsable(dir, checkMeta: true)) throw new IOException();   // made into a link (or a mod) since
        try
        {
            File.WriteAllBytes(part, bytes);
            File.Move(part, file, overwrite: true);
            spent += bytes.Length;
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
        new FileInfo(file) is { Exists: true } i && (i.Attributes & FileAttributes.ReparsePoint) == 0 && i.Length == bytes.Length && Read(file, bytes.Length).AsSpan().SequenceEqual(bytes);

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
