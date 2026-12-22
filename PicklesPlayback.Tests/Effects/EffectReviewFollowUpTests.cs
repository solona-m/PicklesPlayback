using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Effects;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.EffectWorld;

namespace PicklesPlayback.Tests.Effects;

internal static class FollowUp
{
    /// <summary>A game effect with one real file (its bytes are <see cref="UpdateFixtures.B"/> of the path) and no helpers.</summary>
    public static EffectManifest Game(EffectEnv e, string name, string path)
    {
        var m = e.World.Added(name, file: path);
        var bytes = UpdateFixtures.B(path);
        List<PackageFile> files = [new(path, UpdateFixtures.Sha(bytes), bytes.Length)];
        ManifestHelper[] none = [];
        return m with { Helpers = none, Files = files, ContentHash = EffectManifestFormat.ContentHash(m.Option, none, [], files) };
    }

    public static string Text(EffectEnv e, string rel) => Encoding.UTF8.GetString(e.Env.ReadFile(rel));

    public static Dictionary<string, List<string>> Own(EffectEnv e, Guid c) => e.Env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!;

    /// <summary>Holds every background task (an update check) until <paramref name="gate"/> is released.</summary>
    public static List<Func<Task>> HoldBackground(EffectEnv e, TaskCompletionSource gate)
    {
        var held = new List<Func<Task>>();
        e.Env.BackgroundHook = work => { held.Add(work); return gate.Task; };
        return held;
    }

    public static void Settle(EffectEnv e, Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) { Thread.Sleep(10); e.Env.Run(1); }
    }
}

public class EffectFilePlannerTests
{
    [Fact] // [EDGE-effect-browser-17]
    public void Install_SameSkipped_KnownReplacedUnrecorded_UnknownKept()
    {
        PackageFile F(string p, string sha) => new(p, sha, 3);
        var files = new[] { F("a/missing.avfx", "1".PadLeft(64, '1')), F("a/same.avfx", "2".PadLeft(64, '2')),
                            F("a/known.avfx", "3".PadLeft(64, '3')), F("a/mine.avfx", "4".PadLeft(64, '4')) };
        var disk = new Dictionary<string, string?>
        {
            ["a/missing.avfx"] = null, ["a/same.avfx"] = "2".PadLeft(64, '2'), ["a/known.avfx"] = "k".PadLeft(64, 'a'), ["a/mine.avfx"] = "m".PadLeft(64, 'b'),
        };
        var (plan, recorded) = EffectFilePlanner.Install(files, p => disk[p], (key, sha) => sha == "k".PadLeft(64, 'a'));
        Assert.Equal(["a/missing.avfx", "a/known.avfx"], plan.Writes.Select(w => w.Path));
        Assert.Null(plan.Writes[0].DiskSha);
        Assert.Equal("k".PadLeft(64, 'a'), plan.Writes[1].DiskSha);
        Assert.Equal(["a/mine.avfx"], plan.Kept.Select(k => k.Path));   // the player's content: kept and listed
        Assert.Equal(["a/missing.avfx"], recorded.Keys);                 // only what was written into an empty spot
    }
}

public class EffectPackagesTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "cu-pkg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact] // [EDGE-effect-browser-6]
    public void SiblingContentHashMismatch_BadManifest_NoZipFetched()
    {
        using var e = new EffectEnv();
        var path = $"packages/6.586/{Aurora}.json";
        var node = JsonNode.Parse(e.Env.Publisher.Files[path])!;
        node["option"]!["value"]!["Name"] = "Aurora (changed)";   // contentHash no longer the catalogue's
        e.Env.Publisher.Files[path] = Encoding.UTF8.GetBytes(node.ToJsonString());
        e.Env.Source.Requests.Clear();
        e.Add(Aurora);
        var s = e.Run();
        Assert.Equal((EffectPhase.Failed, UpdateProblem.BadManifest), (s.Phase, s.Problem));
        Assert.DoesNotContain(e.Env.Source.Requests, r => r.EndsWith(".zip", StringComparison.Ordinal));
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, data) in entries)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }
        return ms.ToArray();
    }

    [Fact] // [EDGE-effect-browser-7]
    public void ZipSlipExtraMissingOversizeEntries()
    {
        var m0 = new EffectWorld().Manifest(Nebula);
        (string, byte[])[] Right(EffectEnv e) => m0.Files.Select(f => (f.Path, e.ReleaseFileBytes[f.Key])).ToArray();

        // an unsafe and an extra entry: never read, nothing written outside the mod
        using (var e = new EffectEnv())
        {
            e.Publish(m0, zipOverride: Zip([.. Right(e), ("../../evil.txt", UpdateFixtures.B("x")), ("extra/unlisted.avfx", UpdateFixtures.B("y"))]));
            e.Add(Nebula);
            Assert.Equal(EffectPhase.Applied, e.Run().Phase);
            Assert.False(File.Exists(Path.Combine(e.Env.Root, "..", "evil.txt")));
            Assert.False(File.Exists(Path.Combine(e.Env.Temp, "evil.txt")));
            Assert.False(e.Env.Exists("extra/unlisted.avfx"));
        }
        // a listed file missing, or bigger than listed: refused, nothing staged
        foreach (var bad in new Func<EffectEnv, byte[]>[]
                 {
                     e => Zip(Right(e).Take(1).ToArray()),
                     e => Zip(Right(e).Select((x, i) => i == 0 ? (x.Item1, x.Item2.Concat(new byte[10]).ToArray()) : x).ToArray()),
                 })
        {
            using var e = new EffectEnv();
            e.Publish(m0, zipOverride: bad(e));
            e.Add(Nebula);
            var s = e.Run();
            Assert.Equal(EffectPhase.Failed, s.Phase);
            Assert.True(s.Problem is UpdateProblem.BadManifest or UpdateProblem.ShaMismatch, s.Problem.ToString());
            Assert.False(e.Env.Exists("meta.json.cu-new"));
        }
    }

    [Fact] // [EDGE-effect-browser-34]
    public async Task Cancelled_RemovesPart()
    {
        using var e = new EffectEnv();
        var objects = new ObjectStore(Path.Combine(dir, "objects"));
        var m = e.World.Manifest(Aurora);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EffectPackages.Fetch(e.Env.Source, e.Catalogue.Find(Aurora)!, m, m.Files, objects, cts.Token));
        Assert.Empty(Directory.Exists(objects.Directory) ? Directory.GetFiles(objects.Directory, "*.part", SearchOption.AllDirectories) : []);
    }
}

public class SettingsCarryUnselectTests
{
    private static JsonObject Venue(params string[] options) =>
        UpdateFixtures.Group("Venue", "Single", 0, options.Select(o => UpdateFixtures.Option(o)).ToArray());

    [Fact] // [AC-effect-browser-13]
    public void UnselectInserted_OnlyPreexistingGroups_RestoresBeforeOrDefault()
    {
        var oldMeta = UpdateFixtures.Meta("6.586", Venue("Off", "Nebula"));
        var phase = UpdateFixtures.Group("Phase", "Single", 1, UpdateFixtures.Option("A"), UpdateFixtures.Option("B"));
        var newMeta = UpdateFixtures.Meta("6.586", Venue("Off", "Aurora", "Nebula"), phase);
        var inserted = new HashSet<string> { UpdateFixtures.Id("opt:Aurora") };
        var c = Guid.NewGuid();
        // shifted onto the inserted option: back to the choice from before
        var writes = SettingsCarry.UnselectInserted(c, new Dictionary<string, List<string>> { ["Venue"] = ["Nebula"] },
            new Dictionary<string, List<string>> { ["Venue"] = ["Aurora"], ["Phase"] = ["B"] }, oldMeta, newMeta, inserted);
        var w = Assert.Single(writes);
        Assert.Equal(("Venue", "Nebula"), (w.Group, w.Options.Single()));
        // no choice from before: the group's default; the new Phase group is never touched
        writes = SettingsCarry.UnselectInserted(c, new Dictionary<string, List<string>>(),
            new Dictionary<string, List<string>> { ["Venue"] = ["Aurora"], ["Phase"] = ["A"] }, oldMeta, newMeta, inserted);
        Assert.Equal(["Off"], Assert.Single(writes).Options);
        // nothing selects it: no write
        Assert.Empty(SettingsCarry.UnselectInserted(c, new Dictionary<string, List<string>>(),
            new Dictionary<string, List<string>> { ["Venue"] = ["Nebula"] }, oldMeta, newMeta, inserted));
    }
}

public class EffectChangeFollowUpTests
{
    [Fact] // [EDGE-effect-browser-8]
    public void WrongIdentifier_WrongMod()
    {
        using var e = new EffectEnv();
        e.Publish(e.World.Manifest(Aurora) with { SourceIdentifier = Guid.NewGuid().ToString() });
        e.Add(Aurora);
        var s = e.Run();
        Assert.Equal((EffectPhase.Failed, UpdateProblem.WrongMod), (s.Phase, s.Problem));
    }

    [Fact] // [EDGE-effect-browser-19] [AC-effect-browser-5]
    public void QueuedWhileCheckRunning_ThenApplies_CancelQueuedNoWait()
    {
        using var e = new EffectEnv();
        var gate = new TaskCompletionSource();
        var held = FollowUp.HoldBackground(e, gate);
        e.Updater.CheckNow();
        e.Env.Run(1);
        Assert.NotEmpty(held);   // a check is running
        e.Env.BackgroundHook = null;
        e.Add(Aurora);
        e.Env.Run(3);
        Assert.Equal(EffectPhase.Queued, e.Updater.Effect.Phase);
        // the previous change's tidy may hold the apply lock: cancelling a queued change never waits for it
        var applying = typeof(ModUpdater).GetField("applying", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(e.Updater)!;
        using var held2 = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var holder = new Thread(() => { lock (applying) { held2.Set(); done.Wait(TimeSpan.FromSeconds(10)); } });
        holder.Start();
        held2.Wait();
        var cancel = Task.Run(e.Updater.CancelEffect);
        bool prompt = cancel.Wait(TimeSpan.FromSeconds(2));
        done.Set();
        holder.Join();
        Assert.True(prompt);
        Assert.Equal(EffectPhase.Cancelled, e.Updater.Effect.Phase);
        e.Updater.DismissEffect();
        e.Add(Aurora);
        foreach (var w in held) w().GetAwaiter().GetResult();
        gate.SetResult();
        FollowUp.Settle(e, () => e.Updater.Effect.Phase != EffectPhase.Queued);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
    }

    [Fact] // [EDGE-effect-browser-21]
    public void AutoOff_StillApplies_ChatLine()
    {
        using var e = new EffectEnv();
        e.Env.Config.ModUpdateAuto = false;
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.Contains(string.Format(Strings.Effects.AddedFmt, "Aurora"), e.Env.Chat);
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.Contains(string.Format(Strings.Effects.RemovedFmt, Aurora), e.Env.Chat);
    }

    [Fact] // [EDGE-effect-browser-22]
    public void DiskFull_CountsReplacedBackupAndUninstallBytes()
    {
        const long margin = 64 << 20;
        using var e = new EffectEnv();
        // a second game effect at a leftover file's path: it replaces the known copy, which is backed up
        var first = FollowUp.Game(e, "Glow", "game/shared.avfx");
        e.Publish(first, section: EffectSection.Untested);
        e.Add(first.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Updater.DismissEffect();
        // the player deletes Glow's option in Penumbra: its file stays on disk, and Cue-cumber still knows its content
        var meta = e.Meta();
        var opts = (JsonArray)MetaIndexView.Group(meta, Venue)!["Options"]!;
        opts.Remove(opts.First(o => (string?)o!["Id"] == first.OptionId));
        e.Env.WriteFile("meta.json", Encoding.UTF8.GetBytes(meta.ToJsonString()));
        var glow = UpdateFixtures.B("a different glow, longer than the first one's bytes");
        var m = e.World.Added("Glow 2", file: "game/shared.avfx");
        List<PackageFile> files = [new("game/shared.avfx", UpdateFixtures.Sha(glow), glow.Length)];
        ManifestHelper[] none = [];
        m = m with { Helpers = none, Files = files, ContentHash = EffectManifestFormat.ContentHash(m.Option, none, [], files) };
        e.Publish(m, section: EffectSection.Untested, files: new Dictionary<string, byte[]> { ["game/shared.avfx"] = glow });
        long replaced = new FileInfo(Path.Combine(e.Env.ModFolder, "game", "shared.avfx")).Length;
        Assert.True(replaced > 0);
        long withoutBackup = glow.Length + e.Catalogue.Find(m.OptionId)!.PackageSize + margin;
        e.Env.Free["state"] = withoutBackup + replaced / 2;   // enough without the backup, not with it
        e.Add(m.OptionId);
        var s = e.Run();
        Assert.True((s.Phase, s.Problem) == (EffectPhase.Failed, UpdateProblem.DiskFull), $"{s.Phase} {s.Problem} {s.Refusal} need={s.NeedBytes}");
        Assert.Equal(withoutBackup + replaced, s.NeedBytes);
        Assert.False(e.Env.Exists("meta.json.cu-new"));

        // uninstall: the removed files' bytes, on the state volume
        e.Env.Free.Remove("state");
        e.Updater.DismissEffect();
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        long deleted = e.Records[Aurora].Files.Keys.Sum(k => new FileInfo(Path.Combine(e.Env.ModFolder, k)).Length);
        Assert.True(deleted > 0);
        e.Env.Free["state"] = 1;
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        s = e.Run();
        Assert.Equal((UpdateProblem.DiskFull, deleted + margin), (s.Problem, s.NeedBytes));
        Assert.True(e.Env.Exists("venue/aurora.avfx"));
        // the mod volume: the bytes written
        e.Env.Free["state"] = null;
        e.Env.Free["mod"] = 1;
        e.Updater.DismissEffect();
        e.Add(Nebula);
        Assert.Equal(UpdateProblem.DiskFull, e.Run().Problem);
    }

    [Fact] // [EDGE-effect-browser-28] [AC-effect-browser-8]
    public void RecordedShaNotInRelease_TreatedAsKnown_GameEffectSurvivesUpdate()
    {
        using var e = new EffectEnv();
        var game = FollowUp.Game(e, "Glow", "game/glow.avfx");
        e.Publish(game, section: EffectSection.Untested);
        e.Add(game.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        // the next release ships that path with new content
        var v2 = (JsonObject)e.World.Release.DeepClone();
        v2["Version"] = "6.587";
        var files = e.ReleaseFileBytes.ToDictionary(kv => kv.Key, kv => kv.Value);
        files["game/glow.avfx"] = UpdateFixtures.B("glow v2");
        e.Env.Publisher.Publish(v2, files);
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(4);
        Assert.Equal(UpdatePhase.Applied, e.Updater.Status.Phase);
        Assert.True(MetaIndexView.HasOption(e.Meta(), game.OptionId));   // the game effect stays
        Assert.Equal("glow v2", FollowUp.Text(e, "game/glow.avfx"));   // the recorded content counted as known: replaced
        Assert.DoesNotContain("game/glow.avfx", e.Updater.Notice!.Kept);
    }

    [Fact] // [AC-effect-browser-10]
    public void NotMatched_CatalogueVersion_NoMod_SeveralCopies_Refused()
    {
        using (var e = new EffectEnv())
        {
            var other = e.Catalogue with { Version = "6.587" };
            e.Updater.RequestEffect(new EffectRequest(EffectAction.Add, Aurora, "Aurora", other.Find(Aurora), other));
            Assert.Equal(EffectRefusal.VersionMismatch, e.Run().Refusal);
        }
        using (var e = new EffectEnv())
        {
            Directory.Delete(Path.Combine(e.Env.State, UpdateFixtures.Ident.ToLowerInvariant()), true);   // never matched to a release
            e.Env.Build();
            e.Add(Aurora);
            Assert.Equal(EffectRefusal.NotMatched, e.Run().Refusal);
        }
        using (var e = new EffectEnv())
        {
            e.Env.Penumbra.Mods.Clear();
            e.Add(Aurora);
            Assert.Equal(EffectRefusal.NoMod, e.Run().Refusal);
        }
        using (var e = new EffectEnv())
        {
            var copy = Path.Combine(e.Env.Root, "DJ Copy");
            Directory.CreateDirectory(copy);
            File.Copy(Path.Combine(e.Env.ModFolder, "meta.json"), Path.Combine(copy, "meta.json"));
            File.Copy(Path.Combine(e.Env.ModFolder, UpdateFormats.PointerFile), Path.Combine(copy, UpdateFormats.PointerFile));
            e.Env.Penumbra.Mods["DJ Copy"] = "DJ Copy";
            e.Add(Aurora);
            Assert.Equal(EffectRefusal.SeveralCopies, e.Run().Refusal);
        }
    }

    [Fact] // [EDGE-effect-browser-62] [EDGE-effect-browser-34]
    public void DisposeDuringLongFinishCommit_FinishedAtNextStart()
    {
        using var e = new EffectEnv();
        var journal = Path.Combine(e.Env.State, "journal.json");
        var seen = new List<string>();
        e.Env.BackgroundHook = work =>
        {
            seen.Add(File.Exists(journal) + ":" + e.Updater.Effect.Phase);
            if (File.Exists(journal)) e.Updater.Dispose();   // the tidy after the swap: the plugin unloads as it starts
            var task = work();
            task.GetAwaiter().GetResult();   // as the test host runs background work: to the end
            return task;
        };
        e.Add(Aurora);
        e.Env.Run(4);
        Assert.True(File.Exists(journal), string.Join(",", seen) + " " + e.Updater.Effect.Phase + " " + e.Updater.Effect.Problem);   // stopped before moving anything
        Assert.True(MetaIndexView.HasOption(e.Meta(), Aurora));
        e.Env.BackgroundHook = null;
        e.Env.Build();   // next start: the journal finishes the move
        Assert.False(File.Exists(journal));
        Assert.False(e.Env.Exists("meta.json" + ModPaths.OldSuffix));
        Assert.Equal(EffectRecord.Done, e.Records[Aurora].State);
    }

    [Fact] // [AC-effect-browser-6]
    public void ConfirmWriteFails_ChangeStillIn_SettledAtStart()
    {
        using var e = new EffectEnv();
        var records = Path.Combine(e.Env.State, UpdateFixtures.Ident.ToLowerInvariant(), "effects.json");
        FileStream? hold = null;
        e.Env.Penumbra.OnReload = () => hold ??= new FileStream(records, FileMode.Open, FileAccess.Read, FileShare.None);
        e.Add(Aurora);
        var s = e.Run();
        hold?.Dispose();
        Assert.Equal(EffectPhase.Applied, s.Phase);
        Assert.True(MetaIndexView.HasOption(e.Meta(), Aurora));
        Assert.Equal(EffectRecord.Pending, e.Records[Aurora].State);
        e.Env.Penumbra.OnReload = () => { };
        e.Env.Build();
        Assert.Equal(EffectRecord.Done, e.Records[Aurora].State);
    }

    [Fact] // [AC-effect-browser-5]
    public void PenumbraDown_StagedChangeSaysSo()
    {
        using var e = new EffectEnv();
        e.Env.Song = true;
        e.Add(Aurora);
        e.Env.Run(2);
        Assert.Equal(WaitReason.Song, e.Updater.Effect.Wait);
        e.Env.Penumbra.Status = PenumbraStatus.Missing;
        e.Env.Run(1);
        Assert.Equal((EffectPhase.Waiting, WaitReason.Penumbra), (e.Updater.Effect.Phase, e.Updater.Effect.Wait));
        e.Env.Penumbra.Status = PenumbraStatus.Available;
        e.Env.Song = false;
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
    }

    [Fact] // [EDGE-effect-browser-63]
    public void GateOverride_UpdateAcceptedDoesNotLetEffectThrough()
    {
        using var e = new EffectEnv();
        var c = Guid.NewGuid();
        e.Env.Penumbra.Own[c] = null;
        e.Env.Penumbra.Temp[c] = new TempHolder(true, false, "Other Plugin");
        var v2 = (JsonObject)e.World.Release.DeepClone();
        v2["Version"] = "6.587";
        var files = e.ReleaseFileBytes.ToDictionary(kv => kv.Key, kv => kv.Value);
        files["venue/off.avfx"] = UpdateFixtures.B("off v2");
        e.Env.Publisher.Publish(v2, files);
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(2);
        for (int i = 0; i < ModUpdater.OverrideAfterChecks; i++) { e.Updater.CheckNow(); e.Env.Run(1); }
        Assert.True(e.Updater.Status.OverrideAvailable);
        e.Updater.UpdateNow();
        e.Env.Run(3);
        Assert.Equal("off v2", FollowUp.Text(e, "venue/off.avfx"));   // the update went in on its own Apply anyway
        // the update's acceptance isn't the effect's: it waits for its own
        e.Env.Penumbra.Temp[c] = new TempHolder(true, false, "Other Plugin");
        var cat = e.Catalogue with { Version = "6.587" };   // the catalogue for the release now installed
        e.Updater.RequestEffect(new EffectRequest(EffectAction.Add, Aurora, "Aurora", cat.Find(Aurora), cat));
        e.Env.Run(3);
        Assert.Equal((EffectPhase.Waiting, WaitReason.OtherTemp), (e.Updater.Effect.Phase, e.Updater.Effect.Wait));
        Assert.False(e.Updater.Effect.OverrideAvailable);
    }

    [Fact] // [AC-effect-browser-13] [EDGE-effect-browser-60]
    public void InsertedBeforeAChoice_OtherCollectionsKeepTheirs_SaveFailsRetryThenWarning()
    {
        using var e = new EffectEnv();
        var c1 = Guid.NewGuid();
        var c2 = Guid.NewGuid();
        e.Add(Nebula);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(2);
        e.Env.Penumbra.Own[c1] = null;
        e.Env.Penumbra.Own[c2] = null;
        e.Env.Penumbra.Choose(c1, "Venue", "Off");
        e.Env.Penumbra.Choose(c2, "Venue", "Nebula");   // after the point Aurora goes in
        e.Updater.DismissEffect();
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(3);
        Assert.Equal(["Off"], FollowUp.Own(e, c1)["Venue"]);
        Assert.Equal(["Nebula"], FollowUp.Own(e, c2)["Venue"]);   // never shifted onto Aurora
        Assert.DoesNotContain(Strings.Effects.ChatStillOn, e.Env.Chat);

        // Penumbra refuses every write: the check tries once more, then one warning and one chat line
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(3);
        e.Env.Penumbra.Choose(c2, "Venue", "Nebula");
        e.Env.Penumbra.SaveFails = g => g == "Venue";
        e.Updater.DismissEffect();
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(5);
        Assert.Equal(["Aurora"], FollowUp.Own(e, c2)["Venue"]);
        Assert.Single(e.Env.Chat, Strings.Effects.ChatStillOn);
        Assert.Equal(2, e.Env.Log.Lines.Count(l => l.Text.Contains("putting the choice back")));   // tried, then once more
        Assert.Single(e.Env.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("couldn't switch an added effect back off"));
    }
}

public class PostFlushCheckTests
{
    [Fact] // [EDGE-effect-browser-60]
    public void CarryWriteRefused_CheckPutsChoiceBack_NoWarning()
    {
        using var e = new EffectEnv();
        var c = Guid.NewGuid();
        e.Add(Nebula);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(2);
        e.Env.Penumbra.Own[c] = null;
        e.Env.Penumbra.Choose(c, "Venue", "Nebula");
        int refused = 0;
        e.Env.Penumbra.SaveFails = g => g == "Venue" && refused++ == 0;   // only the carry's write
        e.Updater.DismissEffect();
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(5);
        Assert.True(refused > 0);   // the carry's write was refused
        Assert.Equal(["Nebula"], FollowUp.Own(e, c)["Venue"]);
        Assert.DoesNotContain(e.Env.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("couldn't switch"));
        Assert.DoesNotContain(Strings.Effects.ChatStillOn, e.Env.Chat);
    }
}

public class PostFlushReadTests
{
    private static (EffectEnv Env, Guid Collection) Setup()
    {
        var e = new EffectEnv();
        var c = Guid.NewGuid();
        e.Add(Nebula);
        e.Run();
        e.Env.Run(2);
        e.Env.Penumbra.Own[c] = null;
        e.Env.Penumbra.Choose(c, "Venue", "Nebula");
        e.Updater.DismissEffect();
        return (e, c);
    }

    [Fact] // [EDGE-effect-browser-60]
    public void SettingsUnreadable_RetriedOnce_ThenOneWarningAndChat()
    {
        var (e, c) = Setup();
        using var owner = e;
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Penumbra.ReadFails = id => id == c;   // from the check on: the carry has written by now
        e.Env.Run(5);
        Assert.Single(e.Env.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("couldn't switch an added effect back off"));
        Assert.Single(e.Env.Chat, Strings.Effects.ChatStillOn);
    }

    [Fact] // [EDGE-effect-browser-60]
    public void SettingsUnreadableOnce_ThenRead_NoWarning()
    {
        var (e, c) = Setup();
        using var owner = e;
        int reads = 0;
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Penumbra.ReadFails = id => id == c && reads++ == 0;
        e.Env.Run(5);
        Assert.True(reads > 1);
        Assert.DoesNotContain(e.Env.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("couldn't switch"));
        Assert.DoesNotContain(Strings.Effects.ChatStillOn, e.Env.Chat);
        Assert.Equal(["Nebula"], FollowUp.Own(e, c)["Venue"]);
    }
}

public class EventFollowUpTests
{
    private static (EffectEnv Env, EffectManifest Jar) Setup()
    {
        var e = new EffectEnv(framework: true);
        var jar = e.World.Jar("Jar 1 - New Year's", "nye10");
        e.Publish(jar, kind: "event");
        return (e, jar);
    }

    [Fact] // [EDGE-effect-browser-51]
    public void Jar2Chosen_ThenAddJar1_AppendedAtEnd_Jar2StillChosen()
    {
        var (e, jar1) = Setup();
        using var owner = e;
        var jar2 = e.World.Jar("Jar 2 - Spring", "spring");
        e.Publish(jar2, kind: "event");
        var c = Guid.NewGuid();
        e.Env.Penumbra.Own[c] = null;
        e.Add(jar2.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(2);
        e.Env.Penumbra.Choose(c, "v6 Event Jars", "Jar 2 - Spring");
        e.Updater.DismissEffect();
        e.Add(jar1.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(3);
        Assert.Equal(["Off", "Jar 2 - Spring", "Jar 1 - New Year's"], OptionNames(MetaIndexView.Group(e.Meta(), JarMenu)!));
        Assert.Equal(["Jar 2 - Spring"], FollowUp.Own(e, c)["v6 Event Jars"]);
    }

    [Fact] // [EDGE-effect-browser-65]
    public void PhaseMenuNonOffDefault_NoCorrectionWrites_NoWarning_NoChat_StillInert()
    {
        var (e, jar) = Setup();
        using var owner = e;
        var c = Guid.NewGuid();
        e.Env.Penumbra.Own[c] = null;
        e.Env.Penumbra.Choose(c, "Lights", "Spots");   // the collection has its own settings
        e.Add(jar.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(3);
        Assert.Equal(["Off"], FollowUp.Own(e, c)["v6 Event Jars"]);
        Assert.Equal(["Jar 1 - New Year's Pre-show"], FollowUp.Own(e, c)["v6 Jar 1 - New Year's"]);   // its default, gated off
        Assert.DoesNotContain(e.Env.Log.Lines, l => l.Text.Contains("putting the choice back") || l.Level == "Warning");
        Assert.DoesNotContain(Strings.Effects.ChatStillOn, e.Env.Chat);
        var phase = MetaIndexView.Group(e.Meta(), jar.Helpers[0].Id)!;
        Assert.True(Conditions.GatedAtRoot(phase["Condition"], jar.OptionId));
    }

    [Fact] // [EDGE-effect-browser-66]
    public void JarReaddAfterUninstallKeptEditedFile_Succeeds_KeptFileUntouchedAndListed()
    {
        var (e, jar) = Setup();
        using var owner = e;
        e.Add(jar.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.WriteFile("nye10/show.avfx", UpdateFixtures.B("my show"));
        e.Updater.DismissEffect();
        e.Remove(jar.OptionId);
        var s = e.Run();
        Assert.Contains("nye10/show.avfx", s.Kept!);
        e.Updater.DismissEffect();
        e.Add(jar.OptionId);
        s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, $"{s.Phase} {s.Refusal} {s.Problem}");
        Assert.Equal("my show", FollowUp.Text(e, "nye10/show.avfx"));
        Assert.Contains("nye10/show.avfx", s.Kept!);
        Assert.DoesNotContain("nye10/show.avfx", e.Records[jar.OptionId].Files.Keys);
    }

    [Fact] // [EDGE-effect-browser-45] [AC-effect-browser-8]
    public void JarSurvivesUpdate_ThenReleaseContainsJar_UninstallPartOfMod()
    {
        var (e, jar) = Setup();
        using var owner = e;
        e.Add(jar.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Updater.DismissEffect();
        var files = e.ReleaseFileBytes.ToDictionary(kv => kv.Key, kv => kv.Value);
        var v2 = (JsonObject)e.World.Release.DeepClone();
        v2["Version"] = "6.587";
        files["venue/off.avfx"] = UpdateFixtures.B("off v2");
        e.Env.Publisher.Publish(v2, files);
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(4);
        Assert.Equal(UpdatePhase.Applied, e.Updater.Status.Phase);
        Assert.True(MetaIndexView.HasOption(e.Meta(), jar.OptionId));
        Assert.True(e.Env.Exists("nye10/show.avfx"));
        Assert.True(e.Records.ContainsKey(jar.OptionId));

        // a later release ships the jar itself: it's the mod's now
        var v3 = (JsonObject)v2.DeepClone();
        v3["Version"] = "6.588";
        ((JsonArray)MetaIndexView.Group(v3, JarMenu)!["Options"]!).Add(jar.Option.DeepClone());
        ((JsonArray)v3["Groups"]!).Add(jar.Helpers[0].Value.DeepClone());
        files["nye10/show.avfx"] = UpdateFixtures.B("nye10/show.avfx");
        e.Env.Publisher.Publish(v3, files);
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(4);
        Assert.Equal("6.588", e.Updater.Status.Version);
        e.Remove(jar.OptionId);
        Assert.Equal(EffectRefusal.PartOfMod, e.Run().Refusal);
        Assert.False(e.Records.ContainsKey(jar.OptionId));
    }

    [Fact] // [AC-effect-browser-9]
    public void DerivedAssetRoot_MustBeTheJarsOwnFolder()
    {
        var w = new EffectWorld(framework: true);
        var releaseFiles = w.ReleaseFiles.Keys.ToList();
        var own = w.Jar("Jar 1 - New Year's", "nye10") with { AssetRootDerived = true };
        Assert.Equal(EffectRefusal.None, JarRules.Check(w.Release, w.Release, releaseFiles, own).Refusal);
        // files under venue/, where the release already has files: refused when the folder was only worked out
        var shared = w.Jar("Jar 9 - Venue", "venue");
        Assert.Equal(EffectRefusal.None, JarRules.Check(w.Release, w.Release, releaseFiles, shared).Refusal);
        Assert.Equal((EffectRefusal.ChangesBase, "J4"), (JarRules.Check(w.Release, w.Release, releaseFiles, shared with { AssetRootDerived = true }) is var r ? (r.Refusal, r.Rule) : default));
    }
}

public class EffectBrowsingFollowUpTests
{
    [Fact] // [AC-effect-browser-9] [EDGE-effect-browser-42]
    public void JarTile_NoFramework_SaysUpdate_BeforeAnyDownload()
    {
        using var e = new EffectEnv(framework: false);
        var jar = new EffectWorld(framework: true).Jar("Jar 1 - New Year's", "nye10");
        e.Publish(jar, kind: "event");
        var info = InstalledEffects.Classify(e.Catalogue, e.World.Slim, _ => true, new Dictionary<string, EffectRecord>(), "6.586", EventCopyState.Clean);
        Assert.False(info[jar.OptionId].CanAdd);
        Assert.Equal(EffectRefusal.NeedsMenus, info[jar.OptionId].AddBlocked);
        Assert.True(info[Aurora].CanAdd);
        Assert.Equal(Strings.Effects.RefusalNeedsFramework, PicklesPlayback.Gui.EffectBrowserViewModel.RefusalText(info[jar.OptionId].AddBlocked, jar: true));
        // a copy no check has matched yet: its own reason, not "another version"
        var unmatched = InstalledEffects.Classify(e.Catalogue, e.World.Slim, _ => true, new Dictionary<string, EffectRecord>(), null, EventCopyState.Clean);
        Assert.Equal(EffectRefusal.NotMatched, unmatched[Aurora].AddBlocked);
    }

    [Fact] // [EDGE-effect-browser-1]
    public async Task FreshCache_NoDownload_ForceAndOldFetch()
    {
        var dir = BrowseFixtures.TempDir();
        try
        {
            var pub = new FakePublisher();
            var site = new FakeUpdateSource(pub);
            pub.Files[CatalogueClient.Path] = BrowseFixtures.CatalogueBytes();
            var client = new CatalogueClient(dir);
            await client.Load(site, CancellationToken.None);
            site.Requests.Clear();
            var fresh = await client.Load(site, CancellationToken.None);
            Assert.NotNull(fresh.Catalogue);
            Assert.Empty(site.Requests);
            await client.Load(site, CancellationToken.None, force: true);
            Assert.Single(site.Requests);
            await client.Load(site, CancellationToken.None, nowUtc: DateTime.UtcNow + CatalogueClient.MaxAge + TimeSpan.FromMinutes(1));
            Assert.Equal(2, site.Requests.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void EffectsJson_Unreadable_CopyKept_Warned()
    {
        var dir = BrowseFixtures.TempDir();
        try
        {
            var path = Path.Combine(dir, UpdateFixtures.Ident, "effects.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ not json");
            var warnings = new List<string>();
            var store = new EffectStore(dir, warnings.Add);
            Assert.Empty(store.For(UpdateFixtures.Ident, "C:/mods/DJ"));
            Assert.Equal("{ not json", File.ReadAllText(path + ".bad"));
            store.For(UpdateFixtures.Ident, "C:/mods/DJ");
            Assert.Single(warnings);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class EffectServiceFollowUpTests
{
    private static void Publish(EffectEnv env, string version = "6.586")
    {
        var effects = new JsonArray(env.Catalogue.Effects.Select(x => (JsonNode)new JsonObject
        {
            ["optionId"] = x.OptionId, ["optionName"] = x.OptionName, ["groupId"] = x.GroupId, ["groupName"] = x.GroupName, ["contentHash"] = x.ContentHash,
            ["optionIndex"] = x.OptionIndex, ["creator"] = x.Creator, ["package"] = x.Package, ["packageSha256"] = x.PackageSha256, ["packageSize"] = x.PackageSize,
        }).ToArray());
        env.Env.Publisher.Files[CatalogueClient.Path] = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["schema"] = 1, ["kind"] = CatalogueFormat.Kind, ["version"] = version, ["source"] = new JsonObject { ["identifier"] = UpdateFixtures.Ident },
            ["effects"] = effects,
        }.ToJsonString());
    }

    private static EffectBrowserState Wait(EffectService s, Func<EffectBrowserState, bool> done)
    {
        for (var until = DateTime.UtcNow.AddSeconds(20); DateTime.UtcNow < until; Thread.Sleep(20))
            if (s.State is var st && done(st)) return st;
        throw new TimeoutException();
    }

    [Fact] // [AC-effect-browser-2]
    public void PenumbraRead_OnlyOnTheCallingThread()
    {
        using var e = new EffectEnv();
        Publish(e);
        using var service = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log);
        e.Env.Penumbra.ReadThreads.Clear();
        service.Load();
        Wait(service, x => !x.Loading && x.Target != null);
        Assert.NotEmpty(e.Env.Penumbra.ReadThreads);
        Assert.All(e.Env.Penumbra.ReadThreads, t => Assert.Equal(Environment.CurrentManagedThreadId, t));
    }

    [Fact] // [AC-effect-browser-2]
    public void Refresh_AtMostEveryTenSeconds()
    {
        using var e = new EffectEnv();
        Publish(e);
        using var service = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log);
        service.Load();
        Wait(service, x => !x.Loading && x.Catalogue != null);
        e.Env.Source.Requests.Clear();
        service.Refresh();
        Wait(service, x => !x.Loading);
        Assert.Single(e.Env.Source.Requests, r => r == CatalogueClient.Path);
        service.Refresh();   // again, at once: nothing asked
        Thread.Sleep(100);
        Wait(service, x => !x.Loading);
        Assert.Single(e.Env.Source.Requests, r => r == CatalogueClient.Path);
    }

    [Fact] // [AC-effect-browser-10]
    public void CachedCatalogueOfAnotherRelease_DownloadedAgain()
    {
        using var e = new EffectEnv();
        Publish(e, "6.585");
        using (var first = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log))
        {
            first.Load();
            Assert.Equal("6.585", Wait(first, x => !x.Loading && x.Catalogue != null).Catalogue!.Version);
        }
        Publish(e);   // the site now has the installed release's catalogue; the cached 6.585 copy is still fresh
        using var service = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log);
        service.Load();
        Assert.Equal("6.586", Wait(service, x => !x.Loading && x.Catalogue != null).Catalogue!.Version);
    }

    [Fact] // [AC-effect-browser-10]
    public void SiteBehindInstalledRelease_CacheStillUsed_OneRefetchOnly()
    {
        using var e = new EffectEnv();
        Publish(e, "6.585");   // the site has no catalogue for the installed 6.586 yet
        using (var first = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log))
        {
            first.Load();
            Wait(first, x => !x.Loading && x.Catalogue != null);
        }
        e.Env.Source.Requests.Clear();
        using var service = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log);
        service.Load();
        Wait(service, x => !x.Loading && x.Catalogue != null);
        service.Load();
        Thread.Sleep(50);
        Wait(service, x => !x.Loading);
        service.Load();
        Thread.Sleep(50);
        Wait(service, x => !x.Loading);
        Assert.True(e.Env.Source.Requests.Count(r => r == CatalogueClient.Path) <= 1);
        Assert.Equal("6.585", service.State.Catalogue!.Version);
    }

    [Fact] // [AC-effect-browser-2]
    public void RefreshAskedWhileLoading_RunsAfter_NotDropped()
    {
        using var e = new EffectEnv();
        Publish(e);
        using var release = new ManualResetEventSlim();
        e.Env.Source.FailWith = p => { if (p == CatalogueClient.Path) release.Wait(TimeSpan.FromSeconds(10)); return null; };
        using var service = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log);
        service.Load();   // blocked in the download
        Publish(e, "6.587");
        service.Refresh();   // asked for while the first runs
        release.Set();
        var s = Wait(service, x => x.Catalogue?.Version == "6.587");
        Assert.Equal("6.587", s.Catalogue!.Version);
    }
}

/// <summary>From adversarial QA.</summary>
public class EffectQaRegressionTests
{
    private sealed class BlockingSite(IUpdateSource inner) : IUpdateSource
    {
        public CancellationToken Seen;
        public readonly TaskCompletionSource Entered = new();
        public async Task<byte[]> Get(string relative, long maxBytes, CancellationToken ct)
        {
            if (relative.EndsWith(".zip", StringComparison.Ordinal)) { Seen = ct; Entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
            return await inner.Get(relative, maxBytes, ct);
        }
        public async Task Download(string relative, string file, long maxBytes, CancellationToken ct) =>
            await File.WriteAllBytesAsync(file, await Get(relative, maxBytes, ct), ct);
    }

    [Fact] // [EDGE-effect-browser-34]
    public void Unload_CancelsAChangeStillDownloading()
    {
        using var e = new EffectEnv();
        var site = new BlockingSite(e.Env.Source);
        e.Env.EffectSite = site;
        e.Env.BackgroundHook = w => Task.Run(w);
        e.Add(Aurora);
        e.Env.Run(1);
        Assert.True(site.Entered.Task.Wait(5000));
        var t0 = DateTime.UtcNow;
        e.Updater.Dispose();
        Assert.True(site.Seen.IsCancellationRequested);
        Assert.True(DateTime.UtcNow - t0 < TimeSpan.FromSeconds(4));
    }

    [Fact] // [AC-effect-browser-5]
    public void SameChangeAgain_RightAfterItWentIn_Ignored()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.False(e.Add(Aurora));   // a second click before the tiles caught up
        Assert.Equal(EffectPhase.Applied, e.Updater.Effect.Phase);
        Assert.True(e.Remove(Aurora));   // another change is fine
    }

    [Fact] // [EDGE-effect-browser-32]
    public void Preview_FailedOffline_TriedAgainLater()
    {
        using var e = new EffectEnv();
        var data = Encoding.UTF8.GetBytes("jpeg bytes");
        var sha = UpdateFixtures.Sha(data);
        var published = $"previews/files/{Aurora}/{sha[..16]}.still.jpg";
        e.Env.Publisher.Files[published] = data;
        bool down = true;
        e.Env.Source.FailWith = p => down && p.StartsWith("previews", StringComparison.Ordinal) ? new System.Net.Http.HttpRequestException("offline") : null;
        using var svc = new EffectService(e.Updater, () => e.Env.Source, e.Env.State, e.Env.Log) { PreviewRetry = TimeSpan.FromMilliseconds(100) };
        Assert.Null(svc.Preview(published, sha, 1 << 20));
        Thread.Sleep(300);
        down = false;
        string? got = null;
        for (int i = 0; i < 50 && got == null; i++) { got = svc.Preview(published, sha, 1 << 20); Thread.Sleep(50); }
        Assert.NotNull(got);
        Assert.True(File.Exists(got));
    }

    [Fact] // [EDGE-effect-browser-48]
    public void TabIds_BySection_NotPosition()
    {
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "EffectBrowserWindow.cs"));
        Assert.Contains("###fx-tab-{sections[i].Title}", src);
        Assert.DoesNotContain("###fx-tab-{i}", src);
    }
}
