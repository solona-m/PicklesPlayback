using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>What the effect browser shows. Immutable; replaced as loading goes on.</summary>
public sealed record EffectBrowserState(bool Loading, Catalogue? Catalogue, bool Offline, UpdateProblem Problem, EffectTarget? Target,
                                        EffectRefusal TargetProblem, IReadOnlyDictionary<string, EffectInfo> Info)
{
    public static readonly EffectBrowserState Empty = new(true, null, false, UpdateProblem.None, null, EffectRefusal.None,
                                                          new Dictionary<string, EffectInfo>());
}

/// <summary>The effect browser's view of the plugin (a fake in tests).</summary>
public interface IEffectControl
{
    EffectBrowserState State { get; }
    EffectStatus Change { get; }
    /// <summary>The window opened: the catalogue from the cache when it is fresh (under an hour), else downloaded.</summary>
    void Load();
    /// <summary>Downloads the catalogue again; at most once every 10 s.</summary>
    void Refresh();
    bool Add(CatalogueEffect e);
    bool Uninstall(string optionId, string name);
    void Cancel();
    void Retry();
    void ApplyAnyway();
    void Dismiss();
    /// <summary>The cached preview file, asking for it when it isn't there yet (null until it is).</summary>
    string? Preview(string published, string? sha256, long maxBytes);

    /// <summary>Trying an effect on your character (docs/design/effect-browser.md, "Trying an effect").</summary>
    TryStatus Try { get; }
    /// <summary>Tries the effect (the same one again stops it). Only posts: the work happens on the next framework tick.</summary>
    void TryEffect(string optionId);
    void PlayAgain();
    void StopTrying(TryEnd why);
    TryBlock TryBlocked(string optionId);
    /// <summary>What trying it downloads: the package's size, or 0 when the effect is already in the DJ mod.</summary>
    long TryDownloadSize(string optionId);
}

/// <summary>
/// Loads the catalogue and the player's copy in the background, keeps the installed state current after each change, and
/// fetches previews a few at a time. Changes themselves go to <see cref="ModUpdater"/>.
/// </summary>
public sealed class EffectService : IEffectControl, IDisposable
{
    private const int PreviewWorkers = 4;
    private readonly ModUpdater updater;
    private readonly Func<IUpdateSource> site;
    private readonly ILogSink log;
    private readonly CatalogueClient catalogue;
    private readonly PreviewCache previews;
    private readonly CancellationTokenSource cts = new();
    private readonly ConcurrentDictionary<string, string?> previewPaths = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim previewSlots = new(PreviewWorkers);
    private readonly object sync = new();
    private EffectBrowserState state = EffectBrowserState.Empty;
    private Task? loading;
    private bool again;               // a refresh was asked for while one ran: run once more after it
    private bool againFetch, againForce;
    private DateTime lastForced = DateTime.MinValue;
    private string? refetchedFor;   // the installed version a cached catalogue of another release was fetched again for
    private EffectPhase lastPhase = EffectPhase.Idle;
    private int lastMatch;
    private string? previewVersion;
    internal TimeSpan PreviewRetry { get; set; } = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(10);

    public EffectService(ModUpdater updater, Func<IUpdateSource> site, string stateDirectory, ILogSink log)
    {
        this.updater = updater;
        this.site = site;
        this.log = log;
        catalogue = new CatalogueClient(Path.Combine(stateDirectory, "effects"));
        previews = new PreviewCache(Path.Combine(stateDirectory, "effects", "previews"));
        lastMatch = updater.MatchGeneration;
    }

    public EffectBrowserState State
    {
        get
        {
            // a change that just went in (or was undone) shows on the tiles
            var phase = updater.Effect.Phase;
            if (phase != lastPhase)
            {
                lastPhase = phase;
                if (phase is EffectPhase.Applied or EffectPhase.Failed or EffectPhase.Refused) Refresh(fetch: false);
            }
            // a check matched the copy to a release, or found that it is another one: what can be added changes with it
            int match = updater.MatchGeneration;
            if (match != lastMatch)
            {
                lastMatch = match;
                bool loaded;
                lock (sync) loaded = state.Catalogue != null;
                if (loaded) Refresh(fetch: false);
            }
            RunAgain();
            lock (sync) return state;
        }
    }

    public EffectStatus Change => updater.Effect;

    public void Load() => Refresh(fetch: true, force: false);

    public void Refresh()
    {
        var now = DateTime.UtcNow;
        lock (sync)
        {
            if (now - lastForced < RefreshEvery) return;
            lastForced = now;
        }
        Refresh(fetch: true, force: true);
    }

    /// <summary>Framework thread (it reads Penumbra's mod list there); the rest runs in the background.</summary>
    private void Refresh(bool fetch, bool force = false)
    {
        var (root, mods) = updater.PenumbraMods();
        lock (sync)
        {
            if (loading is { IsCompleted: false })
            {   // never dropped: the tiles must catch up with a change that just went in
                again = true;
                againFetch |= fetch;
                againForce |= force;
                return;
            }
            if (fetch) state = state with { Loading = true };
            var ct = cts.Token;
            loading = Task.Run(() => RefreshAsync(fetch, force, root, mods, ct), ct);
        }
    }

    /// <summary>Framework thread, from <see cref="State"/>: runs a refresh that was asked for while another ran.</summary>
    private void RunAgain()
    {
        bool fetch, force;
        lock (sync)
        {
            if (!again || loading is { IsCompleted: false }) return;
            again = false;
            (fetch, force) = (againFetch, againForce);
            (againFetch, againForce) = (false, false);
        }
        Refresh(fetch, force);
    }

    private async Task RefreshAsync(bool fetch, bool force, string? root, IReadOnlyDictionary<string, string>? mods, CancellationToken ct)
    {
        try
        {
            CatalogueResult result;
            lock (sync) result = new CatalogueResult(state.Catalogue, state.Offline, state.Problem);
            var applied = updater.AppliedEffect;   // before the mod is read: the tiles then show this change
            var target = updater.Target(root, mods, out var targetProblem);
            if (fetch || result.Catalogue == null) result = await catalogue.Load(site(), ct, force).ConfigureAwait(false);
            // a cached catalogue of another release (the DJ mod was just updated): ask the site, however fresh the copy
            // once per installed version: the site may not have the new release's catalogue yet, or the player is behind
            if (result.FromCache && result.Catalogue is { } c0 && target?.InstalledVersion is { } installed && c0.Version != installed
                && Interlocked.Exchange(ref refetchedFor, installed) != installed)
                result = await catalogue.Load(site(), ct, force: true).ConfigureAwait(false);
            if (result.Catalogue != null)
            {
                previews.UseVersion(result.Catalogue.Version);
                // another release's catalogue may have cleared the cache: look every preview up again
                if (Interlocked.Exchange(ref previewVersion, result.Catalogue.Version) is { } was && was != result.Catalogue.Version)
                    previewPaths.Clear();
            }
            var info = new Dictionary<string, EffectInfo>();
            if (result.Catalogue != null && target != null)
                info = await Classify(result.Catalogue, target, ct).ConfigureAwait(false);
            lock (sync) state = new EffectBrowserState(false, result.Catalogue, result.Offline, result.Problem, target, targetProblem, info);
            updater.EffectShown(applied);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            log.Info("[Pickles] Effects: couldn't read the catalogue or the DJ mod (" + UpdateProblems.From(e) + ").");
            lock (sync) state = state with { Loading = false, Problem = UpdateProblems.From(e) };
        }
    }

    private async Task<Dictionary<string, EffectInfo>> Classify(Catalogue c, EffectTarget target, CancellationToken ct)
    {
        var meta = MetaFormat.Parse(await File.ReadAllBytesAsync(Path.Combine(target.Folder, UpdateApplier.MetaFile), ct).ConfigureAwait(false));
        var events = EventCopyState.Clean;
        var menu = MetaIndex.Find(meta, JarRules.JarMenuGroupId);
        if (menu != null && updater.ReleaseFor(target) is { } release)
        {
            var releaseOptions = MetaIndex.AllOptionIds(release.Meta);
            var jars = new Dictionary<string, EffectManifest>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in MetaIndex.OptionIds(menu).Where(id => !releaseOptions.Contains(id) && !ModUpdater.Accounted(target.Records).Contains(id)))
                if (c.Find(id) is { IsJar: true } jar)
                {
                    try { jars[id] = await EffectPackages.Manifest(site(), jar, ct).ConfigureAwait(false); }
                    catch (UpdateException) { }
                }
            events = EventCopy.Classify(meta, release.Meta, release.Files, ModUpdater.Accounted(target.Records), jars,
                                        p => File.Exists(ModPaths.ResolveInside(target.Folder, p)));
        }
        return InstalledEffects.Classify(c, meta, p => File.Exists(ModPaths.ResolveInside(target.Folder, p)), target.Records, target.InstalledVersion, events);
    }

    /// <summary>The try controller (the plugin sets it; null in tests that don't try).</summary>
    public EffectTry? Tryer { get; set; }

    public TryStatus Try => Tryer?.Status ?? TryStatus.Idle;

    public void TryEffect(string optionId)
    {
        if (Tryer == null) return;
        Catalogue? c;
        lock (sync) c = state.Catalogue;
        if (c?.Find(optionId) is { } e) Tryer.Request(e);
    }

    public void PlayAgain() => Tryer?.PlayAgain();

    public void StopTrying(TryEnd why) => Tryer?.Stop(why);

    public TryBlock TryBlocked(string optionId)
    {
        if (Tryer == null) return TryBlock.GameVersion;   // not wired (tests): nothing can play
        Catalogue? c;
        lock (sync) c = state.Catalogue;
        return c?.Find(optionId) is { } e ? Tryer.Blocked(e) : TryBlock.NotListed;   // e.g. gone after a catalogue refresh
    }

    public long TryDownloadSize(string optionId)
    {
        var s = State;
        if (s.Info.TryGetValue(optionId, out var info) && info.State is EffectState.Installed or EffectState.PartOfMod) return 0;
        return s.Catalogue?.Find(optionId)?.PackageSize ?? 0;
    }

    public bool Add(CatalogueEffect e)
    {
        Tryer?.Stop(TryEnd.ChangeRequested);   // the apply gate makes sure of it, despawn first
        Catalogue? c;
        lock (sync) c = state.Catalogue;
        return c != null && updater.RequestEffect(new EffectRequest(EffectAction.Add, e.OptionId, e.OptionName, e, c));
    }

    public bool Uninstall(string optionId, string name)
    {
        Tryer?.Stop(TryEnd.ChangeRequested);
        Catalogue? c;
        lock (sync) c = state.Catalogue;
        return updater.RequestEffect(new EffectRequest(EffectAction.Remove, optionId, name, c?.Find(optionId), c));
    }

    public void Cancel() => updater.CancelEffect();
    public void Retry() => updater.RetryEffect();
    public void ApplyAnyway() => updater.ApplyEffectAnyway();
    public void Dismiss() => updater.DismissEffect();

    public string? Preview(string published, string? sha256, long maxBytes)
    {
        if (previewPaths.TryGetValue(published, out var path)) return path;
        if (!previewPaths.TryAdd(published, null)) return null;
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            await previewSlots.WaitAsync(ct).ConfigureAwait(false);
            string? got = null;
            try { previewPaths[published] = got = await previews.Get(site(), published, sha256, maxBytes, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            finally { previewSlots.Release(); }
            if (got == null)
            {   // not had this time (offline, or a file that failed its check, which the cache won't fetch again): try later
                await Task.Delay(PreviewRetry, ct).ConfigureAwait(false);
                previewPaths.TryRemove(published, out _);
            }
        }, ct);
        return null;
    }

    public void Dispose()
    {
        Tryer?.Dispose();   // despawn (or forget), remove the try mod, then the game hook
        cts.Cancel();
        try { loading?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
    }
}
