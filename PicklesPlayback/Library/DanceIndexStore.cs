using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Library;

/// <summary>A pass's result: the new index, the reads of dance mods it parsed, its counts, and a save failure.</summary>
internal sealed record DanceIndexPass(DanceIndex Index, IReadOnlyDictionary<string, ModReadResult> Reads, int Read, int Kept, bool Changed,
                                      Exception? SaveError, bool LoadOnly = false);

/// <summary>
/// Keeps the index of every installed mod's dances (docs/design/installed-dances.md), one background pass at a time,
/// like <see cref="SongTagStore"/>. The first pass of a session loads the saved index and publishes it at once; a pass
/// then stats every mod and reads only the new ones, the changed ones (by <see cref="ModStamp"/>), the ones named by
/// an event, or all of them when forced. A pass that changed something is saved. <see cref="Request"/>,
/// <see cref="Poll"/> and <see cref="Cancel"/> run on the framework thread and do no IO. Log lines carry counts only.
/// </summary>
internal sealed class DanceIndexStore
{
    public static readonly TimeSpan SaveWarningInterval = TimeSpan.FromMinutes(1);

    private readonly ILogSink log;
    private readonly IDanceIndexFile file;
    private readonly Func<Func<DanceIndexPass?>, Task<DanceIndexPass?>> run;
    private readonly Func<string, string, ModStamp?> stamp;
    private readonly Func<string, string, CancellationToken, ModReadResult> read;
    private readonly RepeatLimiter saveWarnings;

    private sealed record PassRequest(string Root, IReadOnlyList<string> Dirs, bool Force, IReadOnlySet<string> Reread);

    // Framework thread.
    private Task<DanceIndexPass?>? running;
    private CancellationTokenSource? runningCts;
    private PassRequest? runningRequest;
    private PassRequest? queued;
    private bool stopped;
    private bool diskLoaded;
    private bool loading;
    private readonly Dictionary<string, ModReadResult> reads = new(StringComparer.Ordinal);

    /// <param name="run">Runs a pass (default <see cref="Task.Run{TResult}(Func{TResult})"/>); tests pass a synchronous or deferred one.</param>
    /// <param name="stamp">A mod's stamp (default <see cref="ModStamp.Of"/>).</param>
    /// <param name="read">Reads one mod (default <see cref="ModReader.Read"/>).</param>
    /// <param name="now">The clock for the save warning's rate limit.</param>
    public DanceIndexStore(ILogSink log, IDanceIndexFile? file = null, Func<Func<DanceIndexPass?>, Task<DanceIndexPass?>>? run = null,
                           Func<string, string, ModStamp?>? stamp = null, Func<string, string, CancellationToken, ModReadResult>? read = null,
                           Func<TimeSpan>? now = null)
    {
        this.log = log;
        this.file = file ?? new NullDanceIndexFile();
        this.run = run ?? Task.Run;
        this.stamp = stamp ?? ModStamp.Of;
        this.read = read ?? ((root, dir, ct) => ModReader.Read(root, dir, ct));
        var clock = Stopwatch.StartNew();
        saveWarnings = new RepeatLimiter(SaveWarningInterval, now ?? (() => clock.Elapsed));
    }

    /// <summary>The last published index (framework thread); empty until a pass or the saved index publishes.</summary>
    public DanceIndex Current { get; private set; } = DanceIndex.Empty;

    /// <summary>This session's reads of dance mods, by folder (to add a picked mod without another read).</summary>
    public IReadOnlyDictionary<string, ModReadResult> Reads => reads;

    /// <summary>A pass is running or queued.</summary>
    public bool Busy => running != null || queued != null;

    /// <summary>A finished pass or a saved index has been published this session.</summary>
    public bool Ready { get; private set; }

    internal Task? Running => running;

    /// <summary>A pass failed since the last <see cref="TakeFailed"/> (the caller retries later).</summary>
    private bool Failed { get; set; }

    private PassRequest? failedRequest;   // a failed pass's force and re-reads, merged into the next request

    public bool TakeFailed()
    {
        bool f = Failed;
        Failed = false;
        return f;
    }

    /// <summary>
    /// Queues a pass over these mod folders (never started here); a running pass is cancelled and its request merged in.
    /// <paramref name="force"/> reads every mod; <paramref name="reread"/> names mods read whatever their stamp.
    /// </summary>
    public void Request(string root, IEnumerable<string> dirs, bool force = false, IEnumerable<string>? reread = null)
    {
        if (stopped) return;
        var set = new HashSet<string>(reread ?? Array.Empty<string>(), StringComparer.Ordinal);
        bool f = force;
        foreach (var earlier in new[] { queued, running != null ? runningRequest : null, failedRequest })
        {
            if (earlier == null || earlier.Root != root) continue;
            f |= earlier.Force;
            set.UnionWith(earlier.Reread);
        }
        queued = new PassRequest(root, dirs.OrderBy(d => d, StringComparer.Ordinal).ToList(), f, set);
        failedRequest = null;
        runningCts?.Cancel();   // stale: it stops at its next mod and never publishes or saves
    }

    /// <summary>Publishes a finished pass, then starts the next one. True when <see cref="Current"/> changed.</summary>
    public bool Poll()
    {
        bool changed = Drain();
        while (running == null && !stopped && queued != null)
        {
            runningCts = new CancellationTokenSource();
            var token = runningCts.Token;
            if (!diskLoaded)
            {
                runningRequest = null;
                loading = true;
                try { running = run(() => LoadPass()); }
                catch (InvalidOperationException) { running = Task.FromResult<DanceIndexPass?>(null); diskLoaded = true; }
            }
            else
            {
                var q = queued;
                queued = null;
                runningRequest = q;
                var baseline = Current;
                try { running = run(() => Pass(q, baseline, token)); }
                catch (InvalidOperationException) { running = Task.FromResult<DanceIndexPass?>(null); }
            }
            changed |= Drain();
            if (running != null) break;   // still running: poll again later
        }
        return changed;
    }

    /// <summary>For unload, and final: cancels the running pass, drops a queued one. Returns the running task.</summary>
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
        var request = runningRequest;
        runningRequest = null;
        bool cancelled = runningCts?.IsCancellationRequested ?? true;
        runningCts?.Dispose();
        runningCts = null;
        if (done.IsFaulted) log.Debug("[Pickles] Dances: the pass failed (" + done.Exception!.GetBaseException().GetType().Name + ").");
        var result = done.IsCompletedSuccessfully ? done.Result : null;
        if (loading)
        {
            loading = false;
            diskLoaded = true;   // even when nothing was saved or the load failed: the next pass reads what it must
            if (stopped || result == null || result.Index.Mods.Count == 0) return false;
            // Saved under another mod root: never shown; the stamp pass after starts from empty.
            if (queued is not { } next || !string.Equals(result.Index.Root, next.Root, StringComparison.Ordinal)) return false;
            Current = result.Index;
            Ready = true;
            log.Debug($"[Pickles] Dances: {result.Index.DanceMods.Sum(m => m.Groups.Sum(g => g.Options.Count))} from the saved list.");
            return true;
        }
        // A cancelled pass's request was merged into the queued one when it was cancelled.
        if (cancelled || stopped) return false;
        if (result == null) { Failed = true; failedRequest = request; return false; }
        if (result.SaveError is { } e && saveWarnings.Allow(out int suppressed))
            log.Warning("[Pickles] Dances: couldn't save the list of installed dances (" + e.GetType().Name + ")"
                        + (suppressed > 0 ? $" ({suppressed} more)" : "") + ". It will be read again next time.");
        // A mod gone, or now with no dance groups: its old read would seed a pick with groups it no longer has.
        foreach (var dir in reads.Keys.Where(d => result.Index.Find(d) is not { Groups.Count: > 0 }).ToList()) reads.Remove(dir);
        foreach (var kv in result.Reads) reads[kv.Key] = kv.Value;
        bool wasReady = Ready;
        Ready = true;
        if (!result.Changed) return !wasReady;
        Current = result.Index;
        return true;
    }

    // Background: the saved index, published before the first stamp check.
    private DanceIndexPass LoadPass()
    {
        var loaded = file.Load();
        if (loaded == null) log.Debug("[Pickles] Dances: no saved list to use.");
        return new DanceIndexPass(loaded ?? DanceIndex.Empty, new Dictionary<string, ModReadResult>(), 0, 0, false, null, LoadOnly: true);
    }

    // Background. Every stat, read and save of the store happens here.
    private DanceIndexPass? Pass(PassRequest q, DanceIndex baseline, CancellationToken token)
    {
        var old = string.Equals(baseline.Root, q.Root, StringComparison.Ordinal) ? baseline : DanceIndex.Empty;
        var mods = new List<IndexedMod>();
        var parsed = new Dictionary<string, ModReadResult>(StringComparer.Ordinal);
        int readCount = 0, kept = 0;
        foreach (var dir in q.Dirs)
        {
            if (token.IsCancellationRequested) return null;
            ModStamp? s;
            try { s = stamp(q.Root, dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { s = null; }
            if (s is not { } now) continue;   // missing or outside the root: not installed
            var had = old.Find(dir);
            if (had != null && !q.Force && !q.Reread.Contains(dir) && had.Stamp == now)
            {
                mods.Add(had);
                kept++;
                continue;
            }
            ModReadResult r;
            try { r = read(q.Root, dir, token); }
            catch (OperationCanceledException) { return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (had != null) mods.Add(had);   // keep what it had; read again next time
                continue;
            }
            if (!r.Found) continue;
            readCount++;
            var entry = DanceIndex.FromRead(r, now);
            mods.Add(entry);
            if (entry.Groups.Count > 0) parsed[dir] = r;
        }
        if (token.IsCancellationRequested) return null;
        var index = new DanceIndex(q.Root, mods);
        bool changed = !index.SameAs(baseline);
        Exception? saveError = null;
        if (changed)
        {
            try { file.Save(index); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { saveError = e; }
        }
        log.Debug($"[Pickles] Dances: {index.DanceMods.Sum(m => m.Groups.Sum(g => g.Options.Count))} in {index.DanceMods.Count} mods "
                  + $"(read {readCount}, kept {kept}).");
        return new DanceIndexPass(index, parsed, readCount, kept, changed, saveError);
    }
}
