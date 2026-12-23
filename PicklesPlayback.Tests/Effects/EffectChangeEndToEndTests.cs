using System.IO;
using System;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.EffectWorld;

namespace PicklesPlayback.Tests.Effects;

/// <summary>Effect changes through the real updater, applier and a Penumbra that behaves as Penumbra's source does.</summary>
public class EffectChangeEndToEndTests
{
    private static bool Has(JsonObject meta, string optionId) => MetaIndexView.HasOption(meta, optionId);

    [Fact] // [AC-effect-browser-3] [AC-effect-browser-4]
    public void InstallThenUninstall_MetaAndFilesAsBefore()
    {
        using var e = new EffectEnv();
        var before = MetaNormalizer.Canon(e.Meta());
        Assert.True(e.Add(Aurora));
        var s = e.Run();
        Assert.Equal(EffectPhase.Applied, s.Phase);
        Assert.True(Has(e.Meta(), Aurora));
        Assert.True(e.Env.Exists("venue/aurora.avfx") && e.Env.Exists("helpers/h_a.avfx") && e.Env.Exists("helpers/h_an.avfx"));
        Assert.Equal(EffectRecord.Done, e.Records[Aurora].State);
        Assert.Equal(3, e.Records[Aurora].Files.Count);

        e.Updater.DismissEffect();
        Assert.True(e.Remove(Aurora));
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        // as before, but for the hidden placeholders where the effect's helpers were (Penumbra can't reload fewer groups)
        Assert.Equal(before, MetaNormalizer.Canon(GroupPlaceholders.Strip(e.Meta())));
        Assert.True(GroupPlaceholders.Is(MetaIndexView.Group(e.Meta(), HA)!));
        Assert.True(GroupPlaceholders.Is(MetaIndexView.Group(e.Meta(), HAN)!));
        Assert.False(e.Env.Exists("venue/aurora.avfx") || e.Env.Exists("helpers/h_a.avfx") || e.Env.Exists("helpers/h_an.avfx"));
        Assert.True(e.Env.Exists("venue/off.avfx"));
        Assert.Empty(e.Records);
    }

    [Fact] // [AC-effect-browser-4] [EDGE-effect-browser-29]
    public void UninstallThenUpdate_StaysGone_NotDownloaded()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        e.Run();
        // the next release changes Aurora's file and its helper
        var v2 = (JsonObject)e.World.Release.DeepClone();
        v2["Version"] = "6.587";
        MetaIndexView.Group(v2, HAN)!["Priority"] = 4;
        var files = e.ReleaseFileBytes.ToDictionary(kv => kv.Key, kv => kv.Value);
        files["venue/aurora.avfx"] = UpdateFixtures.B("aurora v2");
        e.Env.Publisher.Publish(v2, files);
        e.Env.Source.Requests.Clear();
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(4);
        Assert.False(Has(e.Meta(), Aurora));
        Assert.True(GroupPlaceholders.Is(MetaIndexView.Group(e.Meta(), HAN)!));   // still a placeholder, not Pickles' new value
        Assert.False(e.Env.Exists("venue/aurora.avfx"));
        Assert.DoesNotContain(e.Env.Source.Requests, r => r.Contains(UpdateFixtures.Sha(UpdateFixtures.B("aurora v2"))));
        // the release changed the helper the uninstall removed: the notice says it stayed removed, and nothing else
        Assert.Equal([new MergeNote(MergeNoteKind.StayedDeleted, "H_AN")], e.Updater.Notice!.MergeNotes);
    }

    [Fact] // [AC-effect-browser-8] [EDGE-effect-browser-30]
    public void InstallThenUpdate_EffectFollowsRelease_NoKeptYourChange()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        var v2 = (JsonObject)e.World.Release.DeepClone();
        v2["Version"] = "6.587";
        MetaIndexView.Group(v2, HAN)!["Priority"] = 4;
        var files = e.ReleaseFileBytes.ToDictionary(kv => kv.Key, kv => kv.Value);
        files["venue/aurora.avfx"] = UpdateFixtures.B("aurora v2");
        e.Env.Publisher.Publish(v2, files);
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(4);
        Assert.Equal(UpdatePhase.Applied, e.Updater.Status.Phase);
        Assert.Equal("aurora v2", System.Text.Encoding.UTF8.GetString(e.Env.ReadFile("venue/aurora.avfx")));
        var han = MetaIndexView.Group(e.Meta(), HAN)!;
        Assert.Equal(4, (int)han["Priority"]!);
        Assert.Equal(Or(Setting(Aurora)).ToJsonString(), han["Condition"]!.ToJsonString());   // still pruned for the slim copy
        Assert.DoesNotContain(e.Updater.Notice!.MergeNotes, n => n.Kind == MergeNoteKind.KeptYourChange);
        Assert.False(Has(e.Meta(), Nebula));
    }

    [Fact] // [AC-effect-browser-7] [EDGE-effect-browser-16]
    public void Uninstall_EditedOrStillUsedFilesKept()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        e.Updater.DismissEffect();
        e.Add(Nebula);
        e.Run();
        e.Updater.DismissEffect();
        e.Env.WriteFile("venue/aurora.avfx", UpdateFixtures.B("my own aurora"));   // the player's edit
        e.Remove(Aurora);
        var s = e.Run();
        Assert.Equal(EffectPhase.Applied, s.Phase);
        Assert.True(e.Env.Exists("venue/aurora.avfx"));   // edited: kept and listed
        Assert.Contains("venue/aurora.avfx", s.Kept!);
        Assert.True(e.Env.Exists("helpers/h_an.avfx"));   // Nebula still uses it
        Assert.False(e.Env.Exists("helpers/h_a.avfx"));
    }

    [Fact] // [AC-effect-browser-7]
    public void PlaylistEditorCustomisationsSurviveAddAndUninstall()
    {
        using var e = new EffectEnv();
        // Playlist Editor's dances and pictures, and a menu of its own in meta.json
        var dance = UpdateFixtures.B("editor dance");
        var picture = UpdateFixtures.B("editor picture");
        e.Env.WriteFile("ppe-dances/song1.pap", dance);
        e.Env.WriteFile("ui/eq55.atex", picture);
        var meta = e.Meta();
        var editorGroup = UpdateFixtures.Group("Editor Dances", "Single", 0, UpdateFixtures.Option("Song 1", ("chara/x.pap", "ppe-dances/song1.pap")));
        ((System.Text.Json.Nodes.JsonArray)meta["Groups"]!).Add(editorGroup);
        e.Env.WriteFile("meta.json", UpdateFixtures.Compact(meta));
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.Equal(dance, File.ReadAllBytes(Path.Combine(e.Env.ModFolder, "ppe-dances", "song1.pap")));
        Assert.Equal(picture, File.ReadAllBytes(Path.Combine(e.Env.ModFolder, "ui", "eq55.atex")));
        Assert.Contains(MetaIndex.Groups(e.Meta()), g => MetaIndex.Text(g["Name"]) == "Editor Dances");
    }

    [Fact] // [AC-effect-browser-6] [EDGE-effect-browser-24]
    public void PenumbraRewritesMeta_RolledBack_RecordReverted()
    {
        using var e = new EffectEnv();
        var before = MetaNormalizer.Canon(e.Meta());
        e.Env.Penumbra.RewriteOnReload = b => UpdateFixtures.Compact(e.World.Slim);
        e.Add(Aurora);
        var s = e.Run();
        Assert.Equal(EffectPhase.Failed, s.Phase);
        Assert.Equal(UpdateProblem.MetaRewritten, s.Problem);
        Assert.Equal(before, MetaNormalizer.Canon(e.Meta()));
        Assert.False(e.Env.Exists("venue/aurora.avfx"));
        Assert.Empty(e.Records);
        // both sides kept to compare: what was written and what Penumbra left
        Assert.Equal(UpdateFixtures.Compact(e.World.Slim), File.ReadAllBytes(Path.Combine(e.Env.State, ModUpdater.RewriteRead)));
        Assert.NotEqual(File.ReadAllBytes(Path.Combine(e.Env.State, ModUpdater.RewriteWritten)), File.ReadAllBytes(Path.Combine(e.Env.State, ModUpdater.RewriteRead)));
    }

    [Fact] // [AC-effect-browser-6] [EDGE-effect-browser-24]
    public void PenumbraDropsMod_RolledBack()
    {
        using var e = new EffectEnv();
        string dir = UpdateEnv.Dir;
        e.Env.Penumbra.OnReload = () => e.Env.Penumbra.Mods.Remove(dir);
        e.Add(Aurora);
        var s = e.Run();
        Assert.Equal(UpdateProblem.NotLoaded, s.Problem);
        Assert.False(Has(e.Meta(), Aurora));
        Assert.Empty(e.Records);
    }

    [Fact] // [AC-effect-browser-5]
    public void Gate_SongAndEditor_Wait_ThenApply()
    {
        using var e = new EffectEnv();
        e.Env.Song = true;
        e.Add(Aurora);
        e.Env.Run(3);
        Assert.Equal((EffectPhase.Waiting, WaitReason.Song), (e.Updater.Effect.Phase, e.Updater.Effect.Wait));
        e.Env.Song = false;
        e.Env.Editor.IsRunning = true;
        e.Env.Run(2);
        Assert.Equal(WaitReason.Editor, e.Updater.Effect.Wait);
        Assert.False(Has(e.Meta(), Aurora));
        e.Env.Editor.IsRunning = false;
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
    }

    [Fact] // [AC-effect-browser-5] [EDGE-effect-browser-38] [EDGE-effect-browser-61]
    public void OtherPluginTemp_ApplyAnywayAfterTenRetries_TheirSettingLeftAlone()
    {
        using var e = new EffectEnv();
        var c = Guid.NewGuid();
        e.Env.Penumbra.Own[c] = null;
        e.Env.Penumbra.Temp[c] = new TempHolder(true, false, "Other Plugin");
        e.Add(Aurora);
        e.Env.Run(2);
        Assert.Equal(WaitReason.OtherTemp, e.Updater.Effect.Wait);
        Assert.False(e.Updater.Effect.OverrideAvailable);
        for (int i = 0; i < ModUpdater.OverrideAfterChecks; i++) { e.Updater.RetryEffect(); e.Env.Run(1); }
        Assert.True(e.Updater.Effect.OverrideAvailable);
        Assert.False(e.Updater.Status.OverrideAvailable);   // the updater's own Apply anyway is separate (EDGE-63)
        e.Updater.ApplyEffectAnyway();
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.DoesNotContain("remove-own-temp", e.Env.Penumbra.Calls);
    }

    [Fact] // [AC-effect-browser-5] [EDGE-effect-browser-20]
    public void OneChangeAtATime_CancelBeforeSwap()
    {
        using var e = new EffectEnv();
        e.Env.Song = true;
        Assert.True(e.Add(Aurora));
        Assert.False(e.Add(Nebula));
        e.Env.Run(2);
        e.Updater.CancelEffect();
        Assert.Equal(EffectPhase.Cancelled, e.Updater.Effect.Phase);
        e.Env.Song = false;
        e.Env.Run(3);
        Assert.False(Has(e.Meta(), Aurora));
        Assert.False(e.Env.Exists("venue/aurora.avfx.cu-new"));
        Assert.True(e.Add(Nebula));
    }

    [Fact] // [EDGE-effect-browser-40] [EDGE-effect-browser-15]
    public void Choices_KeptAcrossInsertedGroups_RemovedChoiceBackToDefault()
    {
        using var e = new EffectEnv();
        var c = Guid.NewGuid();
        e.Env.Penumbra.Own[c] = null;
        e.Env.Penumbra.Choose(c, "Lights", "Spots");
        e.Add(Aurora);
        e.Run();
        e.Env.Run(2);   // the setting writes
        Assert.Equal(["Spots"], e.Env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!["Lights"]);
        Assert.Equal(["Off"], e.Env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!["Venue"]);   // never on after the add
        e.Env.Penumbra.Choose(c, "Venue", "Aurora");
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        e.Run();
        e.Env.Run(2);
        Assert.Equal(["Off"], e.Env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!["Venue"]);
        Assert.Equal(["Spots"], e.Env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!["Lights"]);
    }

    [Fact] // [EDGE-effect-browser-18]
    public void StagedUpdate_SetAside_ThenPlannedAgain()
    {
        using var e = new EffectEnv();
        e.Env.Config.ModUpdateAuto = false;
        var v2 = (JsonObject)e.World.Release.DeepClone();
        v2["Version"] = "6.587";
        var files = e.ReleaseFileBytes.ToDictionary(kv => kv.Key, kv => kv.Value);
        files["venue/off.avfx"] = UpdateFixtures.B("off v2");
        e.Env.Publisher.Publish(v2, files);
        e.Env.Check().GetAwaiter().GetResult();
        Assert.Equal(UpdatePhase.Ready, e.Updater.Status.Phase);
        // the catalogue is still 6.586, as the installed copy: the add goes in, the update is planned again after
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.False(e.Env.Exists("venue/off.avfx.cu-new"));
        e.Env.Run(2);
        Assert.Equal(UpdatePhase.Ready, e.Updater.Status.Phase);
    }

    [Fact] // [EDGE-effect-browser-23] [EDGE-effect-browser-58]
    public void PendingRecord_SettledAtStart()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        var store = new EffectStore(e.Env.State);
        var rec = store.For(UpdateFixtures.Ident, e.Env.ModFolder)[Aurora];
        store.Put(UpdateFixtures.Ident, e.Env.ModFolder, Aurora, rec with { State = EffectRecord.Pending });   // crashed before the confirm
        e.Env.Build();
        Assert.Equal(EffectRecord.Done, e.Records[Aurora].State);
        // a pending add that never reached meta.json is dropped
        store.Put(UpdateFixtures.Ident, e.Env.ModFolder, Nebula, rec with { State = EffectRecord.Pending });
        e.Env.Build();
        Assert.False(e.Records.ContainsKey(Nebula));
    }

    private static void DeleteOption(EffectEnv e, string optionId)
    {
        var meta = e.Meta();
        var options = (JsonArray)MetaIndexView.Group(meta, Venue)!["Options"]!;
        options.Remove(options.First(o => (string?)o!["Id"] == optionId));
        e.Env.WriteMeta(meta);
    }

    [Fact] // [AC-cue-issues-12]
    public void OptionDeletedOutside_UninstallThenAddWorks_RepeatNotIgnored()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        DeleteOption(e, Aurora);
        var target = e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!;
        var info = InstalledEffects.Classify(e.Catalogue, e.Meta(), _ => true, target.Records, target.InstalledVersion, EventCopyState.Clean)[Aurora];
        Assert.Equal((EffectState.OptionDeleted, false, true), (info.State, info.CanAdd, info.CanUninstall));
        e.Updater.DismissEffect();
        Assert.True(e.Remove(Aurora));
        var s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, $"{s.Phase} {s.Refusal} {s.Problem}");
        Assert.False(e.Env.Exists("venue/aurora.avfx") || e.Env.Exists("helpers/h_a.avfx") || e.Env.Exists("helpers/h_an.avfx"));
        Assert.Empty(e.Records);

        Assert.True(e.Add(Aurora));
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.False(e.Add(Aurora));   // a second click, before the tiles were read again
        e.Updater.EffectShown(e.Updater.AppliedEffect);
        DeleteOption(e, Aurora);
        Assert.True(e.Add(Aurora));    // a new request now, without closing the status line
    }

    [Fact] // [AC-cue-issues-11][EDGE-cue-issues-42]
    public void EditedHelper_KeptWithItsFile_ListedAndUsedAgain()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        var meta = e.Meta();
        MetaIndexView.Group(meta, HA)!["Name"] = "My lights";
        e.Env.WriteMeta(meta);
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        var s = e.Run();
        Assert.Equal(EffectPhase.Applied, s.Phase);
        Assert.Equal(["My lights"], s.KeptMenus!);
        Assert.Equal(["helpers/h_a.avfx"], s.Kept!);
        Assert.True(e.Env.Exists("helpers/h_a.avfx"));
        Assert.False(e.Env.Exists("venue/aurora.avfx"));
        var record = e.Records[Aurora];
        Assert.True(record.IsLeftover);
        Assert.Equal([HA], record.KeptHelpers);
        // a leftover never counts as installed
        var target = e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!;
        Assert.Equal(EffectState.NotInstalled, InstalledEffects.Classify(e.Catalogue, e.Meta(), _ => true, target.Records, target.InstalledVersion, EventCopyState.Clean)[Aurora].State);

        e.Updater.DismissEffect();
        e.Add(Aurora);
        s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, $"{s.Phase} {s.Refusal} {s.Problem}");
        Assert.Equal("My lights", (string?)MetaIndexView.Group(e.Meta(), HA)!["Name"]);
        Assert.True(e.Records[Aurora].IsAdded);
        Assert.Empty(e.Records[Aurora].KeptHelpers);
        Assert.Equal(3, e.Records[Aurora].Files.Count);   // the kept file is ours again
    }

    /// <summary>The mod says another version: one that is published (a reinstall), or the player's own text.</summary>
    private static void SetVersion(EffectEnv e, string version)
    {
        var meta = e.Meta();
        meta["Version"] = version;
        e.Env.WriteMeta(meta);
    }

    private static void PublishNext(EffectEnv e, string version, string? description = null)
    {
        var next = (JsonObject)e.World.Release.DeepClone();
        next["Version"] = version;
        if (description != null) next["Description"] = description;
        e.Env.Publisher.Publish(next, e.ReleaseFileBytes);
    }

    [Fact] // [AC-cue-issues-13]
    public void OtherReleaseInstalled_AddRefused_UninstallWorks()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        e.Env.Config.ModUpdateAuto = false;
        PublishNext(e, "6.587");
        SetVersion(e, "6.587");   // another release than the one remembered
        e.Env.BackgroundHook = null;
        Assert.Null(e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!.InstalledVersion);
        e.Updater.DismissEffect();
        e.Add(Nebula);
        var s = e.Run(1);
        Assert.Equal((EffectPhase.Refused, EffectRefusal.NotMatched), (s.Phase, s.Refusal));
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, $"{s.Phase} {s.Refusal} {s.Problem}");
        Assert.False(Has(e.Meta(), Aurora));
    }

    [Fact] // [EDGE-cue-issues-16]
    public void OwnVersionString_AddAfterCheck_UninstallAnyTime()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        SetVersion(e, "my own mix");
        e.Env.Build();   // a restart: no check has run yet
        Assert.Null(e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!.InstalledVersion);
        e.Env.Check().GetAwaiter().GetResult();
        Assert.Equal("6.586", e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!.InstalledVersion);
        e.Add(Nebula);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Build();
        e.Remove(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
    }

    [Fact] // [EDGE-cue-issues-43]
    public void RightVersionReinstalled_CheckClearsNotMatched()
    {
        using var e = new EffectEnv();
        e.Env.Config.ModUpdateAuto = false;
        PublishNext(e, "6.587");
        PublishNext(e, "6.588", "a new text");
        SetVersion(e, "6.587");   // neither the release remembered nor the latest
        e.Env.Check().GetAwaiter().GetResult();
        Assert.Null(e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!.InstalledVersion);
        int seen = e.Updater.MatchGeneration;
        SetVersion(e, "6.586");
        Assert.Equal("6.586", e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!.InstalledVersion);
        e.Env.Check().GetAwaiter().GetResult();
        Assert.NotEqual(seen, e.Updater.MatchGeneration);   // the tiles are read again
    }

    [Fact] // QA: the kept menu is named, and deleting it is the way out
    public void HelperKeptByUninstall_OtherEffectSharingIt_RefusedByName()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        var meta = e.Meta();
        MetaIndexView.Group(meta, HAN)!["Name"] = "Mine";
        e.Env.WriteMeta(meta);
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        Assert.Equal("Mine", Assert.Single(e.Run().KeptMenus!));
        e.Updater.DismissEffect();
        e.Add(Nebula);
        var s = e.Run();
        Assert.Equal((EffectPhase.Refused, EffectRefusal.HelperKept, "Mine"), (s.Phase, s.Refusal, s.Detail));
    }

    [Fact] // QA: an older build's record, and nothing to compare its helpers with
    public void OldRecord_NoReleaseRemembered_UninstallWaitsForACheck_ThenKeepsNothing()
    {
        using var e = new EffectEnv();
        e.Add(Aurora);
        e.Run();
        string dir = Path.Combine(e.Env.State, UpdateFixtures.Ident.ToLowerInvariant()), file = Path.Combine(dir, "effects.json");
        var json = (JsonObject)JsonNode.Parse(File.ReadAllBytes(file))!;
        foreach (var (_, recs) in (JsonObject)json["copies"]!)
            foreach (var (_, rec) in (JsonObject)recs!)
                foreach (var key in new[] { "copyId", "name", "helperHashes", "keptHelpers" }) ((JsonObject)rec!).Remove(key);
        File.WriteAllText(file, json.ToJsonString());
        foreach (var f in Directory.GetFiles(dir)) if (Path.GetFileName(f) != "effects.json") File.Delete(f);
        e.Env.Config.ModUpdateAuto = false;
        e.Env.Build();
        e.Remove(Aurora);
        var s = e.Run(1);
        Assert.Equal((EffectPhase.Refused, EffectRefusal.NotMatched), (s.Phase, s.Refusal));
        e.Env.Check().GetAwaiter().GetResult();
        e.Updater.DismissEffect();
        e.Remove(Aurora);
        s = e.Run();
        Assert.Equal(EffectPhase.Applied, s.Phase);
        Assert.Empty(s.KeptMenus ?? []);
        Assert.False(Has(e.Meta(), Aurora));
    }

    [Fact] // [EDGE-effect-browser-41]
    public void UninstallNotRecorded_Refused()
    {
        using var e = new EffectEnv();
        e.Remove(Aurora);
        var s = e.Run();
        Assert.Equal((EffectPhase.Refused, EffectRefusal.NotRecorded), (s.Phase, s.Refusal));
    }

    [Fact] // [EDGE-effect-browser-9]
    public void NeedsMenus_NoZipRequested()
    {
        using var e = new EffectEnv();
        var meta = e.Meta();
        ((JsonArray)meta["Groups"]!).RemoveAt(0);   // the player deleted the Venue menu
        e.Env.WriteMeta(meta);
        e.Env.Source.Requests.Clear();
        e.Add(Aurora);
        var s = e.Run();
        Assert.Equal(EffectRefusal.NeedsMenus, s.Refusal);
        Assert.DoesNotContain(e.Env.Source.Requests, r => r.EndsWith(".zip", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-effect-browser-5]
    public void ZipShaMismatch_NothingStaged()
    {
        using var e = new EffectEnv();
        e.Env.Source.Tamper = (path, b) => path.EndsWith(".zip", StringComparison.Ordinal) ? b.Select(x => (byte)(x ^ 1)).ToArray() : b;
        e.Add(Aurora);
        var s = e.Run();
        Assert.Equal(UpdateProblem.ShaMismatch, s.Problem);
        Assert.False(e.Env.Exists("venue/aurora.avfx.cu-new"));
        Assert.False(e.Env.Exists("meta.json.cu-new"));
    }

    [Fact] // [AC-effect-browser-11]
    public void Vanilla_AddAndUninstall_InZipManifest()
    {
        using var e = new EffectEnv();
        var m = e.World.Added("Meditate", file: "game/meditate.avfx");
        var swaps = (JsonObject)m.Option.DeepClone();
        swaps["Files"] = new JsonObject();
        swaps["FileSwaps"] = new JsonObject { ["vfx/alinapickle2.avfx"] = "vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx" };
        var helpers = System.Array.Empty<ManifestHelper>();
        m = m with { Option = swaps, Helpers = helpers, Files = [], ContentHash = EffectManifestFormat.ContentHash(swaps, helpers, [], []) };
        // a game effect's zip holds just its manifest, and there is no sibling .json
        using (var ms = new System.IO.MemoryStream())
        {
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            using (var s = zip.CreateEntry(m.OptionId + ".json").Open())
                s.Write(System.Text.Encoding.UTF8.GetBytes(EffectEnv.ManifestJson(m).ToJsonString()));
            e.Publish(m, section: EffectSection.Untested, zipOverride: ms.ToArray());
        }
        e.Env.Publisher.Files.Remove($"packages/6.586/{m.OptionId}.json");
        Assert.Equal(EffectSection.Untested, e.Catalogue.Find(m.OptionId)!.Section);
        Assert.True(e.Add(m.OptionId));
        var st = e.Run();
        Assert.True(st.Phase == EffectPhase.Applied, $"{st.Phase} {st.Refusal} {st.Problem}");
        Assert.Equal(EffectRecord.KindGame, e.Records[m.OptionId].Kind);
        e.Updater.DismissEffect();
        e.Remove(m.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.False(Has(e.Meta(), m.OptionId));
    }
}
