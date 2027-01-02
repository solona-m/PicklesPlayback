using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;
using W = PicklesPlayback.Tests.Support.WingFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

/// <summary>The DJ mod keeps its meta.json, through the whole updater (docs/design/mod-update.md, "Crashes").</summary>
public class MissingMetaTests
{
    private const string MetaFile = "meta.json", MetaCopy = "meta.json.cu-old";

    private static string Why(UpdateEnv env) =>
        env.Updater.Status + " | " + env.Updater.Effect + " | " + string.Join(" / ", env.Log.Lines.Select(l => l.Text));

    private static UpdateEnv Staged() => ModUpdateEndToEndTests.Setup((_, f) => f["venue/nebula.avfx"] = B("nebula v2"));

    /// <summary>Updated, and the look after it is over.</summary>
    private static UpdateEnv Updated()
    {
        var env = Staged();
        env.Run(5);
        Assert.True(env.Updater.Status.Phase == UpdatePhase.Applied, Why(env));
        return env;
    }

    private static EffectEnv WithEffects()
    {
        var e = new EffectEnv();
        e.Env.Run(3);
        return e;
    }

    private static string Full(UpdateEnv env, string rel) => Path.Combine(env.ModFolder, rel.Replace('/', '\\'));

    private static string Journal(UpdateEnv env) => Path.Combine(env.State, "journal.json");

    /// <summary>A change the game stopped in: swapped in, its journal still there.</summary>
    private static void Interrupt(UpdateEnv env, bool committed = false, string? folder = null)
    {
        folder ??= env.ModFolder;
        var a = new UpdateApplier(env.State);
        byte[] old = File.ReadAllBytes(Path.Combine(folder, MetaFile));
        var changed = MetaFormat.Parse(old);
        changed["Description"] = "from the interrupted change";
        byte[] merged = Compact(changed);
        var plan = new UpdatePlan([], [], [], []);
        a.Stage(folder, plan, new ObjectStore(Path.Combine(env.State, "objects")), merged, CancellationToken.None);
        a.Swap(Ident, folder, 2, plan, Sha(old), Sha(merged));
        if (!committed) File.WriteAllBytes(a.JournalPath, JsonSerializer.SerializeToUtf8Bytes(a.ReadJournal()! with { Committed = false }));
    }

    private static int Count(UpdateEnv env, string text) => env.Log.Lines.Count(l => l.Text.Contains(text));
    private const string PutBack = "it was put back from the copy", WrittenBack = "it was written back", NoCopy = "there is no copy left";

    private static void NoPaths(UpdateEnv env) =>
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains(env.Temp, StringComparison.OrdinalIgnoreCase) || l.Text.Contains(UpdateEnv.Dir));

    private static void SaysInUse(UpdateStatus s) => Assert.Equal(Strings.ModUpdate.ProblemLocked, ModUpdateViewModel.ProblemText(s));

    private static void Ticks(ModUpdater updater, UpdateEnv env, int n)
    {
        for (int i = 0; i < n; i++) { updater.Tick(); env.Now += TimeSpan.FromSeconds(6); }
    }

    // ---- recovery ----

    [Fact] // [AC-missing-meta-2] [AC-missing-meta-8] [AC-missing-meta-9]
    public void RestartPutsMetaBackAndPenumbraListsTheMod()
    {
        using var env = Updated();
        var before = env.ReadFile(MetaFile);
        Interrupt(env);
        File.Delete(Full(env, MetaFile));
        env.Penumbra.Mods.Clear();   // Penumbra started without it
        env.Build();
        Assert.Equal(before, env.ReadFile(MetaFile));
        env.Run(1);
        Assert.True(env.Penumbra.Mods.ContainsKey(UpdateEnv.Dir), Why(env));
        Assert.Equal(1, Count(env, PutBack));
        NoPaths(env);
        env.Run(5);
        Assert.Equal(1, env.Penumbra.Adds);
    }

    [Theory] // [AC-missing-meta-3] [EDGE-missing-meta-1] [EDGE-missing-meta-2]
    [InlineData("\0\0\0\0")]
    [InlineData("null")]
    [InlineData("{}")]
    public void DamagedJournal_RestartRestoresMeta_NextUpdateApplies(string journal)
    {
        using var env = Updated();
        var before = env.ReadFile(MetaFile);
        Interrupt(env);
        File.Delete(Full(env, MetaFile));
        File.WriteAllText(Journal(env), journal);
        env.Build();
        Assert.Equal(before, env.ReadFile(MetaFile));
        Assert.Equal(1, Count(env, PutBack));
        var (m3, f3) = V1();
        f3["venue/nebula.avfx"] = B("nebula v3");
        m3["Version"] = "6.47";
        env.Publisher.Publish(m3, f3);
        env.Updater.CheckNow();
        env.Run(2);
        Assert.Equal(B("nebula v3"), env.ReadFile("venue/nebula.avfx"));
    }

    [Theory] // [AC-missing-meta-5] [AC-missing-meta-9]
    [InlineData("\0\0\0\0")]
    [InlineData("{\"FileVersion\":4,\"Na")]
    public void BrokenMetaAfterAPowerCut_RolledBackAndLogged(string broken)
    {
        using var env = Updated();
        var before = env.ReadFile(MetaFile);
        Interrupt(env, committed: true);
        File.WriteAllText(Full(env, MetaFile), broken);
        env.Build();
        Assert.Equal(before, env.ReadFile(MetaFile));
        Assert.Equal(1, Count(env, PutBack));
    }

    [Theory] // [AC-missing-meta-7] [AC-missing-meta-8] [EDGE-missing-meta-24]
    [InlineData(false)]
    [InlineData(true)]
    public void SameSession_CheckPutsMetaBack_NextCheckAfterTheBackoff_UpToDate(bool checkNow)
    {
        using var env = Updated();
        var before = env.ReadFile(MetaFile);
        File.Move(Full(env, MetaFile), Full(env, MetaCopy));
        env.Penumbra.Mods.Clear();
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal(before, env.ReadFile(MetaFile));
        env.Run(3);
        Assert.Equal(1, env.Penumbra.Adds);
        Assert.Equal(UpdatePhase.NotEnrolled, env.Updater.Status.Phase);   // not at once: Penumbra goes over the files
        if (checkNow) env.Updater.CheckNow();
        else env.Now += ModUpdater.FirstBackoff;
        env.Run(1);
        Assert.True(env.Updater.Status.Phase == UpdatePhase.UpToDate, Why(env));
    }

    [Fact] // [AC-missing-meta-7]
    public void SameSession_EffectChangePutsMetaBackFirst()
    {
        using var e = WithEffects();
        File.Move(Full(e.Env, MetaFile), Full(e.Env, MetaCopy));
        e.Add(EffectWorld.Aurora);
        Assert.True(e.Run().Phase == EffectPhase.Applied, Why(e.Env));
        Assert.Contains(EffectWorld.Aurora, MetaIndex.AllOptionIds(e.Meta()));
        Assert.Equal(1, Count(e.Env, PutBack));
    }

    [Fact] // [EDGE-missing-meta-21]
    public void MetaHeldAtRecovery_SaysInUse_ThenRecovers()
    {
        using var env = Updated();
        File.Copy(Full(env, MetaFile), Full(env, MetaCopy));
        File.WriteAllText(Full(env, MetaFile), "");
        using (new FileStream(Full(env, MetaFile), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            env.Updater.CheckNow();
            env.Run(1);
            SaysInUse(env.Updater.Status);
            Assert.True(env.Exists(MetaCopy));
        }
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal("6.46", env.Meta()["Version"]!.GetValue<string>());
        Assert.True(env.Updater.Status.Phase == UpdatePhase.UpToDate, Why(env));
    }

    [Fact] // [EDGE-missing-meta-14]
    public void ModDeletedWithJournalLeft_NothingCreatedOrAdded()
    {
        using var env = Updated();
        Interrupt(env);
        Directory.Delete(env.ModFolder, true);
        env.Penumbra.Mods.Clear();
        env.Build();
        env.Run();
        Assert.False(Directory.Exists(env.ModFolder));
        Assert.Equal(0, env.Penumbra.Adds);
        Assert.False(File.Exists(Journal(env)));
        Assert.Equal(0, Count(env, NoCopy));
    }

    [Theory] // [EDGE-missing-meta-15]
    [InlineData("elsewhere")]
    [InlineData(@"penumbra\nested")]
    public void RecoveredFolderOutsidePenumbrasRoot_NotAdded(string parent)
    {
        using var env = Updated();
        string folder = Path.Combine(env.Temp, parent, "Other DJ");
        Directory.CreateDirectory(folder);
        File.Copy(Full(env, MetaFile), Path.Combine(folder, MetaFile));
        Interrupt(env, folder: folder);
        File.Delete(Path.Combine(folder, MetaFile));
        int reloads = env.Penumbra.Reloads;
        env.Build();
        env.Run(1);
        Assert.True(File.Exists(Path.Combine(folder, MetaFile)));
        Assert.Equal((0, reloads), (env.Penumbra.Adds, env.Penumbra.Reloads));
    }

    [Fact] // [EDGE-missing-meta-25]
    public void ListedInAnotherCase_ReloadedNotAdded()
    {
        using var env = Updated();
        env.Penumbra.Mods.Clear();
        env.Penumbra.Mods[UpdateEnv.Dir.ToUpperInvariant()] = "DJ Test Mod";
        Interrupt(env);
        int reloads = env.Penumbra.Reloads;
        env.Build();
        env.Run(1);
        Assert.Equal((0, reloads + 1), (env.Penumbra.Adds, env.Penumbra.Reloads));
        Assert.Single(env.Penumbra.Mods);
    }

    [Fact] // [AC-missing-meta-9]
    public void MetaMissingWithoutACopy_LoggedOnce()
    {
        using var env = Updated();
        File.Delete(Full(env, MetaFile));
        for (int i = 0; i < 3; i++) { env.Updater.CheckNow(); env.Run(1); }
        Assert.Equal(1, Count(env, NoCopy));
        NoPaths(env);
        Assert.False(env.Exists(MetaFile));
    }

    [Theory] // [AC-missing-meta-7] [EDGE-missing-meta-35]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SongOn_RollbackAndReloadWait(bool editor, bool effectChange)
    {
        using var e = WithEffects();
        var env = e.Env;
        var original = env.ReadFile(MetaFile);
        Interrupt(env);
        var half = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        int reloads = env.Penumbra.Reloads;
        if (editor) env.Editor.IsRunning = true;
        else env.Song = true;
        if (effectChange)
        {
            e.Add(EffectWorld.Aurora);
            var s = e.Run();
            Assert.Equal((EffectPhase.Failed, UpdateProblem.Locked), (s.Phase, s.Problem));
        }
        else
        {
            env.Updater.CheckNow();
            env.Run(2);
            SaysInUse(env.Updater.Status);
        }
        Assert.Equal(half, ModUpdateEndToEndTests.Snapshot(env.ModFolder));
        Assert.True(File.Exists(Journal(env)));
        Assert.Equal(reloads, env.Penumbra.Reloads);
        env.Editor.IsRunning = env.Song = false;
        env.Now += ModUpdater.FirstBackoff;
        env.Updater.CheckNow();
        env.Run(2);
        Assert.Equal(original, env.ReadFile(MetaFile));
        Assert.False(File.Exists(Journal(env)));
        Assert.Equal(reloads + 1, env.Penumbra.Reloads);
    }

    [Theory] // [EDGE-missing-meta-35]
    [InlineData(false)]
    [InlineData(true)]
    public void SongOn_RestoredMetaIsReloadedAfterTheSong(bool dropped)
    {
        using var env = Updated();
        int calls = env.Penumbra.Reloads;
        File.Move(Full(env, MetaFile), Full(env, MetaCopy));
        if (dropped) env.Penumbra.Mods.Clear();
        env.Song = true;
        env.Updater.CheckNow();
        env.Run(3);
        Assert.True(env.Exists(MetaFile));
        Assert.Equal(calls, env.Penumbra.Reloads + env.Penumbra.Adds);
        env.Song = false;
        env.Run(1);
        Assert.Equal(calls + 1, env.Penumbra.Reloads + env.Penumbra.Adds);
        Assert.Equal(dropped ? 1 : 0, env.Penumbra.Adds);
    }

    // ---- during a change ----

    [Fact] // [AC-missing-meta-4]
    public void MetaEditedAfterTheEffectCheck_PlannedAgainAndEditKept()
    {
        using var e = WithEffects();
        bool edited = false;
        e.Env.BackgroundHook = work =>
        {
            bool check = e.Updater.Effect.Phase == EffectPhase.Ready;   // the file check just before the swap
            work().GetAwaiter().GetResult();
            if (check && !edited)
            {
                edited = true;
                var mine = e.Meta();
                mine["Description"] = "mine";
                e.Env.WriteMeta(mine);
            }
            return Task.CompletedTask;
        };
        e.Add(EffectWorld.Aurora);
        Assert.True(e.Run().Phase == EffectPhase.Applied, Why(e.Env));
        Assert.True(edited);
        Assert.Equal("mine", e.Meta()["Description"]!.GetValue<string>());
        Assert.Contains(EffectWorld.Aurora, MetaIndex.AllOptionIds(e.Meta()));
        Assert.Equal(1, Count(e.Env, "planning again"));
    }

    /// <summary>One change through the updater, and how it ended.</summary>
    private static UpdateProblem Change(UpdateEnv env, EffectEnv? e)
    {
        if (e == null)
        {
            env.Run(1);
            return env.Updater.Status.Phase == UpdatePhase.Applied ? UpdateProblem.None : env.Updater.Status.Problem;
        }
        e.Add(EffectWorld.Aurora);
        var s = e.Run();
        return s.Phase == EffectPhase.Applied ? UpdateProblem.None : s.Problem;
    }

    [Theory] // [AC-missing-meta-5]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void MetaGoneAfterReload_WrittenAgainOrUndone(bool effect, int times)
    {
        using var e = effect ? WithEffects() : null;
        using var own = effect ? null : Staged();
        var env = e?.Env ?? own!;
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        int n = 0;
        env.Penumbra.OnReload = () => { if (++n <= times) File.Delete(Full(env, MetaFile)); };
        var problem = Change(env, e);
        Assert.True(problem == (times == 1 ? UpdateProblem.None : UpdateProblem.MetaRewritten), problem + " " + Why(env));
        Assert.True(env.Penumbra.Mods.ContainsKey(UpdateEnv.Dir), Why(env));
        Assert.True(env.Exists(MetaFile));
        if (times == 2) Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(env.ModFolder).Where(f => before.ContainsKey(f.Key) || f.Key != CopyMarker.FileName).ToDictionary());
    }

    [Theory] // [AC-missing-meta-5] [EDGE-missing-meta-22]
    [InlineData(false)]
    [InlineData(true)]
    public void MetaDeletedBeforeTheTidy_UndoneAtTheNextCheck(bool uninstall)
    {
        using var e = WithEffects();
        if (uninstall)
        {
            e.Add(EffectWorld.Aurora);
            e.Run();
            e.Updater.DismissEffect();
            e.Env.Run(3);
        }
        var before = e.Env.ReadFile(MetaFile);
        bool gone = false;
        e.Env.BackgroundHook = work =>
        {
            if (!gone && File.Exists(Journal(e.Env))) { gone = true; File.Delete(Full(e.Env, MetaFile)); }
            work().GetAwaiter().GetResult();
            return Task.CompletedTask;
        };
        if (uninstall) e.Remove(EffectWorld.Aurora);
        else e.Add(EffectWorld.Aurora);
        e.Run();
        Assert.True(gone);
        Assert.True(e.Env.Exists(MetaCopy), Why(e.Env));
        e.Env.Run(3);
        Assert.Equal(before, e.Env.ReadFile(MetaFile));
        Assert.Equal(uninstall, e.Env.Exists("venue/aurora.avfx"));
        Assert.False(File.Exists(Journal(e.Env)));
        Assert.Equal(0, Count(e.Env, WrittenBack));
    }

    [Fact] // [EDGE-missing-meta-12]
    public void RewriteFails_UpdateUndone_NoJournalLeft()
    {
        using var env = Staged();
        var before = env.ReadFile(MetaFile);
        int n = 0;
        env.Penumbra.OnReload = () =>
        {
            if (++n != 1) return;
            File.WriteAllText(Full(env, MetaFile), "{\"penumbra's\":1}");
            Directory.CreateDirectory(Full(env, MetaFile + ".cu-new"));   // ours can't be written
        };
        env.Run(1);
        Assert.Equal(UpdateProblem.MetaRewritten, env.Updater.Status.Problem);
        Assert.Equal(before, env.ReadFile(MetaFile));
        Assert.Equal(B("nebula"), env.ReadFile("venue/nebula.avfx"));
        Assert.False(File.Exists(Journal(env)));
    }

    [Theory] // [EDGE-missing-meta-11]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoStoppedByAHeldMeta_FinishedAtTheNextCheck(bool effect)
    {
        using var e = effect ? WithEffects() : null;
        using var own = effect ? null : Staged();
        var env = e?.Env ?? own!;
        var before = env.ReadFile(MetaFile);
        FileStream? hold = null;
        env.Penumbra.OnReload = () =>
        {
            if (hold != null) return;
            File.WriteAllText(Full(env, MetaFile), "{\"Groups\":[],\"penumbra's\":1}");
            hold = new FileStream(Full(env, MetaFile), FileMode.Open, FileAccess.Read, FileShare.Read);
        };
        Assert.Equal(UpdateProblem.Locked, Change(env, e));
        Assert.True(File.Exists(Journal(env)));
        Assert.True(env.Exists(MetaFile));
        hold!.Dispose();
        env.Song = true;
        env.Run(1);      // waits for the song
        Assert.True(File.Exists(Journal(env)));
        env.Song = false;
        env.Config.ModUpdateAuto = false;   // the release itself isn't what is tested
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal(before, env.ReadFile(MetaFile));
        Assert.False(File.Exists(Journal(env)));
        Assert.Equal(1, Count(env, "rolled back"));
    }

    [Theory] // [AC-missing-meta-8]
    [InlineData(false)]
    [InlineData(true)]
    public void DroppedByPenumbra_UndoneAndListedAgain(bool effect)
    {
        using var e = effect ? WithEffects() : null;
        using var own = effect ? null : Staged();
        var env = e?.Env ?? own!;
        int n = 0;
        env.Penumbra.OnReload = () => { if (++n == 1) env.Penumbra.Mods.Clear(); };
        Assert.Equal(UpdateProblem.NotLoaded, Change(env, e));
        Assert.Equal(1, env.Penumbra.Adds);
        Assert.True(env.Penumbra.Mods.ContainsKey(UpdateEnv.Dir));
    }

    [Fact] // [EDGE-missing-meta-13]
    public void AddModRefused_KeepsTheMessage_TriedOnce()
    {
        using var env = Staged();
        env.Penumbra.RefusesAdd = true;
        int n = 0;
        env.Penumbra.OnReload = () => { if (++n == 1) env.Penumbra.Mods.Clear(); };
        env.Run(3);
        Assert.Equal(UpdateProblem.NotLoaded, env.Updater.Status.Problem);
        env.Now += ModUpdater.FirstBackoff;
        env.Run();
        Assert.Equal(1, env.Penumbra.Adds);
    }

    // ---- the look after a change ----

    private static byte[] Apply(string change, out UpdateEnv env, out IDisposable owner)
    {
        if (change is "update" or "wings")
        {
            if (change == "update") env = Staged();
            else
            {
                env = WingMod.Install(add: (m, f) => WingMod.AddDance(m, f, "Mine", WingMod.File("mine/loop.pap", W.Old())));
                env.Run(1);
                env.Updater.RemoveOldWings();
            }
            owner = env;
            env.Run(1);
            Assert.True(env.Updater.Status.Phase == UpdatePhase.Applied, Why(env));
        }
        else
        {
            var e = WithEffects();
            (env, owner) = (e.Env, e);
            e.Add(EffectWorld.Aurora);
            Assert.Equal(EffectPhase.Applied, e.Run().Phase);
            if (change == "uninstall")
            {
                e.Updater.DismissEffect();
                e.Remove(EffectWorld.Aurora);
                Assert.Equal(EffectPhase.Applied, e.Run().Phase);
            }
        }
        return env.ReadFile(MetaFile);
    }

    [Theory] // [AC-missing-meta-10] [AC-missing-meta-9]
    [InlineData("update")]
    [InlineData("wings")]
    [InlineData("add")]
    [InlineData("uninstall")]
    public void MetaGoneAfterAChange_WrittenBackAtTheLaterLook(string change)
    {
        var merged = Apply(change, out var env, out var owner);
        using var _ = owner;
        int reloads = env.Penumbra.Reloads;
        File.Delete(Full(env, MetaFile));
        env.Run(3);
        Assert.Equal(merged, env.ReadFile(MetaFile));
        Assert.Equal(1, Count(env, WrittenBack));
        NoPaths(env);
        Assert.Equal((reloads, 0), (env.Penumbra.Reloads, env.Penumbra.Adds));
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Theory] // [AC-missing-meta-10]
    [InlineData(false)]
    [InlineData(true)]
    public void MetaGoneAfterAnUndo_OriginalWrittenBack(bool effect)
    {
        using var e = effect ? WithEffects() : null;
        using var own = effect ? null : Staged();
        var env = e?.Env ?? own!;
        var before = env.ReadFile(MetaFile);
        int n = 0;
        env.Penumbra.RewriteOnReload = _ => ++n <= 2 ? B("{\"rewritten\":true}") : null;
        Assert.Equal(UpdateProblem.MetaRewritten, Change(env, e));
        Assert.Equal(before, env.ReadFile(MetaFile));
        File.Delete(Full(env, MetaFile));
        env.Run(3);
        Assert.Equal(before, env.ReadFile(MetaFile));
        Assert.Equal(1, Count(env, WrittenBack));
    }

    [Theory] // [AC-missing-meta-10]
    [InlineData(false)]
    [InlineData(true)]
    public void MetaAndItsCopyGoneDuringAChange_OriginalWrittenBackAtOnce(bool effect)
    {
        using var e = effect ? WithEffects() : null;
        using var own = effect ? null : Staged();
        var env = e?.Env ?? own!;
        var before = env.ReadFile(MetaFile);
        int n = 0;
        env.Penumbra.OnReload = () =>
        {
            if (++n <= 2) File.Delete(Full(env, MetaFile));
            if (n == 2) File.Delete(Full(env, MetaCopy));   // the undo has nothing to put back
        };
        Assert.Equal(UpdateProblem.MetaRewritten, Change(env, e));
        Assert.Equal(before, env.ReadFile(MetaFile));
        Assert.Equal(1, Count(env, WrittenBack));
        Assert.True(env.Penumbra.Mods.ContainsKey(UpdateEnv.Dir));
    }

    [Fact] // [AC-missing-meta-8]
    public void NoMetaToLoad_PenumbraIsntAskedToAddTheMod()
    {
        using var env = Staged();
        int n = 0;
        env.Penumbra.OnReload = () =>
        {
            if (++n <= 2) File.Delete(Full(env, MetaFile));
            if (n != 2) return;
            File.Delete(Full(env, MetaCopy));
            Directory.CreateDirectory(Full(env, MetaFile + ".cu-new"));   // and it can't be written back
        };
        env.Run(1);
        Assert.False(env.Exists(MetaFile));
        Assert.Equal(2, n);   // the reload and the one second try; no AddMod after the undo
    }

    [Fact] // [EDGE-missing-meta-34]
    public void LookWaitsForItsTime_WhileAnEffectChangeHoldsTheUpdater()
    {
        using var e = WithEffects();
        e.Add(EffectWorld.Aurora);
        e.Run();
        var env = e.Env;
        e.Updater.DismissEffect();
        env.Song = true;
        env.Now -= TimeSpan.FromSeconds(6);   // the run moved on after the change
        e.Add(EffectWorld.Nebula);
        for (int i = 0; i < 4; i++) e.Updater.Tick();
        Assert.True(e.Updater.Effect.Phase is EffectPhase.Ready or EffectPhase.Waiting, Why(env));
        var merged = env.ReadFile(MetaFile);
        e.Updater.CheckNow();
        File.Delete(Full(env, MetaFile));
        for (int i = 0; i < 20; i++) e.Updater.Tick();
        Assert.False(env.Exists(MetaFile));   // no check can start: not looked at on every frame
        env.Now += ModUpdater.MetaLookAfter;
        e.Updater.Tick();
        Assert.Equal(merged, env.ReadFile(MetaFile));
    }

    [Fact] // [EDGE-missing-meta-28]
    public void LaterLook_LeavesAnotherReadableMetaAlone()
    {
        Apply("update", out var env, out var owner);
        using var _ = owner;
        var mine = env.Meta();
        mine["Description"] = "Penumbra's own";
        env.WriteMeta(mine);
        var written = env.ReadFile(MetaFile);
        env.Run(4);
        Assert.Equal(written, env.ReadFile(MetaFile));
        File.Delete(Full(env, MetaFile));   // the look is over: not ours to bring back any more
        env.Run(4);
        Assert.False(env.Exists(MetaFile));
    }

    [Theory] // [EDGE-missing-meta-29]
    [InlineData(true)]
    [InlineData(false)]
    public void LaterLook_ModRemoved_WritesNothing(bool folderToo)
    {
        Apply("update", out var env, out var owner);
        using var _ = owner;
        if (folderToo) Directory.Delete(env.ModFolder, true);
        else File.Delete(Full(env, MetaFile));
        env.Penumbra.Mods.Clear();
        env.Run(5);
        Assert.False(env.Exists(MetaFile));
        Assert.Equal(!folderToo, Directory.Exists(env.ModFolder));
        Assert.Equal(folderToo ? 0 : 1, Count(env, "doesn't list the mod any more"));
        NoPaths(env);
    }

    [Theory] // [EDGE-missing-meta-30]
    [InlineData("freed")]
    [InlineData("not writable")]
    [InlineData("never")]
    [InlineData("no list")]
    public void LaterLook_HeldMeta_TriedAgainThenGivenUp(string how)
    {
        var merged = Apply("update", out var env, out var owner);
        using var _ = owner;
        if (how == "no list")
        {
            File.Delete(Full(env, MetaFile));
            env.Now += ModUpdater.MetaLookAfter;
            env.Penumbra.ListFails = 2;
            env.Run(2);
            Assert.False(env.Exists(MetaFile));
            env.Run(1);
            Assert.Equal(merged, env.ReadFile(MetaFile));
            return;
        }
        File.WriteAllText(Full(env, MetaFile), "");
        env.Now += ModUpdater.MetaLookAfter;
        using (new FileStream(Full(env, MetaFile), FileMode.Open, FileAccess.Read, how == "not writable" ? FileShare.Read : FileShare.None))
            env.Run(how != "never" ? 2 : ModUpdater.MetaLookTries);
        Assert.Equal(how != "never" ? 0 : 1, Count(env, "couldn't check"));
        env.Run(3);
        if (how != "never") Assert.Equal(merged, env.ReadFile(MetaFile));
        else Assert.Empty(env.ReadFile(MetaFile));
        Assert.Equal(how != "never" ? 1 : 0, Count(env, WrittenBack));
    }

    [Fact] // [EDGE-missing-meta-32]
    public void LaterLook_DroppedByANewChange()
    {
        using var e = WithEffects();
        e.Add(EffectWorld.Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Updater.DismissEffect();
        Assert.True(e.Add(EffectWorld.Nebula));
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        var second = e.Env.ReadFile(MetaFile);
        File.Delete(Full(e.Env, MetaFile));
        e.Env.Run(4);
        Assert.Equal(second, e.Env.ReadFile(MetaFile));
        Assert.Contains(EffectWorld.Nebula, MetaIndex.AllOptionIds(e.Meta()));
    }

    [Fact] // [EDGE-missing-meta-32]
    public void LaterLook_DroppedByAnUnload()
    {
        Apply("update", out var env, out var owner);
        using var _ = owner;
        File.Delete(Full(env, MetaFile));
        env.Updater.Dispose();
        env.Run(4);
        Assert.False(env.Exists(MetaFile));
    }

    [Fact] // [EDGE-missing-meta-33]
    public void LaterLook_JournalStillThere_RecoveryUndoesTheChange()
    {
        using var env = Staged();
        var original = env.ReadFile(MetaFile);
        env.Config.ModUpdateAuto = true;
        Directory.CreateDirectory(env.State);
        File.WriteAllText(Path.Combine(env.State, "backup"), "in the way");   // the old files can't be moved there
        env.Run(1);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.True(File.Exists(Journal(env)));
        env.Config.ModUpdateAuto = false;   // or the check after the undo installs it again
        File.Delete(Full(env, MetaFile));
        env.Run(3);
        Assert.Equal(original, env.ReadFile(MetaFile));
        Assert.Equal(B("nebula"), env.ReadFile("venue/nebula.avfx"));
        Assert.Equal(0, Count(env, WrittenBack));
        Assert.False(File.Exists(Journal(env)));
    }

    [Theory] // [AC-missing-meta-10] [EDGE-missing-meta-34]
    [InlineData("check again")]
    [InlineData("update set aside")]
    [InlineData("second effect")]
    public void LookRunsBeforeAFollowUp(string next)
    {
        EffectEnv? e = null;
        UpdateEnv env;
        if (next == "check again")
        {
            env = WingMod.Install(add: (m, f) => WingMod.AddDance(m, f, "Mine", WingMod.File("mine/loop.pap", W.Old())));
            env.Run(1);
            var (meta, files) = WingMod.Release(version: "6.589");
            files["venue/nebula.avfx"] = B("nebula v2");
            env.Publisher.Publish(meta, files);
            env.Updater.CheckNow();
            env.Run(1);
            Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        }
        else
        {
            e = WithEffects();
            env = e.Env;
            if (next == "update set aside")
            {
                var v2 = (JsonObject)e.World.Release.DeepClone();
                v2["Version"] = "6.587";
                env.Publisher.Publish(v2, e.ReleaseFileBytes);
                env.Song = true;
                env.Updater.CheckNow();
                env.Run(1);
                Assert.Equal(UpdatePhase.Waiting, env.Updater.Status.Phase);
            }
            e.Add(EffectWorld.Aurora);
            env.Song = false;
            Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        }
        using var _ = (IDisposable?)e ?? env;
        File.Delete(Full(env, MetaFile));
        if (next == "second effect")
        {
            e!.Updater.DismissEffect();
            e.Add(EffectWorld.Nebula);
            Assert.True(e.Run().Phase == EffectPhase.Applied, Why(env));
            Assert.Contains(EffectWorld.Aurora, MetaIndex.AllOptionIds(e.Meta()));
        }
        else env.Run(1);
        Assert.Equal(1, Count(env, WrittenBack));
        Assert.Equal(0, Count(env, NoCopy));
        Assert.NotEqual(UpdatePhase.NotEnrolled, env.Updater.Status.Phase);
        Assert.True(env.Exists(MetaFile));
    }

    // ---- two game clients ----

    [Fact] // [AC-missing-meta-6]
    public void SecondClient_ChecksNothing_SaysInUse_TakesOverAfterTheFirstCloses()
    {
        using var env = Staged();
        using var second = env.SecondClient();
        Ticks(second, env, 3);
        SaysInUse(second.Status);
        Assert.Equal(UpdatePhase.Failed, second.Status.Phase);
        Assert.Empty(env.Source.Requests);
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
        Assert.Equal(1, Count(env, "another game client"));
        env.Updater.Dispose();
        second.CheckNow();
        Ticks(second, env, 2);
        Assert.Equal(UpdatePhase.Applied, second.Status.Phase);
        Assert.Equal(B("nebula v2"), env.ReadFile("venue/nebula.avfx"));
    }

    [Fact] // [AC-missing-meta-6]
    public void SecondClient_LooksAgainByItself()
    {
        using var env = Staged();
        using var second = env.SecondClient();
        Ticks(second, env, 1);
        env.Updater.Dispose();
        Ticks(second, env, 2);
        Assert.Equal(UpdatePhase.Failed, second.Status.Phase);
        env.Now += ModUpdater.FirstBackoff;
        Ticks(second, env, 2);
        Assert.Equal(UpdatePhase.Applied, second.Status.Phase);
    }

    [Fact] // [AC-missing-meta-6] [EDGE-missing-meta-23]
    public void SecondClientWithItsOwnStateFolder_LeavesTheModAlone()
    {
        using var env = Staged();
        env.Song = true;
        env.Run(2);   // staged, and waiting for the song
        string own = Path.Combine(env.Temp, "state2");
        foreach (var f in Directory.GetFiles(env.State, "*", SearchOption.AllDirectories))
        {   // it knows the same copy
            string to = Path.Combine(own, Path.GetRelativePath(env.State, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        var staged = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        Assert.Contains(staged.Keys, k => k.EndsWith(".cu-new"));
        using var second = env.SecondClient(own);
        Ticks(second, env, 2);
        Assert.Equal(staged, ModUpdateEndToEndTests.Snapshot(env.ModFolder));
        env.Song = false;
        env.Run(1);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
    }

    [Fact] // [AC-missing-meta-6] [EDGE-missing-meta-16]
    public void SecondClientStartingMidChange_LeavesItAlone()
    {
        using var env = Staged();
        ModUpdater? second = null;
        bool intact = false;
        env.Penumbra.OnReload = () =>
        {
            if (second != null) return;
            second = env.SecondClient();
            intact = File.Exists(Journal(env)) && env.Exists(MetaCopy) && env.Exists("venue/nebula.avfx.cu-old");
        };
        env.Run(1);
        using var _ = second;
        Assert.True(intact);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
    }

    [Fact] // [EDGE-missing-meta-17]
    public void SecondClient_EffectChangeFailsAndWritesNothing()
    {
        using var e = WithEffects();
        using var second = e.Env.SecondClient();
        var before = ModUpdateEndToEndTests.Snapshot(e.Env.ModFolder);
        second.RequestEffect(new EffectRequest(EffectAction.Add, EffectWorld.Aurora, "Aurora", e.Catalogue.Find(EffectWorld.Aurora), e.Catalogue));
        Ticks(second, e.Env, 3);
        Assert.Equal((EffectPhase.Failed, UpdateProblem.Locked), (second.Effect.Phase, second.Effect.Problem));
        Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(e.Env.ModFolder));
        Assert.Empty(e.Records);
    }

    [Fact] // [EDGE-missing-meta-18]
    public void TakingOverLaterDoesTheStartsRecovery()
    {
        using var env = Updated();
        var before = env.ReadFile(MetaFile);
        using var second = env.SecondClient();
        Interrupt(env);
        File.Delete(Full(env, MetaFile));
        env.WriteFile("venue/stray.avfx.cu-old", B("stray"));
        env.Updater.Dispose();   // the first game crashed in the middle of a change
        second.CheckNow();
        Ticks(second, env, 1);
        Assert.Equal(before, env.ReadFile(MetaFile));
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [EDGE-missing-meta-19]
    public void LockFileCantBeOpened_StartsAndWaits()
    {
        using var env = Staged();
        env.Updater.Dispose();
        File.Delete(env.LockFile);
        Directory.CreateDirectory(env.LockFile);
        env.Build();
        env.Run(2);
        SaysInUse(env.Updater.Status);
        Assert.Equal(1, Count(env, nameof(UnauthorizedAccessException)));
        Assert.Equal(0, Count(env, "another game client"));
        NoPaths(env);
        Directory.Delete(env.LockFile);
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
    }

    [Fact] // [EDGE-missing-meta-20]
    public void DisposeDuringAnApply_LockFreeOnlyAfterwards()
    {
        using var env = Staged();
        using var other = new UpdaterLock(env.LockFile);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool block = true;
        env.Penumbra.OnReload = () => { if (!block) return; block = false; entered.Set(); release.Wait(); };
        var apply = Task.Run(() => env.Run(1));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        var dispose = Task.Run(() => env.Updater.Dispose());
        Assert.False(dispose.Wait(300));
        Assert.False(other.TryTake());
        release.Set();
        Assert.True(dispose.Wait(TimeSpan.FromSeconds(10)));
        apply.Wait(TimeSpan.FromSeconds(10));
        Assert.True(other.TryTake());
        Assert.Equal(B("nebula v2"), env.ReadFile("venue/nebula.avfx"));
    }

    [Fact] // [EDGE-missing-meta-20]
    public void DisposeDoesntWaitForever_LockFreeOnceTheWorkEnds()
    {
        using var env = Staged();
        using var other = new UpdaterLock(env.LockFile);
        var work = new TaskCompletionSource();
        env.BackgroundHook = _ => work.Task;
        env.Run(1);
        env.Updater.Dispose();
        Assert.False(other.TryTake());   // the work may still write
        work.SetResult();
        Assert.True(SpinWait.SpinUntil(other.TryTake, TimeSpan.FromSeconds(10)));
    }

    [Fact] // [EDGE-missing-meta-27]
    public void PluginAlwaysReleasesTheUpdater()
    {
        string src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Plugin.cs")).Replace("\r\n", "\n");
        Assert.Matches(@"finally \{ modUpdater\.Dispose\(\); \}", src);
        int start = src.IndexOf("modUpdater.Start();", StringComparison.Ordinal), hook = src.IndexOf("Framework.Update += OnUpdate;", StringComparison.Ordinal);
        int rescue = src.IndexOf("        catch\n        {\n            modUpdater.Dispose();\n            throw;\n        }\n    }", StringComparison.Ordinal);
        Assert.True(start > 0 && start < hook && hook < rescue);
        Assert.Contains("SpecialFolder.LocalApplicationData), \"PicklesPlayback\", \"mod-update.lock\")", src);
    }
}
