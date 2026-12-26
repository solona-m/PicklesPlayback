using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

public class ModUpdaterTests
{
    private static UpdateEnv Nebula2(Action<UpdateEnv>? customise = null) =>
        ModUpdateEndToEndTests.Setup((_, f) => f["venue/nebula.avfx"] = B("nebula v2"), customise);

    private static string Nebula(UpdateEnv env) => System.Text.Encoding.UTF8.GetString(env.ReadFile("venue/nebula.avfx"));

    [Fact] // [AC-dj-mod-autoupdate-3]
    public void EnrolsFromPointerFile()
    {
        using var env = Nebula2();
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public void EnrolsFromBuiltInChannelWithNoSetup()
    {
        var (m1, f1) = V1();
        using var env = new UpdateEnv().Install(m1, f1, pointer: false);
        env.Publisher.Publish(m1, f1);
        var (m2, f2) = V1();
        f2["venue/nebula.avfx"] = B("nebula v2");
        env.Publisher.Publish(m2, f2, "6.46");
        env.BuiltIn[UpdateFixtures.Ident.ToUpperInvariant()] = UpdateEnv.Link;
        env.Updater.Dispose();
        env.Build();
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));   // matched by Identifier, any letter case
        Assert.All(env.SourceUrls, u => Assert.Equal(UpdateEnv.Link, u));
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public void PointerWinsOverBuiltIn()
    {
        using var env = Nebula2();
        env.BuiltIn[UpdateFixtures.Ident] = "https://elsewhere.example.test/v6/update/channel.json";
        env.Updater.Dispose();
        env.Build();
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
        Assert.All(env.SourceUrls, u => Assert.Equal(UpdateEnv.Link, u));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-17]
    public void BuiltInChannelOfflineIsQuietAndChecksRarely()
    {
        using var env = Nebula2();
        File.Delete(Path.Combine(env.ModFolder, UpdateFormats.PointerFile));
        env.BuiltIn[UpdateFixtures.Ident] = UpdateEnv.Link;
        env.Source.FailWith = _ => new HttpRequestException("no such host");
        env.Updater.Dispose();
        env.Build();
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal(UpdatePhase.NotEnrolled, env.Updater.Status.Phase);
        Assert.Equal(UpdateProblem.None, env.Updater.Status.Problem);
        Assert.Empty(env.Chat);
        int requests = env.Source.Requests.Count;
        env.Now += ModUpdater.FirstBackoff * 4;
        env.Run(10);
        Assert.Equal(requests, env.Source.Requests.Count);   // not the 5-minute failure back-off
        Assert.Equal("nebula", Nebula(env));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-17]
    public void BuiltInChannelNotUploadedYetIsQuiet()
    {
        using var env = Nebula2();
        File.Delete(Path.Combine(env.ModFolder, UpdateFormats.PointerFile));
        env.BuiltIn[UpdateFixtures.Ident] = UpdateEnv.Link;
        env.Source.FailWith = r => r == "channel.json" ? new HttpRequestException("gone", null, System.Net.HttpStatusCode.NotFound) : null;
        env.Updater.Dispose();
        env.Build();
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal(UpdatePhase.NotEnrolled, env.Updater.Status.Phase);
        Assert.Equal(UpdateProblem.None, env.Updater.Status.Problem);
    }

    [Fact] // [AC-dj-mod-autoupdate-10]
    public void BuiltInDownloadFailureAfterChannelIsAFailureWithBackoff()
    {
        using var env = Nebula2();
        File.Delete(Path.Combine(env.ModFolder, UpdateFormats.PointerFile));
        env.BuiltIn[UpdateFixtures.Ident] = UpdateEnv.Link;
        env.Source.FailWith = r => r == "channel.json" ? null : new HttpRequestException("dropped");
        env.Updater.Dispose();
        env.Build();
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal(UpdatePhase.Failed, env.Updater.Status.Phase);
        Assert.Equal(UpdateProblem.Network, env.Updater.Status.Problem);
        env.Source.FailWith = _ => null;
        env.Now += ModUpdater.FirstBackoff;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));   // retried after the short back-off, not 6 h
    }

    [Fact] // [AC-dj-mod-autoupdate-11]
    public void SeveralCopiesFoundByBuiltInAskThenUseChoice()
    {
        using var env = Nebula2();
        File.Delete(Path.Combine(env.ModFolder, UpdateFormats.PointerFile));
        string copy = Path.Combine(env.Root, "DJ Copy");
        foreach (var f in Directory.GetFiles(env.ModFolder, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(env.ModFolder, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        env.Penumbra.Mods["DJ Copy"] = "DJ Test Mod";
        env.BuiltIn[UpdateFixtures.Ident] = UpdateEnv.Link;
        env.Updater.Dispose();
        env.Build();
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal(UpdatePhase.Ambiguous, env.Updater.Status.Phase);
        env.Updater.ChooseCopy(UpdateEnv.Dir);
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
        Assert.Equal("nebula", File.ReadAllText(Path.Combine(copy, "venue", "nebula.avfx")));
    }

    [Fact]
    public void BuiltInChannelIsAPublicChannelUrl()
    {
        Assert.Contains("0ef099cb-c38e-5fca-afa5-7d4e0f584fcf", UpdateFormats.BuiltInChannels.Keys);   // Pickles' V6 mod
        Assert.All(UpdateFormats.BuiltInChannels, kv =>
        {
            Assert.True(Guid.TryParse(kv.Key, out _));
            Assert.True(UpdateFormats.IsChannelUrl(kv.Value));
            Assert.DoesNotContain("/u/", kv.Value);   // never an unlisted (secret-key) path: this repo is public
        });
    }

    [Fact] // [EDGE-dj-mod-autoupdate-21]
    public void ModWithoutPointerNotEnrolledWithoutLink()
    {
        var (m1, f1) = V1();
        using var env = new UpdateEnv().Install(m1, f1, pointer: false);
        env.Publisher.Publish(m1, f1);
        env.Run();
        Assert.Equal(UpdatePhase.NotEnrolled, env.Updater.Status.Phase);
        Assert.Empty(env.Source.Requests);
    }

    [Fact] // [AC-dj-mod-autoupdate-4] [EDGE-dj-mod-autoupdate-12]
    public void WaitsWhileSongActiveThenApplies()
    {
        using var env = Nebula2();
        env.Song = true;
        env.Run();
        Assert.Equal(WaitReason.Song, env.Updater.Status.Wait);
        Assert.Equal("nebula", Nebula(env));
        env.Song = false;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [EDGE-cue-gates-try-effects-67][EDGE-cue-gates-try-effects-30]
    public void TryModNotRemoved_ApplyWaits_ThenApplies()
    {
        using var env = Nebula2();
        env.ClearTry = () => false;
        env.Run();
        Assert.Equal(WaitReason.TryMod, env.Updater.Status.Wait);
        Assert.Equal("nebula", Nebula(env));
        Assert.True(env.ClearTryCalls > 0);
        Assert.Contains("WaitReason.TryMod => t.WaitTryMod,", File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "ModUpdateViewModel.cs")));
        env.ClearTry = null;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [EDGE-cue-gates-try-effects-30]
    public void ApplyGate_EndsTheTryOnlyWhenTheApplyStarts()
    {
        using var env = Nebula2();
        env.Song = true;
        env.Run();
        Assert.Equal(0, env.ClearTryCalls);   // a song blocks first: a try stays (and can't run during a song anyway)
        env.Song = false;
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Penumbra.Temp[c] = new TempHolder(true, false, "Glamourer");
        env.Run();
        Assert.Equal(WaitReason.OtherTemp, env.Updater.Status.Wait);
        Assert.Equal(0, env.ClearTryCalls);   // code review: waiting on another plugin leaves the try playing
        env.Penumbra.Temp.Remove(c);
        env.Run();
        Assert.True(env.ClearTryCalls > 0);
        Assert.Equal("nebula v2", Nebula(env));
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "ModUpdate", "ModUpdater.cs"));
        int gate = Needle.At(src, "private WaitReason Gate(");
        int loop = Needle.At(src, "if (own != null) before[c] = own;", gate);
        Assert.True(Needle.At(src, "if (!host.ClearEffectTry()) return WaitReason.TryMod;", gate) > loop);
    }

    [Fact] // [AC-dj-mod-autoupdate-4] [EDGE-dj-mod-autoupdate-23]
    public void WaitsWhileEditorRunning()
    {
        using var env = Nebula2();
        env.Editor.IsRunning = true;
        env.Run();
        Assert.Equal(WaitReason.Editor, env.Updater.Status.Wait);
        Assert.Equal("nebula", Nebula(env));
        env.Editor.IsRunning = false;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-4] [EDGE-dj-mod-autoupdate-70]
    public void GateRecheckedBeforeSwapAborts()
    {
        using var env = Nebula2();
        int calls = 0;
        bool armed = false;
        env.Editor.RunningProbe = () => armed && ++calls >= 2;   // the editor starts during revalidation
        env.Song = true;
        env.Run(2);
        env.Song = false;
        armed = true;
        env.Updater.Tick();
        Assert.Equal("nebula", Nebula(env));
        Assert.True(File.Exists(Path.Combine(env.ModFolder, "venue", "nebula.avfx.cu-new")));
        armed = false;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-24]
    public void PenumbraUnavailableStagesButDoesNotSwap()
    {
        using var env = Nebula2();
        env.Updater.CheckAsync(env.Root, env.Penumbra.Mods, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(UpdatePhase.Ready, env.Updater.Status.Phase);
        env.Penumbra.Status = PenumbraStatus.Missing;
        env.Run();
        Assert.Equal("nebula", Nebula(env));
        env.Penumbra.Status = PenumbraStatus.Available;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-11] [EDGE-dj-mod-autoupdate-36]
    public void AutoOffStagesButWaitsForUpdateNow()
    {
        using var env = Nebula2();
        env.Config.ModUpdateAuto = false;
        env.Run();
        Assert.Equal(UpdatePhase.Ready, env.Updater.Status.Phase);
        Assert.Equal("nebula", Nebula(env));
        env.Updater.UpdateNow();
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-11] [EDGE-dj-mod-autoupdate-20]
    public void SeveralCopiesAskThenUseChoice()
    {
        using var env = Nebula2();
        // a second installed copy of the same mod, with its own pointer file
        string copy = Path.Combine(env.Root, "DJ Copy");
        foreach (var f in Directory.GetFiles(env.ModFolder, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(env.ModFolder, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        env.Penumbra.Mods["DJ Copy"] = "DJ Test Mod";
        env.Run();
        Assert.Equal(UpdatePhase.Ambiguous, env.Updater.Status.Phase);
        Assert.Equal(["DJ Copy", UpdateEnv.Dir], env.Updater.Status.Copies!.Order().ToList());
        Assert.Equal("nebula", Nebula(env));
        env.Updater.ChooseCopy(UpdateEnv.Dir);
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
        Assert.Equal("nebula", File.ReadAllText(Path.Combine(copy, "venue", "nebula.avfx")));
    }

    [Fact] // [AC-dj-mod-autoupdate-6] [EDGE-dj-mod-autoupdate-52]
    public void HealsAtSameSeq()
    {
        using var env = Nebula2();
        env.Run();
        env.WriteFile("lights/spots.avfx", B("spots"));   // still published content, nothing to do
        File.Delete(Path.Combine(env.ModFolder, "lights", "lasers.avfx"));
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal("lasers", System.Text.Encoding.UTF8.GetString(env.ReadFile("lights/lasers.avfx")));
        Assert.Equal(1, env.Updater.Notice!.Repaired);
    }

    [Fact] // [AC-dj-mod-autoupdate-9] [EDGE-dj-mod-autoupdate-27]
    public void NoMatchShowsReinstallMessage()
    {
        var (m1, f1) = V1();
        var other = f1.ToDictionary(f => f.Key, f => B("old " + f.Key));
        using var env = new UpdateEnv().Install(m1, other);
        env.Publisher.Publish(m1, f1);
        env.Run();
        Assert.Equal(UpdatePhase.NoMatch, env.Updater.Status.Phase);
        Assert.Equal("old venue/nebula.avfx", Nebula(env));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-22]
    public void V3LayoutOrBadMetaUnsupported()
    {
        using var env = Nebula2();
        var meta = env.Meta();
        meta["FileVersion"] = 3;
        env.WriteMeta(meta);
        env.Run();
        Assert.Equal(UpdatePhase.Unsupported, env.Updater.Status.Phase);
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-17]
    public void NetworkFailureBacksOff()
    {
        using var env = Nebula2();
        env.Source.FailWith = _ => new HttpRequestException("no route");
        env.Run(1);
        Assert.Equal(UpdateProblem.Network, env.Updater.Status.Problem);
        int requests = env.Source.Requests.Count;
        env.Run(10);   // one minute: inside the first back-off
        Assert.Equal(requests, env.Source.Requests.Count);
        env.Source.FailWith = _ => null;
        env.Now += ModUpdater.FirstBackoff;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-26] [EDGE-dj-mod-autoupdate-44]
    public void InsufficientSpaceNotStarted()
    {
        using var env = Nebula2();
        env.Free["mod"] = 1024;
        env.Run();
        Assert.Equal(UpdateProblem.DiskFull, env.Updater.Status.Problem);
        Assert.DoesNotContain(env.Source.Requests, r => r == UpdateFormats.ObjectRef(Sha(B("nebula v2"))));
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-43]
    public void DisposeWaitsForAnApplyInProgress()
    {
        using var env = Nebula2();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool block = true;
        env.Penumbra.OnReload = () => { if (!block) return; block = false; entered.Set(); release.Wait(); };
        var apply = Task.Run(() => env.Run());
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        var dispose = Task.Run(() => env.Updater.Dispose());
        Assert.False(dispose.Wait(300));   // waits while the swap is in progress
        release.Set();
        Assert.True(dispose.Wait(TimeSpan.FromSeconds(10)));
        apply.Wait(TimeSpan.FromSeconds(10));
        Assert.Equal("nebula v2", Nebula(env));
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-42]
    public void StagedFilesCleanedAtRestartBeforeFirstInstall()
    {
        using var env = Nebula2();
        env.Song = true;
        env.Run(2);   // the first update is staged, never applied, and the game closes
        Assert.NotEmpty(Directory.GetFiles(env.ModFolder, "*.cu-new", SearchOption.AllDirectories));
        env.Updater.Dispose();
        env.Build();
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [AC-dj-mod-autoupdate-10]
    public void BackupMoveFailureStillCompletesTheUpdate()
    {
        using var env = Nebula2(e => { Directory.CreateDirectory(e.State); File.WriteAllText(Path.Combine(e.State, "backup"), "in the way"); });
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Penumbra.Choose(c, "Venue", "Nebula");
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.NotNull(env.Updater.Notice);
        Assert.Equal("nebula v2", Nebula(env));
        File.Delete(Path.Combine(env.State, "backup"));
        env.Updater.Dispose();
        env.Build();   // next start finishes moving the old copies
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(env.State, "journal.json")));
    }

    [Fact] // [AC-dj-mod-autoupdate-10]
    public void NextReleaseAppliesAfterABackupMoveFailure()
    {
        using var env = Nebula2(e => { Directory.CreateDirectory(e.State); File.WriteAllText(Path.Combine(e.State, "backup"), "in the way"); });
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
        File.Delete(Path.Combine(env.State, "backup"));   // the folder is free again, same session
        var (m3, f3) = V1();
        f3["venue/nebula.avfx"] = B("nebula v3");
        env.Publisher.Publish(m3, f3, "6.47");
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.Equal("nebula v3", Nebula(env));
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-70]
    public void SongStartingDuringTheFinalCheckWaits()
    {
        int checks;
        using (var dry = Nebula2())
        {
            dry.Run();
            Assert.Equal("nebula v2", Nebula(dry));
            checks = dry.SongChecks;   // the last song check is the one just before the swap
        }
        using var env = Nebula2();
        string before = Nebula(env);
        env.SongProbe = n => n >= checks;   // a song starts while the planned files are re-checked
        env.Run();
        Assert.Equal(UpdatePhase.Waiting, env.Updater.Status.Phase);
        Assert.Equal(before, Nebula(env));
        Assert.Contains(env.Suppressions, s => s.On);   // got past the first gate into the final check
        Assert.DoesNotContain(env.Penumbra.Calls, x => x.StartsWith("remove-own-temp"));
    }

    [Fact] // [AC-dj-mod-autoupdate-9]
    public void BrokenLatestReleaseFailsAndLeavesModAlone()
    {
        using var env = Nebula2();
        string before = Nebula(env);
        env.Source.Tamper = (rel, b) => rel == "releases/2.json" ? B("{\"broken\":true}") : b;
        env.Run();
        Assert.Equal(UpdatePhase.Failed, env.Updater.Status.Phase);
        Assert.Equal(UpdateProblem.BadManifest, env.Updater.Status.Problem);
        Assert.Equal(before, Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-10]
    public void TickAfterDisposeDoesNothing()
    {
        using var env = Nebula2();
        string before = Nebula(env);
        env.Updater.Dispose();
        env.Run();
        Assert.Equal(before, Nebula(env));
        Assert.Empty(env.Source.Requests);
        Assert.Equal(UpdatePhase.Idle, env.Updater.Status.Phase);   // no check was even started
    }

    [Fact] // [AC-dj-mod-autoupdate-9] [EDGE-dj-mod-autoupdate-18]
    public void UnreadableOlderReleaseIsSkipped()
    {
        var (m1, f1) = V1();
        using var env = new UpdateEnv().Install(m1, f1);
        env.Publisher.Publish(m1, f1);
        var (m2, f2) = V1();
        f2["venue/nebula.avfx"] = B("nebula 2");
        env.Publisher.Publish(m2, f2, "6.46");
        var (m3, f3) = V1();
        f3["venue/nebula.avfx"] = B("nebula 3");
        env.Publisher.Publish(m3, f3, "6.47");
        env.Source.Tamper = (rel, b) => rel == "releases/2.json" ? B("{\"broken\":true}") : b;
        env.Run();
        Assert.Equal("nebula 3", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-43]
    public void DisposeWhileWaitingLeavesModUnchanged()
    {
        using var env = Nebula2();
        env.Song = true;
        env.Run(2);              // staged, waiting
        env.Updater.Dispose();   // the plugin unloads
        env.Build();             // and starts again
        Assert.Equal("nebula", Nebula(env));
        Assert.Empty(Directory.GetFiles(env.ModFolder, "*.cu-old", SearchOption.AllDirectories));
        env.Song = false;
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-25]
    public void MetaOverwrittenByPenumbraRewritesOnceThenRollsBack()
    {
        using var env = Nebula2();
        int rewrites = 0;
        env.Penumbra.RewriteOnReload = b => rewrites++ == 0 ? B("{\"FileVersion\":4,\"Groups\":[]}") : null;
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.Equal("6.46", env.Meta()["Version"]!.GetValue<string>());
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-66]
    public void MetaVerifyFailureRollsBackWithBackupsIntact()
    {
        using var env = Nebula2();
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        int reloads = 0;
        env.Penumbra.RewriteOnReload = b => ++reloads <= 2 ? B("{\"rewritten\":true}") : null;   // both checks fail
        env.Run(1);
        env.Penumbra.RewriteOnReload = _ => null;
        Assert.True(env.Updater.Status.Problem == UpdateProblem.MetaRewritten, env.Updater.Status + " | " + string.Join(" / ", env.Log.Lines.Select(l => l.Text)));
        Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(env.ModFolder));
        Assert.False(Directory.Exists(Path.Combine(env.State, "backup")));
        Assert.True(env.Penumbra.Reloads >= 3);
    }

    [Fact] // #69
    public void FileCheckBeforeTheSwapRunsInTheBackground()
    {
        using var env = Nebula2();
        env.Check().GetAwaiter().GetResult();
        var queued = new List<Func<Task>>();
        var done = new TaskCompletionSource();
        env.BackgroundHook = w => { queued.Add(w); return done.Task; };
        env.Run();
        Assert.Single(queued);   // started once, not again while it runs
        Assert.NotEqual(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.NotEqual("nebula v2", Nebula(env));
        queued[0]().GetAwaiter().GetResult();
        done.SetResult();
        env.BackgroundHook = null;
        env.Run(1);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // #69
    public void FileChangedDuringTheBackgroundCheckPlansAgain()
    {
        using var env = Nebula2();
        env.Check().GetAwaiter().GetResult();
        Func<Task>? held = null;
        var done = new TaskCompletionSource();
        env.BackgroundHook = w => { held = w; return done.Task; };
        env.Run(1);
        env.WriteFile("venue/nebula.avfx", B("edited meanwhile"));
        held!().GetAwaiter().GetResult();
        done.SetResult();
        env.BackgroundHook = null;
        env.Run(1);
        Assert.Equal("edited meanwhile", Nebula(env));
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("planning again"));
    }

    [Fact] // #70
    public void ModDroppedByPenumbraOnReloadRollsBack()
    {
        using var env = Nebula2();
        var before = ModUpdateEndToEndTests.Snapshot(env.ModFolder);
        var (dir, name) = env.Penumbra.Mods.Single();
        int reloads = 0;
        env.Penumbra.OnReload = () => { if (++reloads == 1) env.Penumbra.Mods.Remove(dir); };   // the new meta.json fails to load
        env.Run(1);
        Assert.True(env.Updater.Status.Problem == UpdateProblem.NotLoaded, env.Updater.Status + " | " + string.Join(" / ", env.Log.Lines.Select(l => l.Text)));
        Assert.Equal(before, ModUpdateEndToEndTests.Snapshot(env.ModFolder));
        Assert.False(Directory.Exists(Path.Combine(env.State, "backup")));
        env.Penumbra.Mods[dir] = name;
    }

    [Fact] // [EDGE-dj-mod-autoupdate-28]
    public void MovedFolderFollowsIdentifier()
    {
        using var env = Nebula2();
        env.Run();
        string moved = Path.Combine(env.Root, "Renamed DJ");
        Directory.Move(env.ModFolder, moved);
        env.Penumbra.Mods.Clear();
        env.Penumbra.Mods["Renamed DJ"] = "DJ Test Mod";
        var (m3, f3) = V1();
        f3["venue/nebula.avfx"] = B("nebula v3");
        env.Publisher.Publish(m3, f3, "6.47");
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal("nebula v3", File.ReadAllText(Path.Combine(moved, "venue", "nebula.avfx")));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-53]
    public void OwnTempSettingRemovedBeforeReload()
    {
        using var env = Nebula2();
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Penumbra.Temp[c] = new TempHolder(true, true, "Pickles Playback");
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
        Assert.True(env.Penumbra.Calls.IndexOf("remove-own-temp") < env.Penumbra.Calls.IndexOf("reload"));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-53] [EDGE-dj-mod-autoupdate-68]
    public void OtherSourceTempSettingWaitsAndReports()
    {
        using var env = Nebula2();
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Penumbra.Temp[c] = new TempHolder(true, false, "Glamourer");
        env.Run();
        Assert.Equal(WaitReason.OtherTemp, env.Updater.Status.Wait);
        Assert.Equal("nebula", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-11] [EDGE-dj-mod-autoupdate-68]
    public void OtherTempSettingWaitNamesSource()
    {
        using var env = Nebula2();
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Penumbra.Temp[c] = new TempHolder(true, false, "Glamourer");
        env.Run();
        Assert.Equal("Glamourer", env.Updater.Status.WaitSource);
        Assert.False(env.Updater.Status.OverrideAvailable);
    }

    [Fact] // [AC-dj-mod-autoupdate-11] [EDGE-dj-mod-autoupdate-68]
    public void OtherTempSettingBoundOffersUpdateNow()
    {
        using var env = Nebula2();
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Penumbra.Temp[c] = new TempHolder(true, false, "Glamourer");
        env.Run();
        env.Now += ModUpdater.OverrideAfter;
        env.Run();
        Assert.True(env.Updater.Status.OverrideAvailable);
        env.Updater.UpdateNow();
        env.Run();
        Assert.Equal("nebula v2", Nebula(env));
    }

    [Fact] // [AC-dj-mod-autoupdate-11] [EDGE-dj-mod-autoupdate-68]
    public void NeverProceedsWithoutClick()
    {
        using var env = Nebula2();
        var c = Guid.NewGuid();
        env.Penumbra.Own[c] = null;
        env.Penumbra.Temp[c] = new TempHolder(true, false, "Glamourer");
        env.Run();
        env.Now += TimeSpan.FromDays(3);
        env.Run(20);
        Assert.Equal("nebula", Nebula(env));
        Assert.True(env.Penumbra.Temp.ContainsKey(c));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-54]
    public void OneRescanAfterApply()
    {
        using var env = Nebula2();
        env.Run();
        Assert.Equal(1, env.Rescans);
        Assert.Equal([(env.ModFolder, true), (env.ModFolder, false)], env.Suppressions);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-71]
    public void SettingsCarrySpreadOverTicks()
    {
        var collections = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToList();
        using var env = ModUpdateEndToEndTests.Setup(
            (m, _) => Find(m, "Venue")["Options"]!.AsArray().Insert(0, Option("Comet")),
            e => { foreach (var c in collections) { e.Penumbra.Own[c] = null; e.Penumbra.Choose(c, "Venue", "Nebula"); } });
        env.Run(1);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        var counts = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            int before = env.Penumbra.SaveCalls;
            env.Updater.Tick();
            counts.Add(env.Penumbra.SaveCalls - before);
        }
        Assert.Equal([8, 8, 4, 0], counts);
        foreach (var c in collections) Assert.Equal(["Nebula"], env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!["Venue"]);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-63]
    public void CachedManifestReusedWhenShaMatches()
    {
        using var env = Nebula2();
        env.Run();
        env.Source.Requests.Clear();
        env.Updater.CheckNow();
        env.Run();
        Assert.DoesNotContain(env.Source.Requests, r => r.StartsWith("releases/", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-63]
    public void CachedManifestRefetchedOnMismatch()
    {
        using var env = Nebula2();
        env.Run();
        var store = new UpdateStateStore(env.State);
        Assert.NotNull(store.CachedManifest(Ident, 2, Sha(env.Publisher.Files["releases/2.json"])));
        Assert.Null(store.CachedManifest(Ident, 2, new string('0', 64)));   // a changed channel sha drops the cached copy
        env.Source.Requests.Clear();
        env.Updater.CheckNow();
        env.Run();
        Assert.Contains("releases/2.json", env.Source.Requests);
    }

    [Fact] // [AC-dj-mod-autoupdate-12] [EDGE-dj-mod-autoupdate-40]
    public void LogLinesNeverContainPath()
    {
        using var env = Nebula2();
        env.Source.FailWith = r => new HttpRequestException("GET https://dl.example.test/u/secretkey123/" + r + " failed");
        env.Run();
        env.Source.FailWith = _ => null;
        env.Now += TimeSpan.FromHours(1);
        env.Run();
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains("secretkey123", StringComparison.Ordinal) || l.Text.Contains("/u/", StringComparison.Ordinal));
    }

    // ---- downloads in parallel ----

    /// <summary>An update that adds 40 files, and the object paths of those files.</summary>
    private static UpdateEnv Wings(out HashSet<string> refs)
    {
        var added = Enumerable.Range(0, 40).ToDictionary(i => $"wings/{i:00}.avfx", i => B("wing " + i));
        refs = added.Values.Select(d => UpdateFormats.ObjectRef(Sha(d))).ToHashSet(StringComparer.Ordinal);
        return ModUpdateEndToEndTests.Setup((_, f) => { foreach (var (k, v) in added) f[k] = v; });
    }

    private static ObjectStore Objects(UpdateEnv env) =>
        (ObjectStore)typeof(ModUpdater).GetField("objects", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(env.Updater)!;

    private static HttpRequestException Busy(string message = "busy") => new(message, null, System.Net.HttpStatusCode.TooManyRequests);

    private static void AssertNoParts(UpdateEnv env) => Assert.Empty(Directory.GetFiles(Objects(env).Directory, "*.part"));

    [Theory] // [AC-update-parallel-download-3] [EDGE-update-parallel-download-4] [EDGE-update-parallel-download-5]
    [InlineData("dropped", UpdateProblem.Network)]
    [InlineData("missing", UpdateProblem.NotFound)]
    [InlineData("timeout", UpdateProblem.Timeout)]
    [InlineData("damaged", UpdateProblem.ShaMismatch)]
    public async Task ParallelDownloadFailure_ShowsTheRealProblem(string failure, UpdateProblem expected)
    {
        using var env = Wings(out var refs);
        string bad = "";
        var gate = new DownloadGate(env.Source, refs.Contains);
        gate.Body = async (n, relative, _, ct) =>
        {
            if (n != 1) await DownloadGate.Forever(ct);
            bad = relative;
            await gate.Full.Task;
            if (failure == "dropped") throw new HttpRequestException("dropped");
            if (failure == "missing") throw new HttpRequestException("gone", null, System.Net.HttpStatusCode.NotFound);
            if (failure == "timeout") throw new TaskCanceledException("HttpClient.Timeout");
        };
        env.Source.Tamper = (r, b) => r == bad ? b.Reverse().ToArray() : b;
        await env.Check().WaitAsync(DownloadGate.Guard);
        Assert.Equal((UpdatePhase.Failed, expected), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        Assert.False(File.Exists(Objects(env).PathOf(bad[(bad.LastIndexOf('/') + 1)..])));
        Assert.Equal(0, gate.InFlight);
        AssertNoParts(env);
    }

    [Fact] // [AC-update-parallel-download-6]
    public async Task SiteBusyOnce_UpdateStillGetsReady()
    {
        using var env = Wings(out var refs);
        Objects(env).BusyWait = (_, _) => Task.CompletedTask;
        var refused = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        env.Source.FailWith = r => refs.Contains(r) && refused.TryAdd(r, true) ? Busy() : null;
        await env.Check().WaitAsync(DownloadGate.Guard);
        Assert.Equal(UpdatePhase.Ready, env.Updater.Status.Phase);
        Assert.All(refs, r => Assert.Equal(2, env.Source.Requests.Count(q => q == r)));
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains("check failed", StringComparison.Ordinal));
    }

    [Fact] // [AC-update-parallel-download-7] [AC-update-parallel-download-8]
    public async Task SiteStaysBusy_ShowsNetworkProblem()
    {
        using var env = Wings(out var refs);
        Objects(env).BusyWait = (_, _) => Task.CompletedTask;
        env.Source.FailWith = r => refs.Contains(r) ? Busy("GET https://dl.example.test/u/secretkey123/ failed") : null;
        await env.Check().WaitAsync(DownloadGate.Guard);
        Assert.Equal((UpdatePhase.Failed, UpdateProblem.Network), (env.Updater.Status.Phase, env.Updater.Status.Problem));
        var line = Assert.Single(env.Log.Lines, l => l.Text.Contains("check failed", StringComparison.Ordinal)).Text;
        Assert.Contains("Network (HTTP 429)", line);
        Assert.DoesNotContain("secretkey123", line);
        Assert.DoesNotContain("GET", line);
    }

    [Fact] // [AC-update-parallel-download-8]
    public void BuiltInChannelRefused_LogsTheStatus()
    {
        using var env = Nebula2();
        File.Delete(Path.Combine(env.ModFolder, UpdateFormats.PointerFile));
        env.BuiltIn[UpdateFixtures.Ident] = UpdateEnv.Link;
        env.Source.FailWith = _ => Busy();
        env.Updater.Dispose();
        env.Build();
        env.Updater.CheckNow();
        env.Run(1);
        Assert.Equal(UpdatePhase.NotEnrolled, env.Updater.Status.Phase);
        Assert.Contains(env.Log.Lines, l => l.Text.Contains("aren't online yet (Network, HTTP 429)", StringComparison.Ordinal));
    }

    [Fact] // [AC-update-parallel-download-4]
    public async Task InterruptedDownload_ReusesWhatItHas()
    {
        using var env = Wings(out var refs);
        var gate = new DownloadGate(env.Source, refs.Contains);
        gate.Body = async (n, _, _, _) =>
        {
            if (n != 1) return;
            await DownloadGate.Until(() => gate.Entered == 40);
            throw new HttpRequestException("dropped");
        };
        await env.Check().WaitAsync(DownloadGate.Guard);
        Assert.Equal(UpdatePhase.Failed, env.Updater.Status.Phase);
        var stored = refs.Where(r => File.Exists(Objects(env).PathOf(r[(r.LastIndexOf('/') + 1)..]))).ToHashSet();
        Assert.InRange(stored.Count, 24, 39);

        env.Source.BeforeDownload = (_, _, _) => Task.CompletedTask;
        env.Source.Requests.Clear();
        await env.Check().WaitAsync(DownloadGate.Guard);
        Assert.Equal(UpdatePhase.Ready, env.Updater.Status.Phase);
        Assert.Equal(refs.Except(stored).Order(), env.Source.Requests.Where(refs.Contains).Order());
    }

    [Theory] // [AC-update-parallel-download-5] [EDGE-update-parallel-download-9]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledDownload_StopsQuietly(bool whileBusy)
    {
        using var env = Wings(out var refs);
        using var cts = new CancellationTokenSource();
        var parked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int waiting = 0;
        if (whileBusy)
        {
            env.Source.FailWith = r => refs.Contains(r) ? Busy() : null;
            Objects(env).BusyWait = (_, ct) =>
            {
                if (Interlocked.Increment(ref waiting) == ObjectStore.ParallelFetches) parked.SetResult();
                return DownloadGate.Forever(ct);
            };
        }
        else parked = new DownloadGate(env.Source, refs.Contains).Full;
        var check = env.Updater.CheckAsync(env.Root, env.Penumbra.Mods, cts.Token);
        await parked.Task.WaitAsync(DownloadGate.Guard);
        cts.Cancel();
        await check.WaitAsync(DownloadGate.Guard);
        Assert.NotEqual(UpdatePhase.Failed, env.Updater.Status.Phase);
        AssertNoParts(env);
    }

    [Fact] // [AC-update-parallel-download-5]
    public async Task Unload_StopsParallelDownloads()
    {
        using var env = Wings(out var refs);
        env.BackgroundHook = w => Task.Run(w);
        CancellationToken seen = default;
        var gate = new DownloadGate(env.Source, refs.Contains);
        gate.Body = (n, _, _, ct) =>
        {
            if (n == 1) seen = ct;
            return DownloadGate.Forever(ct);
        };
        env.Run(1);
        await gate.Full.Task.WaitAsync(DownloadGate.Guard);
        env.Updater.Dispose();
        Assert.True(seen.IsCancellationRequested);
        Assert.Equal(0, gate.InFlight);
        AssertNoParts(env);
        Assert.NotEqual(UpdatePhase.Failed, env.Updater.Status.Phase);
    }

    [Fact] // [EDGE-update-parallel-download-2]
    public async Task StoreLockHeldUntilEveryDownloadStopped()
    {
        using var env = Wings(out var refs);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new DownloadGate(env.Source, refs.Contains);
        gate.Body = async (n, _, _, ct) =>
        {
            if (n == 1)
            {
                await gate.Full.Task;
                throw new HttpRequestException("dropped");
            }
            try { await DownloadGate.Forever(ct); }
            finally { if (n == 2) await release.Task; }
        };
        var check = env.Check();
        await gate.Full.Task.WaitAsync(DownloadGate.Guard);
        var next = Objects(env).Lock(CancellationToken.None);
        await DownloadGate.Until(() => gate.InFlight == 1);
        await Task.Delay(50);
        Assert.False(next.IsCompleted);
        release.SetResult();
        using (await next.WaitAsync(DownloadGate.Guard)) Assert.Equal(0, gate.InFlight);
        await check.WaitAsync(DownloadGate.Guard);
    }
}
