using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;
using static PicklesPlayback.Tests.Support.WingMod;
using W = PicklesPlayback.Tests.Support.WingFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Wings;

/// <summary>Finding and removing old wings through the whole updater (docs/adr/0005).</summary>
public class OldWingsUpdateTests
{
    private const string Mine = "mine/loop.pap";

    internal static string Why(UpdateEnv env) => env.Updater.Status + " | " + string.Join(" / ", env.Log.Lines.Select(l => l.Text));

    private static void PhaseIs(UpdatePhase phase, UpdateEnv env) => Assert.True(env.Updater.Status.Phase == phase, Why(env));

    private static List<string> Offered(UpdateEnv env) => (env.Updater.Status.OldWings ?? []).Where(d => d.Fixable).Select(d => d.Name).ToList();

    private static string Originals(UpdateEnv env) => Path.Combine(env.State, "old-dances", Ident);

    private static void Again(UpdateEnv env, int ticks = 1) { env.Updater.CheckNow(); env.Run(ticks); }

    private static void Remove(UpdateEnv env, int ticks = 1) { env.Updater.RemoveOldWings(); env.Run(ticks); }

    /// <summary>Installed and checked once.</summary>
    private static UpdateEnv Offering(Action<JsonObject, Dictionary<string, byte[]>>? add = null)
    {
        var env = Install(add: add);
        env.Run(1);
        PhaseIs(UpdatePhase.UpToDate, env);
        return env;
    }

    private static void AddLater(UpdateEnv env, string name, string file, byte[] data)
    {
        var meta = env.Meta();
        var files = new Dictionary<string, byte[]>();
        AddDance(meta, files, name, File(file, data));
        env.WriteFile(file, data);
        env.WriteMeta(meta);
    }

    /// <summary>Holds a file so it can be read but not replaced.</summary>
    private static FileStream Hold(UpdateEnv env, string file, FileShare share = FileShare.Read) =>
        new(Path.Combine(env.ModFolder, file.Replace('/', '\\')), FileMode.Open, FileAccess.Read, share);

    [Fact] // [AC-old-dance-wings-1]
    public void UpToDateCopy_OffersNamedDances_WritesNothing()
    {
        using var env = Install();
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        env.Run();
        PhaseIs(UpdatePhase.UpToDate, env);
        Assert.Equal(["Mine"], Offered(env));
        Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(env.ModFolder));
        Assert.False(Directory.Exists(Originals(env)));
    }

    [Fact] // [AC-old-dance-wings-2]
    public void Remove_TakesOnlyTheWing_KeepsOptionAndChoices()
    {
        using var env = Install(add: (m, f) => AddDance(m, f, "Mine", File(Mine, W.Old()), (W.Start(Race), "mine/start.pap", W.Clean())));
        var player = Guid.NewGuid();
        env.Penumbra.Own[player] = null;
        env.Penumbra.Choose(player, MyGroup, "Mine");
        env.Run(1);
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        Remove(env, 2);
        PhaseIs(UpdatePhase.Applied, env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
        Assert.Equal(0, W.Count(env.ReadFile(Mine), W.Wing));
        var after = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        Assert.Equal(["mine\\loop.pap"], after.Where(f => before[f.Key] != f.Value).Select(f => f.Key));
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(["Mine"], env.Penumbra.OwnSettings(player, UpdateEnv.Dir, "DJ Test Mod", out _)![MyGroup]);
        Assert.Equal(0, env.Penumbra.SaveCalls);
    }

    [Fact] // [AC-old-dance-wings-3] [EDGE-old-dance-wings-24]
    public void Originals_SurviveTheNextRelease_AndAreReused()
    {
        using var env = Offering();
        Remove(env);
        string kept = Assert.Single(Directory.GetFiles(Originals(env), "*", SearchOption.AllDirectories));
        Assert.Equal(W.Old(), System.IO.File.ReadAllBytes(kept));
        var written = System.IO.File.GetLastWriteTimeUtc(kept);

        env.WriteFile(Mine, W.Old());   // put back by hand, then removed again
        Again(env);
        Remove(env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
        Assert.Equal(kept, Assert.Single(Directory.GetFiles(Originals(env), "*", SearchOption.AllDirectories)));
        Assert.Equal(written, System.IO.File.GetLastWriteTimeUtc(kept));

        var (meta, files) = Release(version: "6.589");
        files["venue/nebula.avfx"] = B("nebula v2");
        env.Publisher.Publish(meta, files);
        Again(env, 3);
        Assert.Equal(B("nebula v2"), env.ReadFile("venue/nebula.avfx"));
        Assert.Equal(W.Old(), System.IO.File.ReadAllBytes(kept));
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Fact] // [AC-old-dance-wings-3]
    public void Originals_SurviveAClearedObjectStoreAndARestart()
    {
        using var env = Offering();
        Remove(env);
        new ObjectStore(Path.Combine(env.State, "objects")).Clear();   // as every effect change ends
        env.Build();
        Again(env, 3);
        Assert.Equal(W.Old(), System.IO.File.ReadAllBytes(Assert.Single(Directory.GetFiles(Originals(env), "*", SearchOption.AllDirectories))));
    }

    [Fact] // [AC-old-dance-wings-4]
    public void SecondCheck_OffersAndWritesNothing()
    {
        using var env = Offering();
        Remove(env);
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        int reloads = env.Penumbra.Reloads;
        Again(env, 3);
        PhaseIs(UpdatePhase.UpToDate, env);
        Assert.Null(env.Updater.Status.OldWings);
        env.Updater.RemoveOldWings();   // nothing to approve
        env.Run(3);
        Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(env.ModFolder));
        Assert.Equal(reloads, env.Penumbra.Reloads);
    }

    [Theory] // [AC-old-dance-wings-5]
    [InlineData(true)]
    [InlineData(false)]
    public void UpdateToSharedWings_KeepsDances_ThenOffers(bool added)
    {
        using var env = Install(shared: false, add: added ? null : (_, _) => { });
        env.Run(1);
        PhaseIs(UpdatePhase.UpToDate, env);
        Assert.Empty(Offered(env));
        var (meta, files) = Release();
        env.Publisher.Publish(meta, files);
        Again(env);
        PhaseIs(UpdatePhase.Applied, env);
        Assert.Equal("6.588", env.Meta()["Version"]!.GetValue<string>());
        if (added) Assert.Equal(W.Old(), env.ReadFile(Mine));
        env.Source.Requests.Clear();
        env.Run(1);
        Assert.Equal(added ? ["Mine"] : [], Offered(env));
        Assert.Equal(added, env.Source.Requests.Contains("channel.json"));
        Assert.Equal("6.588", env.Updater.Notice!.Version);
    }

    [Fact] // [AC-old-dance-wings-6] [EDGE-old-dance-wings-5]
    public void OneBadBody_LeavesTheWholeDance()
    {
        byte[] odd = W.Dance([W.Wing], W.Block[0], W.Block[1]);   // the wings in a track of their own
        using var env = Offering((m, f) =>
        {
            AddDance(m, f, "Mine", File(Mine, W.Old()));
            AddDance(m, f, "Mixed", File("mixed/a.pap", W.Old()), File("mixed/b.pap", odd, OtherRace));
        });
        var mixed = Assert.Single(env.Updater.Status.OldWings!, d => !d.Fixable);
        Assert.Equal(("Mixed", 0), (mixed.Name, mixed.Files.Count));
        Remove(env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
        Assert.Equal(W.Old(), env.ReadFile("mixed/a.pap"));
        Assert.Equal(odd, env.ReadFile("mixed/b.pap"));
        Assert.Equal(["Mixed"], env.Updater.Status.OldWings!.Select(d => d.Name));
    }

    [Theory] // [AC-old-dance-wings-7]
    [InlineData("older release")]
    [InlineData("incomplete")]
    [InlineData("another mod")]
    public void LegacyIncompleteOrOtherMod_NothingOffered(string kind)
    {
        using var env = Install(shared: kind != "older release", pickles: kind != "another mod", add: (m, f) =>
        {
            AddDance(m, f, "Mine", File(Mine, W.Old()));
            if (kind != "incomplete") return;
            var g = m["Groups"]!.AsArray();   // the player deleted one of the wing timelines' groups
            g.Remove(g.OfType<JsonObject>().Last(x => x["Condition"] != null));
        });
        env.Run(3);
        Assert.Null(env.Updater.Status.OldWings);
        Remove(env, 3);
        Assert.Equal(W.Old(), env.ReadFile(Mine));
        Assert.Equal(kind == "incomplete", env.Log.Lines.Any(l => l.Text.Contains("combinations are missing")));
    }

    [Fact] // [AC-old-dance-wings-8]
    public void AutoOff_ButtonIsEnough()
    {
        using var env = Offering();
        env.Config.ModUpdateAuto = false;
        Remove(env);
        PhaseIs(UpdatePhase.Applied, env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Fact] // [AC-old-dance-wings-8] [EDGE-old-dance-wings-17]
    public void AutoOff_WaitingReleaseIsNotInstalled()
    {
        using var env = Offering();
        env.Config.ModUpdateAuto = false;
        var (meta, files) = Release(version: "6.589");
        env.Publisher.Publish(meta, files);
        Remove(env, 5);
        PhaseIs(UpdatePhase.Ready, env);
        Assert.Equal("6.588", env.Meta()["Version"]!.GetValue<string>());
        env.Updater.UpdateNow();
        env.Run(3);
        Assert.Equal("6.589", env.Meta()["Version"]!.GetValue<string>());
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Fact] // [EDGE-old-dance-wings-17]
    public void ReleaseFirst_ThenRemoval_OneClick()
    {
        using var env = Offering();
        var (meta, files) = Release(version: "6.589");
        env.Publisher.Publish(meta, files);
        Remove(env);
        Assert.Equal("6.589", env.Meta()["Version"]!.GetValue<string>());
        Assert.Equal(W.Old(), env.ReadFile(Mine));
        env.Run(1);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Fact] // [AC-old-dance-wings-9]
    public void ChatOncePerSet_NeverForAnEmptyOne()
    {
        byte[] odd = W.Dance([W.Wing], W.Block[0], W.Block[1]);
        using var env = Install(add: (m, f) =>
        {
            AddDance(m, f, "Mine", File(Mine, W.Old()));
            AddDance(m, f, "Odd", File("odd/loop.pap", odd));
        });
        env.Run();
        Assert.Contains("1 dances you added still have the old wings", Assert.Single(env.Chat));
        env.Build();   // a restart
        env.Run();
        Again(env, 3);
        Assert.Single(env.Chat);
        AddLater(env, "Second", "second/loop.pap", W.Old("vfx/second.avfx"));
        Again(env, 3);
        Assert.Equal(2, env.Chat.Count);
        Assert.StartsWith("2 dances", env.Chat[1]);
        Remove(env, 3);
        Again(env, 3);
        Assert.Equal(3, env.Chat.Count);
        Assert.Equal("Removed the old wings from 2 dances.", env.Chat[2]);
        Assert.Equal(["Odd"], env.Updater.Status.OldWings!.Select(d => d.Name));
    }

    [Fact] // [AC-old-dance-wings-9] [EDGE-old-dance-wings-21]
    public void OpenNoticeIsKept_CountAdded()
    {
        using var env = Install(shared: false);
        env.Run(1);
        var (meta, files) = Release();
        env.Publisher.Publish(meta, files, notes: "New wings!");
        Again(env, 2);
        Remove(env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
        var n = env.Updater.Notice!;
        Assert.Equal(("New wings!", 1, 0), (n.Notes, n.OldWings, n.Rebased));

        env.Updater.DismissNotice();
        env.WriteFile(Mine, W.Old());
        Again(env);
        Remove(env);
        n = env.Updater.Notice!;
        Assert.Equal(("", 1, 0), (n.Notes, n.OldWings, n.Rebased));
    }

    [Fact] // [AC-old-dance-wings-9]
    public void SettingsNotSaved_RemovalStillCounts()
    {
        using var env = Offering();
        env.Penumbra.OnReload = () => env.SaveConfig = () => throw new IOException("full");
        Remove(env);
        PhaseIs(UpdatePhase.Applied, env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
        Assert.Equal(2, env.Chat.Count);
    }

    [Fact] // [AC-old-dance-wings-10]
    public void LockedFile_RollsBack_AndRetries()
    {
        using var env = Offering((m, f) =>
        {
            AddDance(m, f, "Mine", File(Mine, W.Old()));
            AddDance(m, f, "Second", File("second/loop.pap", W.Old()));
        });
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        using (Hold(env, "second/loop.pap"))
        {
            Remove(env);
            Assert.Equal((UpdatePhase.Failed, UpdateProblem.Locked), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        }
        Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(env.ModFolder).Where(f => !f.Key.EndsWith(ModPaths.NewSuffix)).ToDictionary());
        env.Now += ModUpdater.FirstBackoff;
        env.Run(1);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
        Assert.Equal(W.Clean(), env.ReadFile("second/loop.pap"));
    }

    [Fact] // [AC-old-dance-wings-10] [EDGE-old-dance-wings-26]
    public void ThreeFailedApplies_Stop_OfferStays()
    {
        using var env = Offering();
        int failures = 0;
        env.Penumbra.OnReload = () => failures++;
        env.Penumbra.RewriteOnReload = _ => failures % 3 != 0 ? B("{\"rewritten\":true}") : null;   // both checks fail; the third reload is the undo
        var start = env.Now;
        var tries = new List<TimeSpan>();
        env.Updater.RemoveOldWings();
        for (int i = 0; i < 4 * 60; i++)
        {
            int had = failures;
            env.Run(1);
            if (failures > had) tries.Add(env.Now - start);
            env.Now += TimeSpan.FromSeconds(54);
        }
        Assert.Equal(3, tries.Count);
        Assert.True(tries[2] - tries[1] > tries[1] - tries[0], string.Join(", ", tries));
        Assert.Equal(W.Old(), env.ReadFile(Mine));
        PhaseIs(UpdatePhase.UpToDate, env);
        Assert.Equal(["Mine"], Offered(env));

        env.Penumbra.RewriteOnReload = _ => null;
        Remove(env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Theory] // [EDGE-old-dance-wings-16]
    [InlineData("changed")]
    [InlineData("new body file")]
    public void ChangedAfterOffer_NotCovered(string kind)
    {
        using var env = Offering();
        byte[] other = W.Old("vfx/other.avfx");
        if (kind == "changed") env.WriteFile(Mine, other);
        else
        {
            var meta = env.Meta();
            FindOption(meta, MyGroup, "Mine")["Files"]![W.Loop(OtherRace)] = "mine/other.pap";
            env.WriteFile("mine/other.pap", other);
            env.WriteMeta(meta);
        }
        byte[] now = env.ReadFile(Mine);
        Remove(env, 3);
        PhaseIs(UpdatePhase.UpToDate, env);
        Assert.Equal(now, env.ReadFile(Mine));
        Assert.Equal(["Mine"], Offered(env));
        Remove(env, 1);   // the new offer covers it
        Assert.Equal(0, W.Count(env.ReadFile(Mine), W.Wing));
    }

    [Fact] // [EDGE-old-dance-wings-16]
    public void ChangedWhileWaiting_PlansAgain()
    {
        using var env = Offering();
        env.Song = true;
        Remove(env);
        PhaseIs(UpdatePhase.Waiting, env);
        byte[] other = W.Old("vfx/other.avfx");
        env.WriteFile(Mine, other);
        env.Song = false;
        env.Run(3);
        Assert.Equal(other, env.ReadFile(Mine));
        Assert.Equal(["Mine"], Offered(env));
    }

    [Theory] // [EDGE-old-dance-wings-18]
    [InlineData(WaitReason.Song)]
    [InlineData(WaitReason.Editor)]
    [InlineData(WaitReason.OtherTemp)]
    public void WaitsForSongEditorAndOtherPlugin(WaitReason reason)
    {
        using var env = Offering();
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Song = reason == WaitReason.Song;
        env.Editor.IsRunning = reason == WaitReason.Editor;
        if (reason == WaitReason.OtherTemp) env.Penumbra.Temp[c] = new TempHolder(true, false, "Glamourer");
        Remove(env, 3);
        Assert.Equal((UpdatePhase.Waiting, reason), (env.Updater.Status.Phase, env.Updater.Status.Wait));
        Assert.Equal(W.Old(), env.ReadFile(Mine));
        env.Song = env.Editor.IsRunning = false;
        env.Penumbra.Temp.Clear();
        env.Run(1);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Theory] // [EDGE-old-dance-wings-19]
    [InlineData(true)]
    [InlineData(false)]
    public void CrashMidSwap_Recovers(bool committed)
    {
        using var env = Offering();
        string journal = Path.Combine(env.State, "journal.json");
        byte[]? saved = null;
        string mine = Path.Combine(env.ModFolder, "mine", "loop.pap");
        env.Penumbra.OnReload = () => saved ??= System.IO.File.ReadAllBytes(journal);   // the swap is done, its cleanup isn't
        Remove(env);
        env.Penumbra.OnReload = () => { };
        var j = JsonSerializer.Deserialize<Journal>(saved!)! with { Committed = committed };
        System.IO.File.WriteAllBytes(journal, JsonSerializer.SerializeToUtf8Bytes(j));
        System.IO.File.WriteAllBytes(mine + ModPaths.OldSuffix, W.Old());
        env.Build();
        Assert.Equal(committed ? W.Clean() : W.Old(), env.ReadFile(Mine));
        env.Run();
        Assert.False(System.IO.File.Exists(journal));
        Assert.Equal(committed ? [] : ["Mine"], Offered(env));
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Theory] // [EDGE-old-dance-wings-20]
    [InlineData("state")]
    [InlineData("mod")]
    public void LowSpace_LeavesTheMod_SaysHowMuch(string volume)
    {
        using var env = Offering();
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        env.Free[volume] = 1024;
        Remove(env);
        Assert.Equal((UpdatePhase.Failed, UpdateProblem.DiskFull), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        Assert.True(env.Updater.Status.NeedBytes > 1024);
        Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(env.ModFolder));
        env.Free.Clear();
        env.Now += ModUpdater.FirstBackoff;
        env.Run(1);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    /// <summary>On the newest release, then the old booths put back, and a dance with old wings.</summary>
    private static UpdateEnv WithOldBooths()
    {
        var env = new UpdateEnv();
        env.BuiltIn[Ident] = UpdateEnv.Link;
        env.EditorTextures = Path.Combine(env.Temp, "textures");
        (JsonObject, Dictionary<string, byte[]>) Booth(string release)
        {
            var (m, f) = BoothMod.Release(release);
            AddWings(m, f);
            return (m, f);
        }
        foreach (var r in new[] { "old", "new" })
        {
            var (m, f) = Booth(r);
            env.Publisher.Publish(m, f);
        }
        var (meta, files) = Booth("new");
        AddDance(meta, files, "Mine", File(Mine, W.Old()));
        foreach (var o in Find(meta, "Setup")["Options"]!.AsArray())
        {
            o!["Files"]![BoothFixtures.LaptopAtlas] = "ppe-v6-atlas\\0badf00d_1_laptop.atex";
            o["Files"]![BoothFixtures.ScreenAtlas] = "ppe-v6-atlas\\0badf00d_2_screen.atex";
        }
        files["ppe-v6-atlas/0badf00d_1_laptop.atex"] = B("laptop picture");
        files["ppe-v6-atlas/0badf00d_2_screen.atex"] = B("screen picture");
        env.Install(meta, files);
        env.Run(1);
        Assert.Equal(["Mine"], Offered(env));
        foreach (var b in BoothMod.Booths) env.WriteFile(b, BoothMod.Animated("old", b));
        return env;
    }

    [Fact] // [EDGE-old-dance-wings-21]
    public void BoothRepairFirst_CountsStaySeparate()
    {
        using var env = WithOldBooths();
        Remove(env);
        Assert.Equal((3, 0), (env.Updater.Notice!.Rebased, env.Updater.Notice.OldWings));
        Assert.Equal(W.Old(), env.ReadFile(Mine));
        env.Updater.DismissNotice();
        env.Run(1);
        Assert.Equal((0, 1), (env.Updater.Notice!.Rebased, env.Updater.Notice.OldWings));
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Theory] // [EDGE-old-dance-wings-27]
    [InlineData(true)]
    [InlineData(false)]
    public void BoothProblem_OfferAndRemovalStillWork(bool approved)
    {
        using var env = WithOldBooths();
        env.Source.FailWith = r => r.StartsWith("objects", StringComparison.Ordinal) ? new HttpRequestException("down") : null;
        if (approved) env.Updater.RemoveOldWings(); else env.Updater.CheckNow();
        env.Run(1);
        if (approved) Assert.Equal(W.Clean(), env.ReadFile(Mine));
        else
        {
            Assert.Equal((UpdatePhase.Failed, UpdateProblem.Network), (env.Updater.Status.Phase, env.Updater.Status.Problem));
            Assert.Equal(["Mine"], Offered(env));
        }
        env.Source.FailWith = _ => null;
        env.Now += ModUpdater.FirstBackoff;
        env.Run(2);
        Assert.Equal(BoothMod.Animated("new", BoothMod.Desk), env.ReadFile(BoothMod.Desk));
    }

    [Fact] // [EDGE-old-dance-wings-22]
    public void LogsHoldCountsOnly()
    {
        using var env = Offering((m, f) => AddDance(m, f, "Secretname", File("secretfolder/loop.pap", W.Old())));
        using (Hold(env, "secretfolder/loop.pap")) Remove(env);
        env.Now += ModUpdater.FirstBackoff;
        env.Run(2);
        Assert.Equal(W.Clean(), env.ReadFile("secretfolder/loop.pap"));
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("removed from 1 dance(s)"));
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains("secret", StringComparison.OrdinalIgnoreCase) || l.Text.Contains(".pap"));
        Assert.DoesNotContain(env.Chat, l => l.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [EDGE-old-dance-wings-23]
    public void CouldntLook_KeepsOfferAndApproval()
    {
        using var env = Offering();
        using (Hold(env, Mine, FileShare.None))
        {
            Again(env);
            PhaseIs(UpdatePhase.UpToDate, env);
            Assert.Equal(["Mine"], Offered(env));
            Remove(env, 2);
            Assert.Equal(["Mine"], Offered(env));
            Assert.Single(env.Updater.Status.OldWings!);
            Assert.Equal((UpdatePhase.Failed, UpdateProblem.Locked), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        }
        Assert.Equal(W.Old(), env.ReadFile(Mine));
        env.Now += ModUpdater.FirstBackoff;
        env.Run(1);   // no second click
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
    }

    [Fact] // [EDGE-old-dance-wings-29]
    public void KeptDance_NeverApproved()
    {
        byte[] odd = W.Dance([W.Wing], W.Block[0], W.Block[1]);
        using var env = Offering((m, f) =>
        {
            AddDance(m, f, "Mine", File(Mine, W.Old()));
            AddDance(m, f, "Odd", File("odd/loop.pap", odd));
        });
        Again(env, 3);
        PhaseIs(UpdatePhase.UpToDate, env);
        Assert.Equal(0, env.Penumbra.Reloads);
        Remove(env);
        Assert.Equal(1, env.Updater.Notice!.OldWings);
        Assert.Equal(odd, env.ReadFile("odd/loop.pap"));
        int reloads = env.Penumbra.Reloads;
        Remove(env, 3);
        Assert.Equal(reloads, env.Penumbra.Reloads);
    }

    [Fact] // [EDGE-old-dance-wings-30]
    public void FollowUpChecks_AreLimited()
    {
        using var env = Offering();
        string gone = Path.Combine(env.ModFolder, "venue", "nebula.avfx");
        env.Penumbra.OnReload = () => System.IO.File.Delete(gone);   // as a virus scanner would, after every apply
        System.IO.File.Delete(gone);
        Again(env, 30);
        Assert.Equal(3, env.Penumbra.Reloads);
        Again(env, 30);   // a new request starts over
        Assert.Equal(6, env.Penumbra.Reloads);
        env.Now += ModUpdater.CheckEvery;   // and so does the schedule
        env.Run(30);
        Assert.Equal(9, env.Penumbra.Reloads);
    }

    [Fact] // [EDGE-old-dance-wings-28]
    public void PartlyMade_RestStaysOffered()
    {
        using var env = Offering((m, f) =>
        {
            AddDance(m, f, "Mine", File(Mine, W.Old()));
            AddDance(m, f, "Second", File("second/loop.pap", W.Old("vfx/second.avfx")));
        });
        Block(env, "vfx/second.avfx", "second");
        Remove(env);
        Assert.Equal(W.Clean(), env.ReadFile(Mine));
        Assert.Equal(W.Old("vfx/second.avfx"), env.ReadFile("second/loop.pap"));
        Assert.Equal(["Second"], Offered(env));
        Assert.Equal(1, env.Updater.Notice!.OldWings);
    }

    [Fact] // [EDGE-old-dance-wings-28]
    public void NothingMade_FailsAndWaits()
    {
        using var env = Offering();
        Block(env, "vfx/mine.avfx", "mine");
        Remove(env);
        Assert.Equal((UpdatePhase.Failed, UpdateProblem.Locked), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        Assert.Equal(W.Old(), env.ReadFile(Mine));
        Assert.Equal(["Mine"], Offered(env));
        Assert.Equal(0, env.Penumbra.Reloads);
        env.Source.Requests.Clear();
        env.Run(3);
        Assert.Empty(env.Source.Requests);
    }

    /// <summary>A file where the original's folder would go, so it can't be kept.</summary>
    private static void Block(UpdateEnv env, string effect, string folder)
    {
        string dir = Path.Combine(Originals(env), Sha(W.Old(effect))[..8]);
        Directory.CreateDirectory(dir);
        System.IO.File.WriteAllBytes(Path.Combine(dir, folder), []);
    }
}
