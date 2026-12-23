using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Effects;
using PicklesPlayback.Interop;
using PicklesPlayback.Library;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>A Penumbra for an effect try: records into the shared call log, resolves paths as scripted.</summary>
internal sealed class FakeTryPenumbra(List<string> calls) : IEffectTryPenumbra
{
    public PenumbraStatus Status { get; set; } = PenumbraStatus.Available;
    public Dictionary<string, string> Served { get; set; } = new();
    public int AddCode, RemoveCode;
    /// <summary>Ticks before a served path resolves to the try's file (until then: the DJ mod's copy).</summary>
    public int ResolveAfter;
    public int Resolves;
    public TryPenumbraEvents Pending;
    public HashSet<string> NeverResolves { get; } = new();
    public Dictionary<string, IReadOnlyList<string>>? Settings;

    public Guid CollectionId = Guid.Empty;
    public CollectionLookup PlayerCollection() { calls.Add("Collection"); return CollectionLookup.Found(CollectionId); }

    public SettingsRead CurrentSettings(Guid collection, string modDirectory, string modName)
    {
        calls.Add("Settings");
        return Settings == null ? SettingsRead.Of(null) : SettingsRead.Of(new ModState(true, Settings));
    }

    public IpcResult SetEffectTry(IReadOnlyDictionary<string, string> files)
    {
        var r = RemoveEffectTryAll();
        if (!r.Ok) return r;
        calls.Add("AddTryMod");
        if (AddCode is 0 or 1) Served = new Dictionary<string, string>(files);
        Resolves = 0;
        return new IpcResult(AddCode);
    }

    public IpcResult RemoveEffectTryAll()
    {
        calls.Add("RemoveTryMod");
        if (RemoveCode is 0 or 1) Served = new();
        return new IpcResult(RemoveCode);
    }

    public string? ResolvePlayerPath(string gamePath)
    {
        Resolves++;
        return Served.TryGetValue(gamePath, out var f) && Resolves > ResolveAfter && !NeverResolves.Contains(gamePath) ? f : @"E:\mods\DJ\" + gamePath.Replace('/', '\\');
    }

    public TryPenumbraEvents TakeTryEvents()
    {
        var e = Pending;
        Pending = TryPenumbraEvents.None;
        return e;
    }
}

/// <summary>A spawner that records into the shared call log; the game removing an effect goes through <see cref="GameRemoved"/>.</summary>
internal sealed class FakeVfxSpawner(List<string> calls) : IVfxSpawner
{
    private readonly VfxTracker tracker = new();
    private nint next = 0x1000;
    public bool Unavailable { get; set; }
    public bool Ready { get; private set; }
    public int Epoch => tracker.Epoch;
    public int Tracked => tracker.Count;
    public List<nint> Live { get; } = new();
    public bool Disposed { get; private set; }

    /// <summary>The signature scan fails at the first try (the spawner turns Unavailable then).</summary>
    public bool ScanFails { get; set; }

    /// <summary>The spawned effects' own remove is the hooked one.</summary>
    public bool Verified { get; set; } = true;

    public int ForgetUnverified()
    {
        int n = tracker.ForgetUnverified();
        if (n > 0) calls.Add("ForgetUnverified");
        return n;
    }

    public bool EnsureReady()
    {
        if (ScanFails) Unavailable = true;
        if (Unavailable) return false;
        if (!Ready) calls.Add("Hook");
        Ready = true;
        return true;
    }

    public bool Spawn(string gamePath, PlayerStamp stamp)
    {
        Assert.True(Ready, "spawned before the hook was enabled");
        calls.Add("Spawn " + gamePath);
        var v = next++;
        Live.Add(v);
        tracker.Add(v, stamp, Verified);
        return true;
    }

    public (int Removed, int Forgotten) RemoveAll(PlayerStamp now)
    {
        var (remove, forgotten) = tracker.Take(now);
        foreach (var v in remove)
        {
            calls.Add("Remove");
            Live.Remove(v);
            tracker.Removed(v);   // the detour re-entered: nothing left to remove twice
        }
        return (remove.Count, forgotten);
    }

    public int ForgetAll()
    {
        int n = tracker.Count;
        if (n > 0) calls.Add("Forget");
        return tracker.Forget() * 0 + n;
    }

    public void GameRemoved(nint v)
    {
        Live.Remove(v);
        tracker.Removed(v);
    }

    public void Dispose()
    {
        calls.Add("DisposeHook");
        Disposed = true;
    }
}

public sealed class EffectTryTests : IDisposable
{
    private const string Jar1 = "ed4b1357-ec96-5692-b0ce-6f4c3050b7fd";
    private readonly string dir = Path.Combine(Path.GetTempPath(), "cu-try-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> calls = new();
    private readonly FakeTryPenumbra penumbra;
    private readonly FakeVfxSpawner spawner;
    private readonly List<Func<Task>> background = new();
    private readonly FakeLog log = new();
    private bool inline = true, song, loading, onThread = true;
    private (nint, ulong)? player = (0x5000, 77);
    private int fetches;
    private Exception? fetchFails;
    private EffectTarget? target;
    private readonly EffectTry tryer;

    public EffectTryTests()
    {
        Directory.CreateDirectory(dir);
        // the player's DJ mod: the slim 6.586 base, without Jar 1 (a jar's shows need its Event Size and Booth menus)
        string mod = Path.Combine(dir, "DJ");
        Directory.CreateDirectory(mod);
        System.IO.File.WriteAllBytes(Path.Combine(mod, "meta.json"), UpdateFixtures.Compact(EffectFixtures.Slim));
        target = new EffectTarget(mod, "DJ", "DJ", "id", null, new Dictionary<string, EffectRecord>());
        penumbra = new FakeTryPenumbra(calls);
        spawner = new FakeVfxSpawner(calls);
        tryer = new EffectTry(new EffectTryHost
        {
            Penumbra = penumbra, Spawner = spawner, Log = log,
            SongActive = () => song, BetweenAreas = () => loading, Player = () => player,
            OnFrameworkThread = () => onThread, Target = () => target,
            Fetch = (e, ct) =>
            {
                fetches++;
                if (fetchFails != null) throw fetchFails;
                var m = e.OptionId == EffectFixtures.Meditate ? EffectFixtures.MeditateParsed() : EffectFixtures.Manifest(e.OptionId);
                return Task.FromResult<(EffectManifest, Func<string, string?>)>((m, rel => File(rel)));
            },
            Background = work => { if (inline) work().GetAwaiter().GetResult(); else background.Add(work); },
        });
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private string File(string rel)
    {
        // named by hash, as the object store does
        var p = Path.Combine(dir, UpdateFormats.Sha256(System.Text.Encoding.UTF8.GetBytes(ModPaths.Norm(rel))));
        if (!System.IO.File.Exists(p)) System.IO.File.WriteAllText(p, "x");
        return p;
    }

    private static CatalogueEffect Effect(string id = Jar1) => EffectFixtures.Catalogue.Effects.First(e => e.OptionId == id);

    private static readonly HashSet<string> InRelease = MetaIndex.AllOptionIds(EffectFixtures.Slim);

    // an effect to download: not in the player's DJ mod, with something to play
    private static CatalogueEffect Other() =>
        EffectFixtures.Catalogue.Effects.First(e => e.OptionId != Jar1 && !InRelease.Contains(e.OptionId) && EffectFixtures.ManifestIds.Contains(e.OptionId)
                                                    && !CatalogueFormat.TextureOnlyMenuIds.Contains(e.GroupId)
                                                    && EffectFixtures.Manifest(e.OptionId).Files.Any(f => f.Key.EndsWith(".avfx")));

    private void Ticks(int n) { for (int i = 0; i < n; i++) tryer.Tick(); }

    private void Trying(CatalogueEffect? e = null)
    {
        tryer.Request(e ?? Effect());
        Ticks(3);
        Assert.True(tryer.Status.Phase == TryPhase.Trying, tryer.Status.ToString());
    }

    // "Spawn" matches "Spawn <path>"; "Remove" never matches "RemoveTryMod"
    private static bool Is(string c, string call) => c == call || c.StartsWith(call + " ", StringComparison.Ordinal);
    private int At(string call) => calls.FindIndex(c => Is(c, call));
    private int LastAt(string call) => calls.FindLastIndex(c => Is(c, call));

    [Fact] // [AC-cue-gates-try-effects-12] adversarial QA: an effect in the mod whose .avfx is gone is downloaded, not "nothing to play"
    public void Try_LocalOptionAvfxMissing_Downloads()
    {
        var meta = EffectFixtures.Release;
        var inMod = MetaIndex.AllOptionIds(meta);
        var e = EffectFixtures.Catalogue.Effects
            .Where(x => inMod.Contains(x.OptionId) && !CatalogueFormat.TextureOnlyMenuIds.Contains(x.GroupId))
            .First(x => MetaIndex.FilesValues(MetaIndex.Groups(meta).SelectMany(MetaIndex.Options).First(o => MetaIndex.SameId(o, x.OptionId)))
                                 .Any(v => v.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)));
        string mod = Path.Combine(dir, "FilesMissing");
        Directory.CreateDirectory(mod);
        System.IO.File.WriteAllBytes(Path.Combine(mod, "meta.json"), UpdateFixtures.Compact(meta));   // listed, but no files on disk
        target = target! with { Folder = mod };
        tryer.Request(e);
        Ticks(3);
        Assert.Equal(1, fetches);
        Assert.NotEqual(TryProblem.Nothing, tryer.Status.Problem);
    }

    [Fact] // [AC-cue-gates-try-effects-10] adversarial QA: a try that finds a song playing says so, not "Penumbra didn't take its files"
    public void Request_WhileSongPlays_FailsAsPlaying()
    {
        song = true;
        tryer.Request(Effect());
        tryer.Tick();
        Assert.Equal(TryPhase.Failed, tryer.Status.Phase);
        Assert.Equal(TryProblem.Playing, tryer.Status.Problem);
    }

    [Fact] // [AC-cue-gates-try-effects-9][AC-cue-issues-9] an end outside Tick, with a redraw flagged since the last frame
    public void RedrawThenEndOutsideTick_Removes_ReloadStillHandledNextTick()
    {
        Trying();
        penumbra.Pending = TryPenumbraEvents.PlayerRedrawn | TryPenumbraEvents.Reloaded;
        calls.Clear();
        Assert.True(tryer.EndAndRemove(TryEnd.Applying));   // the apply gate, before this frame's Tick
        Assert.DoesNotContain(calls, c => Is(c, "Forget"));
        Assert.Empty(spawner.Live);
        Assert.True(LastAt("Remove") < At("RemoveTryMod"));
        calls.Clear();
        tryer.Tick();   // the reload taken by the end still counts: the leftover try mod is removed once Penumbra is back
        Assert.Contains("RemoveTryMod", calls);
    }

    [Fact] // [AC-cue-gates-try-effects-9] another try is ready: the old effects go before the files under them change
    public void AnotherTryReady_DespawnsOldFirst_OnlyNewLive()
    {
        Trying();
        var before = spawner.Live.ToList();
        calls.Clear();
        tryer.Request(Other());
        Ticks(3);
        Assert.Equal(TryPhase.Trying, tryer.Status.Phase);
        Assert.True(LastAt("Remove") < At("AddTryMod"));
        Assert.True(LastAt("Remove") < At("Spawn"));
        Assert.Empty(spawner.Live.Intersect(before));
        Assert.NotEmpty(spawner.Live);
        Assert.Contains(log.Lines, l => l.Text.Contains("end trying") && l.Text.Contains("(Another)"));
    }

    [Fact] // [AC-cue-gates-try-effects-8] code review: after 30 frames, only the paths Penumbra resolved to the try's own files play
    public void ResolveTimeout_SpawnsOnlyResolvedPaths()
    {
        inline = true;
        var e = Effect();   // Jar 1: several .avfx routed by the slim base
        penumbra.ResolveAfter = int.MaxValue;   // nothing resolves until the test says which path never will
        tryer.Request(e);
        tryer.Tick();   // prepared and applied: Resolving
        var paths = penumbra.Served.Keys.Where(k => k.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(paths.Count >= 2, string.Join(",", paths));
        penumbra.NeverResolves.Add(paths[0]);
        penumbra.ResolveAfter = 0;
        Ticks(EffectTry.ResolveTicks + 2);
        Assert.Equal(TryPhase.Trying, tryer.Status.Phase);
        Assert.DoesNotContain(calls, c => c == "Spawn " + paths[0]);
        Assert.Contains(calls, c => Is(c, "Spawn") && c != "Spawn " + paths[0]);
    }

    [Fact] // [EDGE-cue-gates-try-effects-48]
    public void CollectionChangeMidTry_NoEffect()
    {
        Trying();
        calls.Clear();
        penumbra.CollectionId = Guid.NewGuid();   // the player's collection changes under a running try
        Ticks(5);
        Assert.Equal(TryPhase.Trying, tryer.Status.Phase);
        Assert.DoesNotContain(calls, c => c is "AddTryMod" or "RemoveTryMod" || Is(c, "Remove") || Is(c, "Forget"));
    }

    [Fact] // [AC-cue-gates-try-effects-9][EDGE-cue-gates-try-effects-65]
    public void Startup_RemovesLeftoverTryModAll_AgainAfterPenumbraInitializes()
    {
        penumbra.Status = PenumbraStatus.Missing;
        tryer.Tick();
        Assert.Empty(calls);   // not until Penumbra is there
        penumbra.Status = PenumbraStatus.Available;
        tryer.Tick();
        tryer.Tick();
        Assert.Equal(new[] { "RemoveTryMod" }, calls);
        Assert.Contains(log.Lines, l => l.Text.Contains("remove any Cue-cumber try temporary mod (start). Result: OK."));
        penumbra.Pending = TryPenumbraEvents.Reloaded;
        tryer.Tick();
        Assert.Equal(new[] { "RemoveTryMod", "RemoveTryMod" }, calls);
        Assert.Contains(log.Lines, l => l.Text.Contains("(Penumbra initialized)"));
    }

    [Fact]
    public void Try_GameEffect_PlaysTheGamesOwnAvfx()
    {
        // was "nothing in it can be played on its own": a game effect is only a swap to the game's .avfx
        tryer.Request(EffectFixtures.MeditateEntry());
        Ticks(3);
        var s = tryer.Status;
        Assert.True(s.Phase == TryPhase.Trying, s.ToString());
        Assert.Equal(1, s.Spawned);
        Assert.Contains("Spawn vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx", calls);
        Assert.Empty(penumbra.Served);
        tryer.Stop(TryEnd.Stopped);
        tryer.Tick();
        Assert.Equal(0, spawner.Tracked);
    }

    [Fact] // [AC-cue-gates-try-effects-8]
    public void Try_Downloaded_ServesAllThenSpawnsAfterResolve_NoRedrawNoSettings()
    {
        penumbra.ResolveAfter = 2;   // Penumbra picks the new mod up a couple of frames later
        tryer.Request(Effect());
        Assert.Empty(calls);   // a click only posts
        tryer.Tick();
        Assert.Equal(TryPhase.Resolving, tryer.Status.Phase);
        Assert.DoesNotContain(calls, c => c.StartsWith("Spawn"));
        Ticks(3);
        var s = tryer.Status;
        Assert.Equal(TryPhase.Trying, s.Phase);
        Assert.Equal(new[] { "Midnight Clock - Pre-show" }, s.Choices);
        Assert.True(s.Spawned > 0);
        Assert.True(At("AddTryMod") < At("Hook") && At("Hook") < At("Spawn"));
        Assert.All(penumbra.Served.Values, v => Assert.StartsWith(dir, v));
        Assert.Contains(log.Lines, l => l.Text.Contains("change: try effect \"Jar 1") && l.Text.Contains("Result: OK."));
        Assert.Equal(1, fetches);
    }

    public static TheoryData<TryEnd> Ends => new(Enum.GetValues<TryEnd>());

    [Theory] // [AC-cue-gates-try-effects-9][EDGE-cue-gates-try-effects-72]
    [MemberData(nameof(Ends))]
    public void Try_EndsOnEachTrigger(TryEnd why)
    {
        Trying();
        int spawned = spawner.Live.Count;
        calls.Clear();
        Assert.True(tryer.EndAndRemove(why));
        Assert.Equal(spawned, calls.Count(c => c == "Remove"));
        Assert.True(LastAt("Remove") < At("RemoveTryMod"));   // despawn first, then the files go
        Assert.Empty(spawner.Live);
        Assert.Equal(TryPhase.Ended, tryer.Status.Phase);
        Assert.Equal(why, tryer.Status.Ended);
        Assert.Contains(log.Lines, l => l.Text.Contains($"end trying \"Jar 1") && l.Text.Contains($"({why})"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-62][EDGE-cue-gates-try-effects-63]
    public void UiIntents_MakeNoCalls_TickDoes()
    {
        Trying();
        calls.Clear();
        tryer.PlayAgain();
        tryer.Stop(TryEnd.Stopped);
        tryer.Request(Other());
        Assert.Empty(calls);
        onThread = false;
        tryer.Tick();
        Assert.Empty(calls);   // only on the framework thread
    }

    [Fact] // [EDGE-cue-gates-try-effects-51]
    public void PlayAgain_RemovesThenSpawnsAgain()
    {
        Trying();
        int n = spawner.Live.Count;
        calls.Clear();
        tryer.PlayAgain();
        tryer.Tick();
        Assert.Equal(n, calls.Count(c => c == "Remove"));
        Assert.Equal(n, calls.Count(c => c.StartsWith("Spawn")));
        Assert.True(LastAt("Remove") < At("Spawn"));
        Assert.DoesNotContain("AddTryMod", calls);
    }

    [Fact] // [EDGE-cue-gates-try-effects-25]
    public void Try_RapidClicks_OnlyLastApplied()
    {
        inline = false;
        var first = Effect();
        var second = Other();
        tryer.Request(first);
        tryer.Tick();
        tryer.Request(second);
        tryer.Tick();
        Assert.Equal(2, background.Count);
        background[1]().GetAwaiter().GetResult();
        background[0]().GetAwaiter().GetResult();   // the old one finishes last: never applied
        Ticks(3);
        Assert.Equal(second.OptionId, tryer.Status.OptionId);
        Assert.Equal(1, calls.Count(c => c == "AddTryMod"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-26]
    public void StopOrSameClickWhilePreparing_BumpsGeneration_NeverApplied()
    {
        inline = false;
        tryer.Request(Effect());
        tryer.Tick();
        tryer.Request(Effect());   // the same tile again: stop
        Ticks(1);
        background[0]().GetAwaiter().GetResult();
        Ticks(2);
        Assert.DoesNotContain("AddTryMod", calls);
        Assert.Equal(TryPhase.Ended, tryer.Status.Phase);

        tryer.Request(Effect());
        tryer.Tick();
        tryer.Stop(TryEnd.Stopped);
        background[1]().GetAwaiter().GetResult();
        Ticks(2);
        Assert.DoesNotContain("AddTryMod", calls);
    }

    [Fact] // [EDGE-cue-gates-try-effects-23]
    public void Try_Offline_Fails_EndsActive()
    {
        Trying();
        fetchFails = new UpdateException(UpdateProblem.Network);
        calls.Clear();
        tryer.Request(Other());
        Ticks(2);
        Assert.Equal(TryPhase.Failed, tryer.Status.Phase);
        Assert.Equal(TryProblem.Download, tryer.Status.Problem);
        Assert.Equal(UpdateProblem.Network, tryer.Status.Download);
        Assert.True(LastAt("Remove") < At("RemoveTryMod"));
        Assert.Empty(penumbra.Served);
        Assert.Empty(spawner.Live);
    }

    [Fact] // [EDGE-cue-gates-try-effects-34][EDGE-cue-gates-try-effects-53]
    public void Spawn_WaitsForResolve_30Ticks_ThenUnsafe()
    {
        penumbra.ResolveAfter = int.MaxValue;   // the DJ mod keeps serving its own copy
        tryer.Request(Effect());
        Ticks(EffectTry.ResolveTicks);
        Assert.DoesNotContain(calls, c => c.StartsWith("Spawn"));
        tryer.Tick();
        Assert.Equal(TryPhase.Failed, tryer.Status.Phase);
        Assert.Equal(TryProblem.Unsafe, tryer.Status.Problem);
        Assert.DoesNotContain(calls, c => c.StartsWith("Spawn"));
        Assert.Equal("RemoveTryMod", calls[^1]);
    }

    [Fact] // [EDGE-cue-gates-try-effects-33]
    public void CanSpawn_RequiresServedFile()
    {
        penumbra.Served = new Dictionary<string, string> { ["vfx/a.avfx"] = @"C:\objects\aa" };
        Assert.True(tryer.CanSpawn("vfx/a.avfx", @"C:\objects\aa"));
        Assert.True(tryer.CanSpawn("vfx/a.avfx", @"c:\OBJECTS\aa"));
        Assert.False(tryer.CanSpawn("vfx/a.avfx", @"C:\objects\bb"));
        Assert.False(tryer.CanSpawn("vfx/b.avfx", @"C:\objects\aa"));   // resolves to the DJ mod's copy
        Assert.False(tryer.CanSpawn("vfx/A.avfx", @"C:\objects\aa"));
        Assert.False(tryer.CanSpawn("vfx/a.atex", @"C:\objects\aa"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-35]
    public void GameFunctionsMissing_FailsUnavailable_NothingSpawned()
    {
        spawner.Unavailable = true;
        Assert.Equal(TryBlock.GameVersion, tryer.Blocked(Effect()));
        spawner.Unavailable = false;
        spawner.ScanFails = true;
        tryer.Request(Effect());
        Ticks(2);
        Assert.Equal(TryProblem.Unavailable, tryer.Status.Problem);
        Assert.DoesNotContain(calls, c => c.StartsWith("Spawn"));
        Assert.Equal("RemoveTryMod", calls[^1]);
    }

    [Fact] // [EDGE-cue-gates-try-effects-36][EDGE-cue-issues-8]
    public void GameRemovesOne_StopMakesNoCallForIt()
    {
        Trying();
        int n = spawner.Live.Count;
        spawner.GameRemoved(spawner.Live[0]);
        calls.Clear();
        tryer.EndAndRemove(TryEnd.Stopped);
        Assert.Equal(n - 1, calls.Count(c => c == "Remove"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-38][EDGE-cue-gates-try-effects-37]
    public void PlayerChanged_ForgottenWithoutCall()
    {
        Trying();
        player = (0x6000, 77);
        calls.Clear();
        tryer.Tick();
        Assert.Contains("Forget", calls);
        tryer.EndAndRemove(TryEnd.ZoneChanged);
        Assert.DoesNotContain("Remove", calls);
        Assert.Contains("RemoveTryMod", calls);
    }

    [Fact] // [EDGE-cue-gates-try-effects-37]
    public void NoCharacter_Logout_ForgetsAndEnds()
    {
        Trying();
        player = null;
        calls.Clear();
        tryer.Tick();
        Assert.Equal(new[] { "Forget", "RemoveTryMod" }, calls);
        Assert.Equal(TryEnd.ZoneChanged, tryer.Status.Ended);
    }

    [Fact] // [AC-cue-issues-9][EDGE-cue-gates-try-effects-56]
    public void Redraw_EffectsKept_RemovedAtStop_ModLast()
    {
        Trying();
        int n = spawner.Tracked;
        penumbra.Pending = TryPenumbraEvents.PlayerRedrawn;
        calls.Clear();
        tryer.Tick();
        Assert.Empty(calls);
        Assert.Equal(n, spawner.Tracked);
        Assert.Equal(TryPhase.Trying, tryer.Status.Phase);
        tryer.Stop(TryEnd.Stopped);
        tryer.Tick();
        Assert.Equal(Enumerable.Repeat("Remove", n).Append("RemoveTryMod"), calls);
        Assert.Empty(spawner.Live);
    }

    [Fact] // [EDGE-cue-issues-44][EDGE-cue-gates-try-effects-58]
    public void PenumbraReload_RemovesEffectsThenMod()
    {
        Trying();
        int n = spawner.Tracked;
        penumbra.Pending = TryPenumbraEvents.Reloaded;
        calls.Clear();
        tryer.Tick();
        Assert.Equal(Enumerable.Repeat("Remove", n).Append("RemoveTryMod"), calls);
        Assert.Equal(TryEnd.PenumbraReloaded, tryer.Status.Ended);
    }

    [Fact] // [EDGE-cue-issues-9]
    public void Unverified_ForgottenOnRedraw()
    {
        spawner.Verified = false;
        Trying();
        penumbra.Pending = TryPenumbraEvents.PlayerRedrawn;
        calls.Clear();
        tryer.Tick();
        Assert.Equal(new[] { "ForgetUnverified" }, calls);
        Assert.Equal(0, spawner.Tracked);
        Assert.Equal(TryPhase.Trying, tryer.Status.Phase);   // Play again works on the new draw
        tryer.PlayAgain();
        tryer.Tick();
        Assert.NotEqual(0, spawner.Tracked);
        calls.Clear();
        tryer.EndAndRemove(TryEnd.Stopped);   // no redraw since: removed
        Assert.Contains("Remove", calls);
    }

    [Fact] // [EDGE-cue-issues-11]
    public void SongStartAfterRedraw_EffectThenMod()
    {
        Trying();
        penumbra.Pending = TryPenumbraEvents.PlayerRedrawn;
        tryer.Tick();
        calls.Clear();
        Assert.True(tryer.EndAndRemove(TryEnd.SongStarted));
        Assert.Empty(spawner.Live);
        Assert.True(LastAt("Remove") >= 0 && LastAt("Remove") < At("RemoveTryMod"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-57][EDGE-cue-gates-try-effects-69][EDGE-cue-issues-10]
    public void EndDuringLoadingScreen_ForgetsNoRemove_ModStillRemoved()
    {
        Trying();
        loading = true;
        calls.Clear();
        tryer.EndAndRemove(TryEnd.Stopped);
        Assert.Equal(new[] { "Forget", "RemoveTryMod" }, calls);
    }

    [Fact] // [EDGE-cue-gates-try-effects-50][EDGE-cue-gates-try-effects-70]
    public void Unload_DespawnThenRemoveThenDisposeHook()
    {
        Trying();
        calls.Clear();
        tryer.Dispose();
        Assert.True(LastAt("Remove") < At("RemoveTryMod") && At("RemoveTryMod") < At("DisposeHook"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-70]
    public void Dispose_OffFrameworkThread_ForgetsNoRemove()
    {
        Trying();
        onThread = false;
        calls.Clear();
        tryer.Dispose();
        Assert.DoesNotContain("Remove", calls);
        Assert.Equal(new[] { "Forget", "RemoveTryMod", "DisposeHook" }, calls);
    }

    [Fact] // [EDGE-cue-gates-try-effects-49]
    public void PenumbraRefusesAdd_FailsNothingSpawned()
    {
        penumbra.AddCode = 6;
        tryer.Request(Effect());
        Ticks(3);
        Assert.Equal(TryProblem.Penumbra, tryer.Status.Problem);
        Assert.DoesNotContain(calls, c => c.StartsWith("Spawn") || c == "Hook");
        Assert.Equal(0, spawner.Tracked);
    }

    [Fact] // [EDGE-cue-gates-try-effects-67]
    public void RemovalRefused_EndAndRemoveSaysSo_ThenRetries()
    {
        Trying();
        penumbra.RemoveCode = 6;
        Assert.False(tryer.EndAndRemove(TryEnd.Applying));
        Assert.Empty(spawner.Live);   // despawned anyway, before the refused removal
        penumbra.RemoveCode = 0;
        Assert.True(tryer.EndAndRemove(TryEnd.Applying));
        calls.Clear();
        Assert.True(tryer.EndAndRemove(TryEnd.Applying));
        Assert.Empty(calls);   // known gone: no call
    }

    [Theory] // [AC-cue-gates-try-effects-10][EDGE-cue-gates-try-effects-39][EDGE-cue-gates-try-effects-59]
    [InlineData("song", TryBlock.Playing)]
    [InlineData("penumbra", TryBlock.Penumbra)]
    [InlineData("game", TryBlock.GameVersion)]
    [InlineData("character", TryBlock.NoCharacter)]
    [InlineData("textures", TryBlock.TexturesOnly)]
    [InlineData("none", TryBlock.None)]
    public void Blocked_Reasons(string what, TryBlock expected)
    {
        var e = Effect();
        switch (what)
        {
            case "song": song = true; break;
            case "penumbra": penumbra.Status = PenumbraStatus.Missing; break;
            case "game": spawner.Unavailable = true; break;
            case "character": player = null; break;
            case "textures": e = EffectFixtures.Catalogue.Effects.First(x => x.GroupName == "v6 DJ Textures"); break;
        }
        Assert.Equal(expected, tryer.Blocked(e));
        if (expected == TryBlock.None) return;
        tryer.Request(e);
        Ticks(2);
        Assert.Equal(0, fetches);   // blocked before any download
        Assert.DoesNotContain("AddTryMod", calls);
    }

    [Fact] // [AC-cue-gates-try-effects-12][EDGE-cue-gates-try-effects-41]
    public void Try_LocalOption_NoDownload_ModDisabledToo()
    {
        // an effect already in the player's DJ mod (the full release here), with an .avfx of its own
        var meta = EffectFixtures.Release;
        var inMod = MetaIndex.AllOptionIds(meta);
        var (e, option) = EffectFixtures.Catalogue.Effects
            .Where(x => inMod.Contains(x.OptionId) && !CatalogueFormat.TextureOnlyMenuIds.Contains(x.GroupId))
            .Select(x => (x, MetaIndex.Groups(meta).SelectMany(MetaIndex.Options).First(o => MetaIndex.SameId(o, x.OptionId))))
            .First(p => MetaIndex.FilesValues(p.Item2).Any(v => v.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase))
                        && MetaIndex.FilesValues(p.Item2).Any(v => !v.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)));
        // the textures last: the first of them is the one missing
        var files = MetaIndex.FilesValues(option).Distinct().OrderBy(v => v.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        string missing = files.First(v => !v.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase));
        string mod = Path.Combine(dir, "Full");
        Directory.CreateDirectory(mod);
        System.IO.File.WriteAllBytes(Path.Combine(mod, "meta.json"), UpdateFixtures.Compact(meta));
        target = target! with { Folder = mod };
        foreach (var rel in files.Where(v => v != missing))
        {
            var p = Path.Combine(mod, rel.Replace('/', '\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllText(p, "x");
        }
        penumbra.Settings = null;   // the mod is off in the collection: still tried from its files
        tryer.Request(e);
        Ticks(3);
        Assert.Equal(0, fetches);
        Assert.True(penumbra.Served.Count > 0, $"{e.GroupName} / {e.OptionName}: {tryer.Status} files {string.Join(", ", files)}");
        Assert.All(penumbra.Served.Values, v => Assert.StartsWith(mod, v));
        Assert.True(tryer.Status.Skipped >= 1, tryer.Status.ToString());
    }
}

/// <summary>A try's download: the updater's manifest, space and package checks, read-only for the DJ mod.</summary>
public sealed class EffectTryDownloadTests : IDisposable
{
    private readonly EffectEnv env = new();

    public void Dispose() => env.Dispose();

    private CatalogueEffect Aurora => env.Catalogue.Find(EffectWorld.Aurora)!;

    private static bool IsZip(string r) => r.EndsWith(".zip", StringComparison.Ordinal);

    [Fact] // [AC-cue-gates-try-effects-8][AC-cue-gates-try-effects-12]
    public async Task FetchForTry_FilesInObjectStore_ModUntouched_AddAfterTryDoesNotDownloadAgain()
    {
        var meta = env.Meta().ToJsonString();
        var (m, fileFor) = await env.Updater.FetchForTry(Aurora, CancellationToken.None);
        Assert.Equal(EffectWorld.Aurora, m.OptionId, ignoreCase: true);
        Assert.All(m.Files, f => Assert.True(System.IO.File.Exists(fileFor(f.Path)), f.Path));
        Assert.Null(fileFor("not/in/the/package.avfx"));
        Assert.Equal(meta, env.Meta().ToJsonString());   // nothing written to the mod
        Assert.Equal(1, env.Env.Source.Requests.Count(IsZip));
        Assert.True(env.Add(EffectWorld.Aurora));
        Assert.Equal(EffectPhase.Applied, env.Run().Phase);
        Assert.Equal(1, env.Env.Source.Requests.Count(IsZip));   // the Add used the try's download
    }

    [Fact] // [AC-cue-gates-try-effects-13][EDGE-cue-gates-try-effects-47]
    public async Task Try_NotEnoughSpace_DiskFullBeforeDownload()
    {
        env.Env.Free["state"] = 1000;
        var x = await Assert.ThrowsAsync<EffectTryException>(() => env.Updater.FetchForTry(Aurora, CancellationToken.None));
        Assert.Equal(TryProblem.DiskFull, x.Problem);
        Assert.True(x.NeedBytes >= Aurora.PackageSize + (64 << 20));
        Assert.DoesNotContain(env.Env.Source.Requests, IsZip);
    }

    [Fact] // [EDGE-cue-gates-try-effects-24]
    public async Task Try_ShaMismatch_Refused_NoPartFiles()
    {
        env.Env.Source.Tamper = (rel, b) => IsZip(rel) ? b.Concat(new byte[] { 1 }).ToArray() : b;
        var x = await Assert.ThrowsAnyAsync<UpdateException>(() => env.Updater.FetchForTry(Aurora, CancellationToken.None));
        Assert.Equal(UpdateProblem.ShaMismatch, x.Problem);
        var objects = Path.Combine(env.Env.State, "objects");
        Assert.True(!Directory.Exists(objects) || !Directory.EnumerateFiles(objects, "*.part").Any());
    }

    [Fact] // [EDGE-cue-gates-try-effects-59]
    public async Task ManifestWithoutAvfx_FailsBeforeTheZip()
    {
        var m = env.World.Manifest(EffectWorld.Nebula);
        // a texture-only package: its option and its files name one .atex
        var data = UpdateFixtures.B("venue/n.atex");
        var option = (System.Text.Json.Nodes.JsonObject)m.Option.DeepClone();
        option["Files"] = new System.Text.Json.Nodes.JsonObject { ["venue/n.atex"] = "venue/n.atex" };
        List<PackageFile> files = [new PackageFile("venue/n.atex", UpdateFixtures.Sha(data), data.Length)];
        env.Publish(m with { Option = option, Helpers = [], SharedHelpers = [], Files = files,
                             ContentHash = EffectManifestFormat.ContentHash(option, [], [], files) },
                    new Dictionary<string, byte[]> { ["venue/n.atex"] = data });
        var x = await Assert.ThrowsAsync<EffectTryException>(() => env.Updater.FetchForTry(env.Catalogue.Find(EffectWorld.Nebula)!, CancellationToken.None));
        Assert.Equal(TryProblem.Nothing, x.Problem);
        Assert.DoesNotContain(env.Env.Source.Requests, IsZip);
    }

    [Fact]
    public async Task GameEffect_OnlyASwapToTheGamesAvfx_Fetched()
    {
        // every game effect said "nothing in it can be played on its own": it has no files, only a swap
        var m = env.World.Manifest(EffectWorld.Nebula);
        var option = (System.Text.Json.Nodes.JsonObject)m.Option.DeepClone();
        option.Remove("Files");
        option["FileSwaps"] = new System.Text.Json.Nodes.JsonObject { ["vfx/alinapickle2.avfx"] = "vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx" };
        env.Publish(m with { Option = option, Helpers = [], SharedHelpers = [], Files = [],
                             ContentHash = EffectManifestFormat.ContentHash(option, [], [], []) }, section: EffectSection.Untested);
        var (got, fileFor) = await env.Updater.FetchForTry(env.Catalogue.Find(EffectWorld.Nebula)!, CancellationToken.None);
        Assert.Empty(got.Files);
        Assert.Null(fileFor("vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx"));   // the game serves its own file
    }
}
