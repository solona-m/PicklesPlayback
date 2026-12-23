using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Interop;
using PicklesPlayback.Logging;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Effects;

/// <summary>Why a try ended.</summary>
public enum TryEnd { Stopped, Another, WindowClosed, SongStarted, ChangeRequested, Applying, ZoneChanged, PenumbraReloaded, Unload }

public enum TryPhase { Idle, Preparing, Resolving, Trying, Failed, Ended }

/// <summary>Why a try failed.</summary>
public enum TryProblem { None, Download, DiskFull, Nothing, Unsafe, Penumbra, Unavailable, NoCharacter, Playing }

/// <summary>Why a tile can't be tried right now.</summary>
public enum TryBlock { None, Playing, Penumbra, GameVersion, NoCharacter, TexturesOnly, NotListed }

/// <summary>A try that can't go on: nothing in the effect can be played, or not enough room for its download.</summary>
public sealed class EffectTryException(TryProblem problem, long needBytes = 0) : Exception(problem.ToString())
{
    public TryProblem Problem { get; } = problem;
    public long NeedBytes { get; } = needBytes;
}

/// <summary>What the Effects window shows about trying. Immutable; replaced on every change.</summary>
public sealed record TryStatus(TryPhase Phase, string? OptionId = null, string Name = "", IReadOnlyList<string>? Choices = null, int Spawned = 0,
                               int Skipped = 0, TryProblem Problem = TryProblem.None, UpdateProblem Download = UpdateProblem.None, long NeedBytes = 0,
                               TryEnd? Ended = null)
{
    public static readonly TryStatus Idle = new(TryPhase.Idle);
}

/// <summary>What a try needs from the plugin. Every Func is read on the framework thread unless noted.</summary>
public sealed class EffectTryHost
{
    public required IEffectTryPenumbra Penumbra { get; init; }
    public required IVfxSpawner Spawner { get; init; }
    public required ILogSink Log { get; init; }
    public Func<bool> SongActive { get; init; } = () => false;
    /// <summary>A loading screen (BetweenAreas or BetweenAreas51).</summary>
    public Func<bool> BetweenAreas { get; init; } = () => false;
    /// <summary>The local player's game object address and EntityId, or null.</summary>
    public Func<(nint Address, ulong EntityId)?> Player { get; init; } = () => null;
    public Func<bool> OnFrameworkThread { get; init; } = () => true;
    /// <summary>The player's DJ mod, or null.</summary>
    public Func<EffectTarget?> Target { get; init; } = () => null;
    /// <summary>The manifest and where each of its files is (off the framework thread).</summary>
    public Func<CatalogueEffect, CancellationToken, Task<(EffectManifest Manifest, Func<string, string?> FileFor)>>? Fetch { get; init; }
    /// <summary>Runs the preparation off the framework thread (tests run it inline).</summary>
    public Action<Func<Task>> Background { get; init; } = work => Task.Run(work);
}

/// <summary>
/// Trying an effect on your character (docs/design/effect-browser.md, "Trying an effect"): the effect's files served by
/// a hidden Penumbra temporary mod in every collection, then its .avfx played on the player as VFXEditor does. Nothing is
/// added to the DJ mod and nothing is saved. UI calls only post intents; every Penumbra and game call happens in
/// <see cref="Tick"/> or <see cref="EndNow"/>, on the framework thread. A leak is better than a call: whenever the player or
/// the zone may have changed, tracked effects are forgotten, never removed. A redraw or a Penumbra reload keeps them: the
/// character's game object stays, and an effect the game took off itself is no longer tracked (the hooked remove).
/// </summary>
public sealed class EffectTry : IDisposable
{
    public const int ResolveTicks = 30;
    private const int MaxPath = 260;

    private readonly EffectTryHost host;
    private readonly object sync = new();
    private CatalogueEffect? request;
    private TryEnd? endRequest;
    private bool playAgain;
    private int generation;
    private CancellationTokenSource? prepCts;
    private Prepared? ready;
    private Active? active;
    private bool modMaybeSet = true;   // a crash may have left one: the first removal says
    private string? leftover = "start";   // a leftover removal is due once Penumbra is available (why)
    private bool disposed;
    private TryStatus status = TryStatus.Idle;

    private sealed record Prepared(int Generation, CatalogueEffect Effect, TryMap? Map, TryProblem Problem, UpdateProblem Download, long NeedBytes);

    private sealed class Active(CatalogueEffect effect, TryMap map)
    {
        public CatalogueEffect Effect { get; } = effect;
        public TryMap Map { get; } = map;
        public int ResolveTicks;
        public bool Resolving = true;
        public int Spawned;
    }

    public EffectTry(EffectTryHost host) => this.host = host;

    public TryStatus Status { get { lock (sync) return status; } }

    /// <summary>True while a try is being prepared, resolved or played.</summary>
    public bool Busy => Status.Phase is TryPhase.Preparing or TryPhase.Resolving or TryPhase.Trying;

    // ------------------------------------------------------------------ intents (any thread, no native calls)

    /// <summary>Try this effect; the same one again while it is being tried or prepared stops it.</summary>
    public void Request(CatalogueEffect e)
    {
        lock (sync)
        {
            if (status.OptionId == e.OptionId && status.Phase is TryPhase.Preparing or TryPhase.Resolving or TryPhase.Trying)
            {
                endRequest = TryEnd.Stopped;
                request = null;
                CancelPrep();
                return;
            }
            request = e;
            CancelPrep();
            status = new TryStatus(TryPhase.Preparing, e.OptionId, e.OptionName);
        }
    }

    public void PlayAgain()
    {
        lock (sync) playAgain = true;
    }

    public void Stop(TryEnd why)
    {
        lock (sync)
        {
            request = null;
            CancelPrep();
            if (active != null || status.Phase == TryPhase.Preparing) endRequest ??= why;
            if (status.Phase == TryPhase.Preparing && active == null) status = status with { Phase = TryPhase.Ended, Ended = why };
        }
    }

    // a newer request or a stop: the running preparation's result is never applied
    private void CancelPrep()
    {
        generation++;
        ready = null;
        try { prepCts?.Cancel(); } catch (ObjectDisposedException) { }
        prepCts = null;
    }

    // ------------------------------------------------------------------ why a tile can't be tried

    public TryBlock Blocked(CatalogueEffect e)
    {
        if (CatalogueFormat.TextureOnlyMenuIds.Contains(e.GroupId)) return TryBlock.TexturesOnly;
        if (host.SongActive()) return TryBlock.Playing;
        if (host.Penumbra.Status != PenumbraStatus.Available) return TryBlock.Penumbra;
        if (host.Spawner.Unavailable) return TryBlock.GameVersion;
        if (host.Player() == null) return TryBlock.NoCharacter;
        return TryBlock.None;
    }

    // ------------------------------------------------------------------ the framework tick

    public void Tick()
    {
        if (disposed || !host.OnFrameworkThread()) return;
        TryPenumbraEvents events;
        lock (sync) { events = pendingEvents | host.Penumbra.TakeTryEvents(); pendingEvents = TryPenumbraEvents.None; }
        // 1. the forget checks: anything that may have moved under a spawned effect forgets it, without a call
        if (MustForget() && host.Spawner.Tracked > 0) Forget();
        ForgetUnverified(events);
        if ((events & TryPenumbraEvents.Reloaded) != 0)
        {   // Penumbra's temporary mods went with it; the plugin removes any leftover once it is back (RemoveLeftover)
            modMaybeSet = true;
            leftover = "Penumbra initialized";
            if (active != null || Status.Phase == TryPhase.Preparing) EndNow(TryEnd.PenumbraReloaded);
        }
        if (leftover != null && active == null && host.Penumbra.Status == PenumbraStatus.Available)
        {
            RemoveLeftover(leftover);
            leftover = null;
        }
        if (host.Player() == null)   // logged out, or between zones: the try ends with the character
        {
            lock (sync) if (active != null) endRequest ??= TryEnd.ZoneChanged;
        }

        // 2. a pending end: despawn, then remove the mod
        TryEnd? end;
        lock (sync) { end = endRequest; endRequest = null; }
        if (end is { } why) EndAndRemove(why);

        // 3. a new request
        CatalogueEffect? next;
        lock (sync) { next = request; request = null; }
        if (next != null) Start(next);

        // 4. a finished preparation (the current generation's only)
        Prepared? done;
        lock (sync) { done = ready; ready = null; }
        if (done != null) Apply(done);

        // 5-6. resolve, then play
        if (active is { Resolving: true } a) Resolve(a);

        // 7. play again
        bool again;
        lock (sync) { again = playAgain; playAgain = false; }
        if (again && active is { Resolving: false } b) Replay(b);
    }

    // A redraw or a Penumbra reload: only the effects whose removal we couldn't see for sure are forgotten.
    private void ForgetUnverified(TryPenumbraEvents events)
    {
        if (events == TryPenumbraEvents.None) return;
        int n = host.Spawner.ForgetUnverified();
        if (n > 0) host.Log.Info($"[Pickles] Effect try: forgot {n} effect(s) without removing them (the character was redrawn, or Penumbra reloaded).");
    }

    private bool MustForget()
    {
        if (host.BetweenAreas() || !host.OnFrameworkThread()) return true;
        if (host.Player() is not { } p) return true;
        return host.Spawner.Tracked > 0 && current is { } s && (s.Address != p.Address || s.EntityId != p.EntityId);
    }

    private PlayerStamp? current;   // the player the tracked effects were played on

    // Penumbra's redraw and reload events, taken by an end that doesn't come from Tick (a song start, the apply gate, a
    // clear, unload) and kept for Tick, which still handles a reload on its next frame.
    private TryPenumbraEvents pendingEvents;

    private TryPenumbraEvents PeekEvents()
    {
        lock (sync) return pendingEvents |= host.Penumbra.TakeTryEvents();
    }

    private void Forget()
    {
        int n = host.Spawner.ForgetAll();
        current = null;
        if (active != null) active.Spawned = 0;
        if (n > 0) host.Log.Debug($"[Pickles] Effect try: forgot {n} effect(s) without removing them (the player or zone changed).");
    }

    private void Start(CatalogueEffect e)
    {
        var block = Blocked(e);
        if (block != TryBlock.None)
        {
            lock (sync) status = new TryStatus(TryPhase.Failed, e.OptionId, e.OptionName,
                                                Problem: block == TryBlock.NoCharacter ? TryProblem.NoCharacter
                                                       : block == TryBlock.GameVersion ? TryProblem.Unavailable
                                                       : block == TryBlock.TexturesOnly ? TryProblem.Nothing
                                                       : block == TryBlock.Playing ? TryProblem.Playing : TryProblem.Penumbra);
            return;
        }
        var target = host.Target();
        IReadOnlyDictionary<string, IReadOnlyList<string>>? settings = null;
        if (target != null && host.Penumbra.PlayerCollection() is { Ok: true } c)
            settings = host.Penumbra.CurrentSettings(c.Id, target.Directory, target.Name).State?.Selected;
        int gen;
        CancellationToken ct;
        lock (sync)
        {
            CancelPrep();
            gen = generation;
            prepCts = new CancellationTokenSource();
            ct = prepCts.Token;
            status = new TryStatus(TryPhase.Preparing, e.OptionId, e.OptionName);
        }
        host.Background(async () =>
        {
            Prepared result;
            try
            {
                var (src, local) = await Source(e, target, ct).ConfigureAwait(false);
                var map = Usable(EffectTryPlan.Build(src, local, settings));
                result = map.Spawn.Count == 0 && map.Game.Count == 0 ? new Prepared(gen, e, null, TryProblem.Nothing, UpdateProblem.None, 0)
                                              : new Prepared(gen, e, map, TryProblem.None, UpdateProblem.None, 0);
            }
            catch (OperationCanceledException) { return; }
            catch (EffectTryException x) { result = new Prepared(gen, e, null, x.Problem, UpdateProblem.None, x.NeedBytes); }
            catch (UpdateException x) { result = new Prepared(gen, e, null, TryProblem.Download, x.Problem, 0); }
            catch (Exception x)
            {
                host.Log.Info("[Pickles] Effect try: getting it failed: " + LogText.Describe(x));
                result = new Prepared(gen, e, null, TryProblem.Download, UpdateProblems.From(x), 0);
            }
            lock (sync) if (gen == generation && !disposed) ready = result;
        });
    }

    // The option from the player's DJ mod when it is there (no download, even when the mod is off), else the package.
    private async Task<(TrySource Source, JsonObject? Local)> Source(CatalogueEffect e, EffectTarget? target, CancellationToken ct)
    {
        JsonObject? local = null;
        if (target != null)
        {
            try { local = MetaFormat.Parse(await File.ReadAllBytesAsync(Path.Combine(target.Folder, "meta.json"), ct).ConfigureAwait(false)); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or UpdateException) { local = null; }
        }
        if (local != null)
        {
            var groups = MetaIndex.Groups(local);
            for (int i = 0; i < groups.Count; i++)
            {
                var option = MetaIndex.Options(groups[i]).FirstOrDefault(o => MetaIndex.SameId(o, e.OptionId));
                if (option == null) continue;
                string root = target!.Folder;
                // an effect whose own .avfx is gone from the mod (Files missing) comes from its package, as its size said;
                // a missing texture alone is skipped and the rest plays from the mod
                if (MetaIndex.FilesValues(option).Any(rel => rel.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)
                                                             && (LocalFile(root, rel) is not { } path || !File.Exists(path))))
                    break;
                var related = groups.Select((g, at) => new TryGroup(at, g))
                                    .Where(g => g.Index != i && Conditions.Refs(g.Value["Condition"])
                                                    .Concat(MetaIndex.Options(g.Value).SelectMany(o => Conditions.Refs(o["Condition"])))
                                                    .Contains(e.OptionId, StringComparer.OrdinalIgnoreCase))
                                    .ToList();
                return (new TrySource(MetaIndex.Id(option), MetaIndex.Id(groups[i]), option, related, rel => LocalFile(root, rel), i), local);
            }
        }
        if (host.Fetch == null) throw new UpdateException(UpdateProblem.NotFound, "no effect site");
        var (m, fileFor) = await host.Fetch(e, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return (new TrySource(m.OptionId, m.GroupId, m.Option, m.AllHelpers.Select(h => new TryGroup(h.Index, h.Value)).ToList(), fileFor), local);
    }

    private static string? LocalFile(string root, string rel)
    {
        try { return ModPaths.ResolveInside(root, rel) is var p && File.Exists(p) ? p : null; }
        catch (UpdateException) { return null; }
    }

    // Penumbra rejects the whole temporary mod for one bad path: only rooted, existing files under 260 characters.
    internal static TryMap Usable(TryMap map)
    {
        var serve = new Dictionary<string, string>(StringComparer.Ordinal);
        int dropped = 0;
        foreach (var (k, v) in map.Serve)
        {
            bool ok = k.Length < MaxPath && v.Length < MaxPath && Path.IsPathFullyQualified(v) && File.Exists(v) && k == ModPaths.Norm(k)
                      && !k.StartsWith('/') && !k.Contains("..", StringComparison.Ordinal);
            if (ok) serve[k] = v;
            else dropped++;
        }
        return map with { Serve = serve, Spawn = map.Spawn.Where(serve.ContainsKey).ToList(), Skipped = map.Skipped + dropped,
                          Game = map.Game.Where(GamePath).ToList() };
    }

    /// <summary>A game .avfx a swap points at: a plain relative game path, nothing rooted or climbing.</summary>
    internal static bool GamePath(string path) =>
        path.Length < MaxPath && path.EndsWith(".avfx", StringComparison.Ordinal) && path == ModPaths.Norm(path)
        && !path.StartsWith('/') && !path.Contains("..", StringComparison.Ordinal) && !path.Contains(':');

    private void Apply(Prepared p)
    {
        if (p.Map == null)
        {
            if (active != null) EndAndRemove(TryEnd.Another);
            lock (sync) status = new TryStatus(TryPhase.Failed, p.Effect.OptionId, p.Effect.OptionName, Problem: p.Problem, Download: p.Download,
                                                NeedBytes: p.NeedBytes);
            host.Log.Info($"[Pickles] Effect try: \"{p.Effect.OptionName}\" couldn't be tried ({(p.Problem == TryProblem.Download ? p.Download : p.Problem)}).");
            return;
        }
        if (active is { } old)   // the old try's effects go before the files under them change
        {
            var (removed, forgotten) = Despawn();
            host.Log.Info($"[Pickles] Penumbra change: end trying \"{old.Effect.OptionName}\" ({TryEnd.Another}): {removed} effects removed, {forgotten} forgotten.");
        }
        modMaybeSet = true;
        var r = host.Penumbra.SetEffectTry(p.Map.Serve);
        if (!r.Ok)
        {
            active = null;
            lock (sync) status = new TryStatus(TryPhase.Failed, p.Effect.OptionId, p.Effect.OptionName, Problem: TryProblem.Penumbra);
            host.Log.Info($"[Pickles] Penumbra change: try effect \"{p.Effect.OptionName}\": Cue-cumber's try temporary mod serves {p.Map.Serve.Count} files in every collection. Trigger: Effects window. Result: {r.Message} (code {r.Code}).");
            return;
        }
        active = new Active(p.Effect, p.Map);
        lock (sync) status = new TryStatus(TryPhase.Resolving, p.Effect.OptionId, p.Effect.OptionName, p.Map.Choices, Skipped: p.Map.Skipped);
    }

    // Penumbra applies a temporary mod on its next resolve: play only once the player's paths are our files.
    private void Resolve(Active a)
    {
        var ok = a.Map.Spawn.Where(path => CanSpawn(path, a.Map.Serve[path])).ToList();
        a.ResolveTicks++;
        if (ok.Count < a.Map.Spawn.Count && a.ResolveTicks < ResolveTicks) return;
        a.Resolving = false;
        ok.AddRange(a.Map.Game);   // the game's own files: nothing of ours to wait for
        if (ok.Count == 0) { Fail(a, TryProblem.Unsafe); return; }
        if (!host.Spawner.EnsureReady()) { Fail(a, TryProblem.Unavailable); return; }
        Play(a, ok);
    }

    internal bool CanSpawn(string path, string served)
    {
        if (path.Length >= MaxPath || !path.EndsWith(".avfx", StringComparison.Ordinal) || path != ModPaths.Norm(path)) return false;
        var resolved = host.Penumbra.ResolvePlayerPath(path);
        if (string.IsNullOrEmpty(resolved)) return false;
        try { return string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(served), StringComparison.OrdinalIgnoreCase); }
        catch (Exception x) when (x is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private void Play(Active a, IReadOnlyList<string> paths)
    {
        if (host.Player() is not { } me || host.BetweenAreas()) { Fail(a, TryProblem.NoCharacter); return; }
        var stamp = new PlayerStamp(host.Spawner.Epoch, me.Address, me.EntityId);
        current = stamp;
        a.Spawned = paths.Count(p => host.Spawner.Spawn(p, stamp));
        if (a.Spawned == 0) { Fail(a, TryProblem.Unsafe); return; }
        lock (sync) status = new TryStatus(TryPhase.Trying, a.Effect.OptionId, a.Effect.OptionName, a.Map.Choices, a.Spawned, a.Map.Skipped);
        host.Log.Info($"[Pickles] Penumbra change: try effect \"{a.Effect.OptionName}\": Cue-cumber's try temporary mod serves {a.Map.Serve.Count} files in every collection; {a.Spawned} effects played on the character. Trigger: Effects window. Result: OK.");
    }

    private void Replay(Active a)
    {
        Despawn();
        var ok = a.Map.Spawn.Where(path => CanSpawn(path, a.Map.Serve[path])).Concat(a.Map.Game).ToList();
        if (ok.Count == 0) { Fail(a, TryProblem.Unsafe); return; }
        Play(a, ok);
    }

    private void Fail(Active a, TryProblem problem)
    {
        EndAndRemove(null);
        lock (sync) status = new TryStatus(TryPhase.Failed, a.Effect.OptionId, a.Effect.OptionName, Problem: problem);
    }

    // ------------------------------------------------------------------ ending

    private (int Removed, int Forgotten) Despawn()
    {
        if (host.Spawner.Tracked == 0) return (0, 0);
        // the forget checks first: never a call on a player, zone or Penumbra that may have changed, nor off the framework thread
        ForgetUnverified(PeekEvents());
        if (MustForget() || current is not { } stamp) { int n = host.Spawner.ForgetAll(); current = null; return (0, n); }
        var r = host.Spawner.RemoveAll(stamp);
        current = null;
        return r;
    }

    /// <summary>
    /// Ends any try now: cancels a preparation, then removes the tried effects from the character (or forgets them). The
    /// temporary mod stays: callers remove it after this (<see cref="EndAndRemove"/>), so it is never removed under a
    /// still-playing effect.
    /// </summary>
    public void EndNow(TryEnd reason)
    {
        lock (sync)
        {
            request = null;
            endRequest = null;
            CancelPrep();
        }
        var (removed, forgotten) = Despawn();
        var a = active;
        active = null;
        lock (sync)
            if (a != null || status.Phase is TryPhase.Preparing or TryPhase.Resolving or TryPhase.Trying)
                status = status with { Phase = TryPhase.Ended, Ended = reason, Spawned = 0 };
        if (a != null)
            host.Log.Info($"[Pickles] Penumbra change: end trying \"{a.Effect.OptionName}\" ({reason}): {removed} effects removed, {forgotten} forgotten.");
    }

    /// <summary>
    /// <see cref="EndNow"/>, then removes the try's temporary mod from every collection. True when it is gone (or never
    /// was). The apply gate, every object-store clear, a song start and unload come here.
    /// </summary>
    public bool EndAndRemove(TryEnd? reason)
    {
        if (reason is { } r) EndNow(r);
        else
        {
            Despawn();
            active = null;
        }
        if (!modMaybeSet) return true;
        var result = host.Penumbra.RemoveEffectTryAll();
        if (result.Ok) modMaybeSet = false;
        return result.Ok;
    }

    /// <summary>
    /// Removes any try mod left by an earlier session or a crash (at start once Penumbra is available, and after Penumbra
    /// initializes), whatever this session added. Nothing is spawned then.
    /// </summary>
    public void RemoveLeftover(string trigger)
    {
        var r = host.Penumbra.RemoveEffectTryAll();
        if (r.Ok) modMaybeSet = false;
        host.Log.Info($"[Pickles] Penumbra change: remove any Cue-cumber try temporary mod ({trigger}). Result: {(r.Ok ? "OK" : $"code {r.Code}")}.");
    }

    public void Dispose()
    {
        if (disposed) return;
        EndAndRemove(TryEnd.Unload);
        lock (sync) disposed = true;
        host.Spawner.Dispose();
    }
}
