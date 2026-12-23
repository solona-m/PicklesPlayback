using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Booth;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.BoothMod;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Booth;

/// <summary>Whole updates of a copy with the Playlist Editor's booth pictures in it.</summary>
public class BoothUpdateTests
{
    private static string Why(UpdateEnv env) => env.Updater.Status + " | " + string.Join(" / ", env.Log.Lines.Select(l => l.Text));

    private static void Applied(UpdateEnv env, int rebased)
    {
        Assert.True(env.Updater.Status.Phase == UpdatePhase.Applied, Why(env));
        Assert.Equal(rebased, env.Updater.Notice!.Rebased);
    }

    private static void BoothsAre(UpdateEnv env, string release) =>
        Assert.All(Booths, b => Assert.True(Animated(release, b).AsSpan().SequenceEqual(env.ReadFile(b)), b + " | " + Why(env)));

    private static string GearNow(UpdateEnv env) => System.Text.Encoding.UTF8.GetString(env.ReadFile(Gear));

    private static void Again(UpdateEnv env, int ticks = 1)
    {
        env.Updater.CheckNow();
        env.Source.Requests.Clear();
        env.Run(ticks);
    }

    private static string Object(byte[] b) => UpdateFormats.ObjectRef(Sha(b));

    private static void RecordsAre(UpdateEnv env, string release, string prior) => Assert.All(Booths, b =>
    {
        var row = Row(File.ReadAllBytes(State(env)), b);
        Assert.Equal((Sha(Stock(release, b)).ToUpperInvariant(), Sha(Animated(release, b)).ToUpperInvariant(), Sha(Animated(prior, b)).ToUpperInvariant()),
                     ((string)row["OriginalSha"]!, (string)row["AppliedSha"]!, (string)row["PriorSha"]!));
        Assert.Equal(Stock(release, b), File.ReadAllBytes(Copy(env, Stock(release, b))));
    });

    /// <summary>On the newest release and recorded as such, then the old booths put back: how the fault left people's copies.</summary>
    private static UpdateEnv UpToDateWithOldBooths(bool records = true)
    {
        var env = Install("new", records);
        foreach (var b in Booths) env.WriteFile(b, Stock("new", b));
        env.Run(1);
        Assert.True(env.Updater.Status.Phase == UpdatePhase.UpToDate, Why(env));
        foreach (var b in Booths) env.WriteFile(b, Animated("old", b));
        env.Updater.CheckNow();
        env.Source.Requests.Clear();
        return env;
    }

    [Fact] // [AC-booth-realign-1] [AC-booth-realign-6]
    public void UpdateMovesAnimationAndKeepsPictureAndChoices()
    {
        using var env = Install();
        var player = Guid.NewGuid();
        env.Penumbra.Own[player] = null;
        env.Penumbra.Choose(player, "Setup", "Street");
        env.Run();
        Applied(env, 3);
        BoothsAre(env, "new");
        Assert.Equal("gear new", GearNow(env));
        RecordsAre(env, "new", "old");
        Assert.Equal("screen picture", System.Text.Encoding.UTF8.GetString(env.ReadFile("ppe-v6-atlas/0badf00d_2_screen.atex")));
        Assert.Equal("ppe-v6-atlas\\0badf00d_2_screen.atex", (string)FindOption(env.Meta(), "Setup", "Stage")["Files"]![BoothFixtures.ScreenAtlas]!);
        Assert.Equal(["Street"], env.Penumbra.OwnSettings(player, UpdateEnv.Dir, "DJ Test Mod", out _)!["Setup"]);
        Assert.Empty(env.Updater.Notice!.Kept);
        Assert.Equal(0, env.Updater.Status.Review);
    }

    [Theory] // [AC-booth-realign-2]
    [InlineData(true)]
    [InlineData(false)]
    public void UpToDateCopyIsRepaired(bool records)
    {
        using var env = UpToDateWithOldBooths(records);
        env.Run(1);
        Applied(env, 3);
        BoothsAre(env, "new");
        Assert.True(env.Updater.Notice!.SameVersion);
        if (records) RecordsAre(env, "new", "old");
    }

    [Fact] // [AC-booth-realign-3]
    public void CheckAfterRepairIsANoOp()
    {
        using var env = Install();
        env.Run(1);
        Applied(env, 3);
        byte[] state = File.ReadAllBytes(State(env));
        Again(env);
        Assert.Equal(UpdatePhase.UpToDate, env.Updater.Status.Phase);
        Assert.DoesNotContain(env.Source.Requests, r => Booths.Any(b => r == Object(Stock("old", b)) || r == Object(Stock("new", b))));
        BoothsAre(env, "new");
        Assert.Equal(state, File.ReadAllBytes(State(env)));
        Assert.Single(env.Chat);
    }

    [Fact] // [AC-booth-realign-4]
    public void UnknownEditStaysByteForByteAndIsReported()
    {
        using var env = Install();
        byte[] mine = BoothFixtures.Mutate(Animated("old", Desk), r => r.SetInt("Ver", 5));
        env.WriteFile(Desk, mine);
        env.Run(1);
        Applied(env, 2);
        Assert.Equal(mine, env.ReadFile(Desk));
        Assert.Equal(1, env.Updater.Status.Review);
        Assert.Contains(Desk, env.Updater.Notice!.Kept);
        Assert.Equal(JsonNode.Parse(BoothFixtures.File("animated-state.json"))!["Files"]![2]!.ToJsonString(), Row(File.ReadAllBytes(State(env)), Desk).ToJsonString());
    }

    [Fact] // [AC-booth-realign-4]
    public void ReviewCountSurvivesReadyWaitingAndApplied()
    {
        using var env = Install();
        env.WriteFile(Desk, BoothFixtures.Mutate(Animated("old", Desk), r => r.SetInt("Ver", 5)));
        env.Config.ModUpdateAuto = false;
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal((UpdatePhase.Ready, 1), (env.Updater.Status.Phase, env.Updater.Status.Review));
        env.Song = true;
        env.Updater.UpdateNow();
        env.Run(1);
        Assert.Equal((UpdatePhase.Waiting, 1), (env.Updater.Status.Phase, env.Updater.Status.Review));
        env.Song = false;
        env.Run(1);
        Assert.Equal((UpdatePhase.Applied, 1), (env.Updater.Status.Phase, env.Updater.Status.Review));
        env.WriteFile(Desk, Stock("new", Desk));
        Again(env);
        Assert.Equal((UpdatePhase.UpToDate, 0), (env.Updater.Status.Phase, env.Updater.Status.Review));
    }

    [Fact] // [AC-booth-realign-5]
    public void ReplacedFilesAreBackedUp()
    {
        using var env = Install();
        env.Run(1);
        Applied(env, 3);
        Assert.All(Booths, b => Assert.Equal(Animated("old", b), File.ReadAllBytes(
            Assert.Single(Directory.GetFiles(env.Temp, Path.GetFileName(b), SearchOption.AllDirectories).Where(f => f.Contains("backup"))))));
        Assert.Empty(Directory.GetFiles(env.Temp, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [AC-booth-realign-7]
    public void ThirdReleaseMovesItAgain()
    {
        using var env = Install();
        env.Run(1);
        Applied(env, 3);
        Publish(env, "third");
        Again(env);
        Applied(env, 3);
        BoothsAre(env, "third");
        RecordsAre(env, "third", "new");
        Again(env);
        Assert.Equal(UpdatePhase.UpToDate, env.Updater.Status.Phase);
        // the clean copies nobody names any more are gone; the ones in use stay
        Assert.Equal(Booths.Select(b => Path.GetFileName(Copy(env, Stock("third", b)))).Order(), Directory.GetFiles(Path.Combine(Folder(env), "pristine")).Select(Path.GetFileName).Order());
    }

    [Theory] // [EDGE-booth-realign-10]
    [InlineData(true)]
    [InlineData(false)]
    public void NoEditorFolderRepairsAndConverges(bool hostKnowsTheFolder)
    {
        using var env = Install(records: false);
        if (!hostKnowsTheFolder)
        {
            env.EditorTextures = null;
            env.Updater.Dispose();
            env.Build();
        }
        env.Run(1);
        Applied(env, 3);
        BoothsAre(env, "new");
        Again(env);
        Assert.Equal(UpdatePhase.UpToDate, env.Updater.Status.Phase);
        Assert.DoesNotContain(env.Source.Requests, r => Booths.Any(b => r == Object(Stock("old", b)) || r == Object(Stock("new", b))));
        Assert.False(Directory.Exists(Path.Combine(env.Temp, "textures")));
    }

    [Fact] // [EDGE-booth-realign-11]
    public void UnfamiliarRecordsLeaveTheReleaseUnaffected()
    {
        using var env = Install();
        File.WriteAllText(State(env), "{\"Files\":{\"newer\":\"shape\"}}");
        env.Run(1);
        Applied(env, 0);
        Assert.Equal("gear new", GearNow(env));
        BoothsAre(env, "old");
        Assert.Equal("{\"Files\":{\"newer\":\"shape\"}}", File.ReadAllText(State(env)));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(Folder(env), "pristine")).Length);
    }

    [Fact] // [EDGE-booth-realign-16]
    public void NetworkDropStillInstallsTheRelease()
    {
        using var env = Install();
        env.Source.FailWith = r => r == Object(Stock("new", Both)) ? new HttpRequestException("dropped") : null;
        env.Run(1);
        Applied(env, 0);
        Assert.Equal("gear new", GearNow(env));
        BoothsAre(env, "old");
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("moving them stopped (Network)"));
        Assert.Equal(BoothFixtures.File("animated-state.json"), File.ReadAllBytes(State(env)));
        env.Source.FailWith = _ => null;
        Again(env);
        Applied(env, 3);
        BoothsAre(env, "new");
    }

    [Fact] // [EDGE-booth-realign-16]
    public void RepairOnlyDropResumes()
    {
        using var env = UpToDateWithOldBooths();
        env.Source.FailWith = r => r == Object(Stock("new", Both)) ? new HttpRequestException("dropped") : null;
        env.Run(1);
        Assert.Equal((UpdatePhase.Failed, UpdateProblem.Network), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        env.Source.FailWith = _ => null;
        env.Source.Requests.Clear();
        env.Now += ModUpdater.FirstBackoff;
        env.Run(1);
        Applied(env, 3);
        BoothsAre(env, "new");
        Assert.DoesNotContain(Object(Stock("new", Desk)), env.Source.Requests);   // fetched the first time
    }

    private const long Spare = 64L << 20;

    [Theory] // [EDGE-booth-realign-17]
    [InlineData("state", Spare + 1000)]
    [InlineData("editor", 100)]
    [InlineData("mod", Spare + (1 << 20) + 1000)]
    public void LowSpaceStillInstallsTheRelease(string volume, long free)
    {
        using var env = Install();
        env.Free[volume] = free;
        env.Run(1);
        Applied(env, 0);
        Assert.Equal("gear new", GearNow(env));
        BoothsAre(env, "old");
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("not enough disk space to move 3 file(s)"));
        Assert.All(Booths, b => Assert.False(File.Exists(Copy(env, Stock("new", b)))));
        env.Free.Clear();
        Again(env);
        Applied(env, 3);
    }

    [Fact] // [EDGE-booth-realign-17]
    public void RepairsThatDontFitLeaveRightBoothsUnlisted()
    {
        using var env = Install();
        env.WriteFile(Desk, Animated("new", Desk));   // right already
        EditRow(env, Desk, r => { r["OriginalSha"] = Sha(Stock("new", Desk)).ToUpperInvariant(); r["AppliedSha"] = Sha(Animated("new", Desk)).ToUpperInvariant(); });
        // room for the targets, but not for the slightly larger files made of them
        env.Free["mod"] = Spare + (1 << 20) + B("gear new").Length + Stock("new", Display).Length + Stock("new", Both).Length + 10;
        env.Run(1);
        Applied(env, 0);
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("not enough disk space to move them with this update"));
        Assert.Equal("gear new", GearNow(env));
        Assert.Equal([Display, Both], env.Updater.Notice!.Kept.Order());
        BoothIs(env, Desk, "new");
        BoothIs(env, Both, "old");
    }

    [Fact] // [AC-booth-realign-3]
    public void UpToDateCheckDoesNotWaitForTheObjectStore()
    {
        using var env = Install();
        env.Run(1);
        Applied(env, 3);
        var objects = (ObjectStore)typeof(ModUpdater).GetField("objects", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(env.Updater)!;
        using (objects.Lock(CancellationToken.None).GetAwaiter().GetResult())   // an effect being tried downloads
            Assert.True(env.Check().Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(UpdatePhase.UpToDate, env.Updater.Status.Phase);
    }

    [Theory] // [EDGE-booth-realign-17]
    [InlineData("state")]
    [InlineData("editor")]
    [InlineData("mod")]
    public void RepairOnlyDiskFull(string volume)
    {
        using var env = UpToDateWithOldBooths();
        env.Free[volume] = 1000;
        env.Run(1);
        Assert.Equal((UpdatePhase.Failed, UpdateProblem.DiskFull), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        Assert.True(env.Updater.Status.NeedBytes > Spare);
        Assert.All(Booths, b => Assert.False(File.Exists(Copy(env, Stock("new", b)))));
        BoothsAre(env, "old");
    }

    [Theory] // [EDGE-booth-realign-19]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangeAfterPlanningIsKept(bool file)
    {
        using var env = Install();
        env.Song = true;
        env.Run(1);
        Assert.Equal(UpdatePhase.Waiting, env.Updater.Status.Phase);
        byte[] mine = B("changed while it waited");
        if (file) env.WriteFile(Desk, mine);
        else File.WriteAllText(State(env), File.ReadAllText(State(env)).Replace(Sha(Animated("old", Desk)).ToUpperInvariant(), new string('9', 64)));   // the editor ran
        byte[] state = File.ReadAllBytes(State(env));
        env.Song = false;
        env.Run(1);
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("planning again"));
        Assert.Equal(state, File.ReadAllBytes(State(env)));
        BoothIs(env, Both, "old");
        env.Run(3);
        Applied(env, file ? 2 : 3);
        if (file) Assert.Equal(mine, env.ReadFile(Desk));
        Assert.Equal(Row(state, Desk).ToJsonString(), Row(File.ReadAllBytes(State(env)), Desk).ToJsonString());   // no longer the file's record
    }

    [Fact] // [EDGE-booth-realign-21]
    public void SkippedRepairsStillKnowTheRightBooths()
    {
        using var env = Install();
        env.WriteFile(Desk, Animated("new", Desk));
        EditRow(env, Desk, r => { r["OriginalSha"] = Sha(Stock("new", Desk)).ToUpperInvariant(); r["AppliedSha"] = Sha(Animated("new", Desk)).ToUpperInvariant(); });
        using (new FileStream(Path.Combine(env.ModFolder, Both.Replace('/', '\\')), FileMode.Open, FileAccess.Read, FileShare.Read)) env.Run(1);
        Again(env);
        Applied(env, 0);
        Assert.Equal([Display, Both], env.Updater.Notice!.Kept.Order());
    }

    [Fact] // [EDGE-booth-realign-16]
    public void UnexpectedFailureIsLoggedByItsKind()
    {
        using var env = Install();
        env.Source.FailWith = r => r == Object(Stock("new", Both)) ? new NotSupportedException("secret detail") : null;
        env.Run(1);
        Applied(env, 0);
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("moving them stopped (Failed, NotSupportedException)"));
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains("secret detail"));
    }

    [Fact] // [EDGE-booth-realign-19]
    public void CleanCopyGoneWhileWaitingIsMadeAgain()
    {
        using var env = Install();
        env.Song = true;
        env.Run(1);
        File.Delete(Copy(env, Stock("new", Desk)));
        env.Song = false;
        env.Run(1);
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("planning again"));
        env.Run(3);
        Applied(env, 3);
        RecordsAre(env, "new", "old");
    }

    private static void BoothIs(UpdateEnv env, string booth, string release) => Assert.Equal(Animated(release, booth), env.ReadFile(booth));

    [Fact] // [EDGE-booth-realign-20]
    public void WaitsForEditorAndSong()
    {
        using var env = UpToDateWithOldBooths();
        byte[] state = File.ReadAllBytes(State(env));
        env.Editor.IsRunning = true;
        env.Run(3);
        Assert.Equal(WaitReason.Editor, env.Updater.Status.Wait);
        env.Song = true;
        env.Run(3);
        Assert.Equal(WaitReason.Song, env.Updater.Status.Wait);
        Assert.Equal(state, File.ReadAllBytes(State(env)));
        BoothsAre(env, "old");
        env.Song = env.Editor.IsRunning = false;
        env.Run(1);
        Applied(env, 3);
    }

    [Theory] // [EDGE-booth-realign-21]
    [InlineData("swap")]
    [InlineData("reload")]
    [InlineData("state.json")]
    public void FailedApplyRestoresStateThenSkipsRepairsOnce(string what)
    {
        using var env = Install();
        byte[] state = File.ReadAllBytes(State(env));
        byte[] meta = File.ReadAllBytes(Path.Combine(env.ModFolder, "meta.json"));
        FileStream? hold = what switch
        {
            "swap" => new FileStream(Path.Combine(env.ModFolder, Both.Replace('/', '\\')), FileMode.Open, FileAccess.Read, FileShare.Read),
            "state.json" => new FileStream(State(env), FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
            _ => null,
        };
        if (what == "reload") env.Penumbra.RewriteOnReload = _ => meta;   // Penumbra keeps writing its own
        env.Run(1);
        hold?.Dispose();
        env.Penumbra.RewriteOnReload = _ => null;
        BoothsAre(env, "old");
        Assert.Equal("gear old", GearNow(env));
        Assert.Equal(state, File.ReadAllBytes(State(env)));
        Assert.Equal(meta, File.ReadAllBytes(Path.Combine(env.ModFolder, "meta.json")));
        Assert.False(File.Exists(State(env) + ".cu-old"));

        Again(env);
        Applied(env, 0);
        Assert.Equal("gear new", GearNow(env));
        BoothsAre(env, "old");
        Again(env);
        Applied(env, 3);
        BoothsAre(env, "new");
    }

    /// <summary>The game stops in the middle of the swap: every file is swapped, nothing committed. The next start is up to the test.</summary>
    private static UpdateEnv Crashed()
    {
        var env = Install();
        string snap = Path.Combine(env.Temp + "-snap");
        env.Penumbra.OnReload = () => { if (!Directory.Exists(snap)) CopyAll(env.Temp, snap); };
        env.Run(1);
        env.Updater.Dispose();
        Directory.Delete(env.Temp, true);
        Directory.Move(snap, env.Temp);
        env.Penumbra.OnReload = () => { };
        string journal = Assert.Single(Directory.GetFiles(env.State, "*journal*", SearchOption.AllDirectories));
        var j = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(journal))!;
        Assert.NotNull(j.Editor);
        File.WriteAllBytes(journal, JsonSerializer.SerializeToUtf8Bytes(j with { Committed = false }));
        return env;

        static void CopyAll(string from, string to)
        {
            foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string t = Path.Combine(to, Path.GetRelativePath(from, f));
                Directory.CreateDirectory(Path.GetDirectoryName(t)!);
                File.Copy(f, t);
            }
        }
    }

    private static void Restart(UpdateEnv env)
    {
        env.Build();
        env.Updater.CheckNow();
        env.Run(3);
    }

    private static void EditRow(UpdateEnv env, string booth, Action<JsonObject> change)
    {
        var state = JsonNode.Parse(File.ReadAllBytes(State(env)))!;
        change(state["Files"]!.AsArray().OfType<JsonObject>().Single(r => ModPaths.Norm((string)r["Relative"]!) == booth));
        File.WriteAllText(State(env), state.ToJsonString());
    }

    [Fact] // [EDGE-booth-realign-23]
    public void EditorRanAfterACrash_ReappliedBeforeTheDeskWasSwapped()
    {
        using var env = Crashed();
        // the desk's own swap hadn't begun, and the player puts another picture on it: built on the new clean copy
        string desk = Path.Combine(env.ModFolder, Desk.Replace('/', '\\'));
        File.Move(desk, desk + ".cu-new");
        File.Delete(desk + ".cu-old");
        var edit = BoothEdits.Read(Stock("old", Desk), Animated("old", Desk))!;
        byte[] mine = BoothEdits.Apply(Stock("new", Desk), edit with { Screen = edit.Screen! with { AtlasPath = "vfx/ppe_v6_atlas/0badf00d_3_screen.atex", Generation = 3 } })!;
        File.WriteAllBytes(desk, mine);
        EditRow(env, Desk, r => { r["AppliedSha"] = Sha(mine).ToUpperInvariant(); r["PriorSha"] = null; r["ScreenGen"] = 3; });
        string row = Row(File.ReadAllBytes(State(env)), Desk).ToJsonString();
        Restart(env);
        Assert.True(env.Updater.Status.Phase == UpdatePhase.Applied, Why(env));
        Assert.Equal(mine, env.ReadFile(Desk));
        Assert.Equal(row, Row(File.ReadAllBytes(State(env)), Desk).ToJsonString());
        BoothIs(env, Both, "new");
        BoothIs(env, Display, "new");
        Assert.Equal("gear new", GearNow(env));
        Assert.DoesNotContain(Desk, env.Updater.Notice!.Kept);
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [EDGE-booth-realign-23]
    public void EditorRanAfterACrash_DeskWasMissing()
    {
        using var env = Crashed();
        string desk = Path.Combine(env.ModFolder, Desk.Replace('/', '\\'));
        File.Move(desk, desk + ".cu-new");
        var state = JsonNode.Parse(File.ReadAllBytes(State(env)))!;   // the editor sees no desk and drops its row
        var rows = state["Files"]!.AsArray();
        rows.Remove(rows.Single(r => ModPaths.Norm((string)r!["Relative"]!) == Desk));
        File.WriteAllText(State(env), state.ToJsonString());
        Restart(env);
        Applied(env, 3);
        BoothsAre(env, "new");
        Assert.Equal(2, JsonNode.Parse(File.ReadAllBytes(State(env)))!["Files"]!.AsArray().Count);
    }

    [Fact] // [EDGE-booth-realign-23]
    public void EditorRanAfterACrash_OnlyTheLaptopChanged()
    {
        using var env = Crashed();
        EditRow(env, Desk, r => r["PriorSha"] = null);   // the editor's next run settles the rows it didn't change
        Restart(env);
        Applied(env, 3);
        BoothsAre(env, "new");   // the same bytes again, so the row fits the file again
        Assert.Equal(Sha(env.ReadFile(Desk)).ToUpperInvariant(), (string)Row(File.ReadAllBytes(State(env)), Desk)["AppliedSha"]!);
    }

    [Fact] // [EDGE-booth-realign-22]
    public void CrashThenRestartInstallsEverything()
    {
        using var env = Crashed();
        env.Build();
        Assert.Equal(BoothFixtures.File("animated-state.json"), File.ReadAllBytes(State(env)));
        BoothsAre(env, "old");
        env.Updater.CheckNow();
        env.Run(2);
        Applied(env, 3);
        BoothsAre(env, "new");
    }

    [Theory] // [EDGE-booth-realign-24]
    [InlineData(true)]
    [InlineData(false)]
    public void LostCacheConverges(bool records)
    {
        using var env = Install(records: records);
        env.Run(1);
        Applied(env, 3);
        Assert.Single(Directory.GetFiles(env.State, "booth.json", SearchOption.AllDirectories).Select(f => { File.Delete(f); return f; }));
        Again(env);
        Assert.Equal((UpdatePhase.UpToDate, 0), (env.Updater.Status.Phase, env.Updater.Status.Review));
        BoothsAre(env, "new");
        Again(env);
        Assert.DoesNotContain(env.Source.Requests, r => Booths.Any(b => r == Object(Stock("old", b)) || r == Object(Stock("new", b))));
        Assert.Single(env.Chat);
    }

    [Fact] // [EDGE-booth-realign-25]
    public void AutoOffWaitsForUpdateNow()
    {
        using var env = UpToDateWithOldBooths();
        env.Config.ModUpdateAuto = false;
        env.Run(3);
        Assert.Equal(UpdatePhase.Ready, env.Updater.Status.Phase);
        BoothsAre(env, "old");
        env.Updater.UpdateNow();
        env.Run(1);
        Applied(env, 3);
    }

    [Fact] // [EDGE-booth-realign-26]
    public void RollbackMovesToOlderBooth()
    {
        using var env = Install();
        env.Run(1);
        Applied(env, 3);
        env.Publisher.WriteChannel(1);
        Again(env);
        Applied(env, 3);
        BoothsAre(env, "old");
        RecordsAre(env, "old", "new");
    }

    [Fact] // [EDGE-booth-realign-33]
    public void ReleaseIsSavedBeforeRepairs()
    {
        using var env = Install("new");   // never matched before
        env.Song = true;
        env.Run(1);
        Assert.Equal(UpdatePhase.Waiting, env.Updater.Status.Phase);
        Assert.Equal(2, new UpdateStateStore(env.State).Installed(Ident)!.Seq);   // what adding an effect asks for
        BoothsAre(env, "old");
    }
}
