using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Every installed dance in the panel (docs/design/installed-dances.md): the index, picks, panel-added mods.</summary>
public class CueAllDancesControllerTests
{
    private static readonly CueChange Wave = new("Solo", "Dance", new[] { "Wave" });
    private static readonly CueChange Twirl = new("Solo", "Dance", new[] { "Twirl" });
    private static readonly CueChange Hop = new("Other", "Moves", new[] { "Hop" });

    /// <summary>Muzik (the song mod, chosen), Pickles (not ticked), and two standalone dance mods.</summary>
    private static ControllerRig Rig(bool start = true)
    {
        var r = CueControllerTests.PicklesRig(tick: false);
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl")));
        r.Mods.V4("Other", "Other Moves", Group("Moves", Off(), DanceOption("Hop")));
        r.Pen.List!["Solo"] = "Solo Dances by Ann";
        r.Pen.List["Other"] = "Other Moves";
        r.Config.SongModDirectories.Add("Muzik");
        r.Config.SongModsChosen = true;
        r.Config.TourSeen = true;
        if (start)
        {
            r.Start();
            r.Add("a", "b");
            r.Update();
        }
        return r;
    }

    private static string Text(CueChange c) => $"{c.Mod}/{c.Group}={string.Join(",", c.Options)}";

    private static void Has(ControllerRig r, int row, params CueChange[] expected) =>
        Assert.Equal(expected.Select(Text), (r.Snap.Queue[row].Cue?.Changes ?? []).Select(Text));

    private static Guid Id(ControllerRig r, int i) => r.Snap.Queue[i].EntryId;

    private static CueModData? Mod(ControllerRig r, string dir) => r.Config.CueMods.FirstOrDefault(m => m.ModDirectory == dir);

    private static void Want(ControllerRig r)
    {
        r.Controller.Post(new Edit.WantDanceIndex());
        r.Update(2);
    }

    private static void Pick(ControllerRig r, CueChange c, bool replace = true, params int[] rows)
    {
        r.Controller.Post(new Edit.PickDance(rows.Select(i => Id(r, i)).ToList(), c, replace));
        r.Update();
    }

    [Fact] // [EDGE-cue-all-dances-8]
    public void CancelScan_IncludesIndexPass()
    {
        using var r = Rig(start: false);
        var gate = new TaskCompletionSource<DanceIndexPass?>();
        r.DanceIndex = new DanceIndexStore(r.Log, null, f => gate.Task);
        r.Start();
        Want(r);
        Assert.Equal(DanceIndexState.Looking, r.Snap.Cues.IndexState);
        var task = r.Controller.CancelScan();
        Assert.NotNull(task);
        Assert.False(task!.IsCompleted);   // the unload waits for the index pass too
        gate.SetResult(null);
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact] // [AC-cue-all-dances-1][EDGE-cue-all-dances-1]
    public void PanelNeverOpened_NoPass_OpenedIndexesEveryInstalledMod()
    {
        using var r = Rig();
        r.Wait(10);
        Assert.Equal(DanceIndexState.NotWanted, r.Snap.Cues.IndexState);
        Assert.Empty(r.Snap.Cues.Installed);
        Assert.Empty(r.DanceIndex!.Reads);
        Want(r);
        Assert.Equal(DanceIndexState.Ready, r.Snap.Cues.IndexState);
        Assert.Equal(new[] { "Other", "Pickles", "Solo" }, r.Snap.Cues.Installed.Select(m => m.Directory).OrderBy(d => d, StringComparer.Ordinal));
        Assert.Equal(new[] { "Wave", "Twirl" }, r.Snap.Cues.Installed.Single(m => m.Directory == "Solo").Groups.Single().Options);
        Assert.Empty(r.Config.CueMods);   // listing ticks nothing
    }

    [Fact] // [AC-cue-all-dances-5][EDGE-cue-all-dances-34]
    public void ModAddedMovedEdited_RereadNamedDir_ModsChangedStampChecks_DebouncedByChangeQuiet()
    {
        using var r = Rig();
        Want(r);
        r.Mods.V4("New", "New Dance", Group("Dance", DanceOption("Floss"), DanceOption("Dab")));
        r.Pen.List!["New"] = "New Dance";
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "New", null));
        r.Update(2);
        Assert.DoesNotContain("New", r.Snap.Cues.Installed.Select(m => m.Directory));   // waits for the quiet gap
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Contains("New", r.Snap.Cues.Installed.Select(m => m.Directory));
    }

    [Fact] // [AC-cue-all-dances-5]
    public void RescanFull_And_RescanDances_ForceRereadOfEveryMod()
    {
        int reads = 0;
        using var r = Rig(start: false);
        r.DanceIndex = new DanceIndexStore(r.Log, null, f => Task.FromResult(f()),
            read: (root, dir, ct) => { reads++; return ModReader.Read(root, dir, ct); });
        r.Start();
        Want(r);
        int first = reads;
        Assert.True(first >= 4);
        r.Controller.Post(new Edit.WantDanceIndex());
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        Assert.Equal(first, reads);   // nothing changed: no reads
        r.Controller.Post(new Edit.RescanDances());
        r.Update(2);
        Assert.Equal(first * 2, reads);
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        Assert.Equal(first * 3, reads);
    }

    [Fact] // [EDGE-cue-all-dances-31]
    public void NullRootOrList_IndexStartThrottledToRefreshInterval()
    {
        using var r = Rig();
        var list = r.Pen.List;
        r.Pen.List = null;
        r.Controller.Post(new Edit.WantDanceIndex());
        r.Update(3);
        Assert.Equal(DanceIndexState.Looking, r.Snap.Cues.IndexState);
        r.Pen.List = list;
        r.Update(3);
        Assert.Empty(r.Snap.Cues.Installed);   // retried only after the interval
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 0.5);
        Assert.Equal(DanceIndexState.Ready, r.Snap.Cues.IndexState);
        Assert.NotEmpty(r.Snap.Cues.Installed);
    }

    [Fact] // [EDGE-cue-all-dances-33]
    public void WantDanceIndexRescanDancesAndPrune_KeepEditMessage_DoNotLiftHeldSaves()
    {
        using var r = Rig(start: false);
        r.HoldSaves = true;
        r.Start();
        r.Controller.Post(new Edit.SetDelay(1));   // any status line to keep
        r.Controller.Post(new Edit.SaveQueueAs("x", false));
        r.Update();
        var message = r.Snap.EditMessage;
        r.Controller.Post(new Edit.WantDanceIndex());
        r.Controller.Post(new Edit.RescanDances());
        r.Update(3);
        Assert.Equal(message, r.Snap.EditMessage);

        // Held saves stay held through the index and a startup prune. (Adoption follows only Load or Append, DJ edits.)
        using var held = Rig(start: false);
        held.HoldSaves = true;
        held.Config.CueMods.Add(new CueModData { ModDirectory = "Other", AutoTicked = true });   // pruned at startup
        held.Start();
        Assert.Null(Mod(held, "Other"));
        held.Controller.Post(new Edit.WantDanceIndex());
        held.Controller.Post(new Edit.RescanDances());
        held.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.Equal(0, held.Saves);
    }

    [Fact] // [AC-cue-all-dances-2][EDGE-cue-all-dances-14]
    public void PickDance_NotInCatalogNoRead_AddsPanelModPendsWithMessage_ResolvesOnCoveringScan_RecordsUse()
    {
        using var r = Rig();
        int scans = r.Scans;
        Pick(r, Wave, rows: 0);
        Assert.Equal(string.Format(Strings.Cue.AddingDanceModFmt, "Solo"), r.Snap.EditMessage);
        Assert.True(Mod(r, "Solo")!.AutoTicked);
        Assert.Null(r.Snap.Queue[0].Cue);
        Assert.Empty(r.Config.RecentDances);
        r.Update(3);
        Assert.True(r.Scans > scans);
        Has(r, 0, Wave);
        Assert.Equal(("Solo", "Dance", "Wave"), (r.Config.RecentDances[0].ModDirectory, r.Config.RecentDances[0].GroupName, r.Config.RecentDances[0].OptionName));
        Assert.Equal(new[] { new DanceKey("Solo", "Dance", "Wave") }, r.Snap.Cues.RecentDances);
    }

    [Fact] // [EDGE-cue-all-dances-14]
    public void PickDance_ScopedScanInFlightWithoutMod_DoesNotResolve_NextCoveringScanDoes()
    {
        using var r = Rig();
        r.Controller.Post(new Edit.Rescan(false));
        r.Update();
        int scans = r.Scans;
        r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, Wave, true));
        r.Update();   // the scan starts (without Solo), then the pick waits
        Assert.Equal(scans + 1, r.Scans);
        r.Update();   // that scan applies: it didn't read Solo, so the pick still waits; a scan with Solo starts
        Assert.Null(r.Snap.Queue[0].Cue);
        r.Update();
        Has(r, 0, Wave);
    }

    [Theory] // [AC-cue-issues-22][EDGE-cue-issues-26]
    [InlineData(true)]
    [InlineData(false)]
    public void IndexOnlyMulti_FirstClick_AddsToCurrent(bool read)
    {
        using var r = Rig(start: false);
        r.Mods.V4("Multi", "Multi Moves", TypedGroup("Moves", "Multi", DanceOption("One", "a/one.pap"), DanceOption("Two", "a/two.pap"), DanceOption("Three", "a/three.pap")));
        r.Pen.List!["Multi"] = "Multi Moves";
        r.Pen.Mods["Multi"] = new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["Moves"] = new[] { "Three" } });
        r.Start();
        r.Add("a", "b");
        r.Update();
        if (read) Want(r);
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 1) }, new CueEdit.Set(new CueChange("Multi", "Moves", new[] { "Two" }))));   // b has its own choice
        r.Update();
        r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0), Id(r, 1) }, new CueChange("Multi", "Moves", new[] { "One" }), false, AddToCurrent: true));
        r.Update(4);
        Has(r, 0, new CueChange("Multi", "Moves", new[] { "One", "Three" }));   // what is on, plus the click
        Has(r, 1, new CueChange("Multi", "Moves", new[] { "One", "Two" }));
    }

    [Fact] // [AC-cue-all-dances-2][EDGE-cue-all-dances-13]
    public void PickDance_ReadKnown_PanelAddedAndSetSameFrame_NoSettingsStep()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Wave, rows: 0);
        Has(r, 0, Wave);
        Assert.Null(r.Snap.EditMessage);
        Assert.True(Mod(r, "Solo")!.AutoTicked);
        Assert.DoesNotContain(r.Snap.Cues.Choices, c => c.Directory == "Solo" && c.Ticked);
    }

    [Fact] // [AC-cue-all-dances-2]
    public void PickedPanelDance_AppliesAtSwitch_AsTemporarySetOptions_RemovedOnStop()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Twirl, rows: 0);   // Wave is the mod's default: Twirl needs a write
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Contains(r.Pen.OptionWrites, w => w.Mod == "Solo" && w.Groups.TryGetValue("Dance", out var o) && o!.SequenceEqual(new[] { "Twirl" }));
        Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("Set Solo") || c == "Enable Solo");   // temporary only
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.True(Mod(r, "Solo")!.AutoTicked);   // still used by the queue
    }

    [Fact] // [AC-cue-all-dances-11][EDGE-cue-all-dances-51]
    public void PickDance_SecondDanceFromOtherMod_ReplacesFirst_OneEdit_LaterToggleAdds_FirstPruned()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Wave, rows: 0);
        int version = r.Controller.Queue.Version;
        Pick(r, Hop, rows: 0);
        Has(r, 0, Hop);
        Assert.Equal(version + 1, r.Controller.Queue.Version);
        r.Update();
        Assert.Null(Mod(r, "Solo"));   // nothing holds it any more
        Assert.True(Mod(r, "Other")!.AutoTicked);
        Pick(r, Twirl, replace: false, rows: 0);   // not Replace: adds
        Assert.Equal(2, r.Snap.Queue[0].Cue!.Changes.Count);
    }

    [Fact] // [AC-cue-all-dances-11][EDGE-cue-all-dances-51]
    public void PickDance_PicklesDances_IdleWithNonOverlappingPathsSurvives()
    {
        using var r = Rig(start: false);
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Pickles", Roles = [new CueRoleData { GroupName = "Idle", Role = CueRole.Dance }] });
        r.Start();
        r.Add("a");
        r.Update(3);
        var idle = new CueChange("Pickles", "Idle", new[] { "B" });
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 0) }, new CueEdit.Set(idle)));
        r.Update();
        Pick(r, new CueChange("Pickles", "Dances", new[] { "PA: Run It Down" }), rows: 0);
        Assert.Contains(idle, r.Snap.Queue[0].Cue!.Changes);
        Want(r);
        Pick(r, Wave, rows: 0);
        Assert.Contains(idle, r.Snap.Queue[0].Cue!.Changes);   // Idle's files don't overlap the dance
        Assert.DoesNotContain(r.Snap.Queue[0].Cue!.Changes, c => c.Group == "Dances");
    }

    [Fact] // [AC-cue-all-dances-2][EDGE-cue-all-dances-32]
    public void PickDance_CatalogDance_PostsToAllIds_NoUseWhenRefused()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Wave, rows: new[] { 0, 1 });
        Has(r, 0, Wave);
        Has(r, 1, Wave);
        Assert.Single(r.Config.RecentDances);
        Pick(r, new CueChange("Solo", "Dance", new[] { "Gone" }), rows: 0);
        Assert.Equal(string.Format(Strings.Cue.DanceGoneFmt, "Solo Dances by Ann"), r.Snap.EditMessage);
        Assert.Single(r.Config.RecentDances);
    }

    [Fact] // [AC-cue-all-dances-3][EDGE-cue-all-dances-17]
    public void PickDance_AutoCap32_RefusedWithQueueMessage_HandCapFullStillAllowsPanelPicks()
    {
        using var r = Rig();
        Want(r);
        for (int i = 0; i < Configuration.MaxCueMods; i++) r.Config.CueMods.Add(new CueModData { ModDirectory = "hand" + i });
        Pick(r, Wave, rows: 0);
        Has(r, 0, Wave);   // the hand cap doesn't count panel mods
        for (int i = 0; i < Configuration.MaxAutoCueMods - 1; i++) r.Config.CueMods.Add(new CueModData { ModDirectory = "auto" + i, AutoTicked = true });
        Pick(r, Hop, rows: 1);
        var msg = string.Format(Strings.Cue.DanceModCapFmt, Configuration.MaxAutoCueMods);
        Assert.Equal(msg, r.Snap.EditMessage);
        Assert.DoesNotContain("Settings", msg);
        Assert.Null(r.Snap.Queue[1].Cue);
        Assert.Null(Mod(r, "Other"));
        Pick(r, Twirl, rows: 1);   // a mod already in the catalog: always allowed
        Has(r, 1, Twirl);
    }

    [Fact] // [EDGE-cue-all-dances-15]
    public void PendingPick_ModGoneOnCoveringRead_DroppedWithMessage_PanelModPruned()
    {
        using var r = Rig();
        r.Pen.List!.Remove("Solo");
        Pick(r, Wave, rows: 0);
        r.Update(4);
        Assert.Null(r.Snap.Queue[0].Cue);
        Assert.Equal(string.Format(Strings.Cue.DanceGoneFmt, "Solo"), r.Snap.EditMessage);
        Assert.Null(Mod(r, "Solo"));
        Assert.Empty(r.Config.RecentDances);
    }

    [Fact] // [EDGE-cue-all-dances-16]
    public void PendingPick_TargetsRemoved_NoEditNoUse_ThenPruned()
    {
        using var r = Rig();
        var id = Id(r, 0);
        r.Controller.Post(new Edit.PickDance(new[] { id }, Wave, true));
        r.Controller.Post(new Edit.RemoveEntry(id));
        r.Update(4);
        Assert.Single(r.Snap.Queue);
        Assert.Null(r.Snap.Queue[0].Cue);
        Assert.Empty(r.Config.RecentDances);
        Assert.Null(Mod(r, "Solo"));
    }

    public static TheoryData<string> LaterDanceEdits => new() { "pick", "toggle", "clearRole", "clearAll", "replace" };

    [Theory] // [EDGE-cue-all-dances-29]
    [MemberData(nameof(LaterDanceEdits))]
    public void PendingPick_LaterDanceEditOnSameSong_Supersedes(string kind)
    {
        using var r = Rig(start: false);
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Pickles" });
        r.Start();
        r.Add("a", "b");
        r.Update(3);
        var id = Id(r, 0);
        var run = new CueChange("Pickles", "Dances", new[] { "PA: Run It Down" });
        r.Controller.Post(new Edit.PickDance(new[] { id }, Wave, true));
        r.Controller.Post(kind switch
        {
            "pick" => new Edit.PickDance(new[] { id }, run, true),
            "toggle" => new Edit.ToggleDance(new[] { (id, run) }, null),
            "clearRole" => new Edit.EditCue(new[] { id }, new CueEdit.ClearRole(CueRole.Dance)),
            "clearAll" => new Edit.EditCue(new[] { id }, new CueEdit.ClearAll()),
            _ => new Edit.EditCue(new[] { id }, new CueEdit.Replace(new Cue(new[] { run }))),
        });
        r.Update(5);
        Assert.DoesNotContain(r.Snap.Queue[0].Cue?.Changes ?? [], c => c.Mod == "Solo");
        Assert.Null(Mod(r, "Solo"));
    }

    [Fact] // [EDGE-cue-all-dances-29]
    public void PendingPick_EditOnOtherSong_DoesNotSupersede_LoadQueueClearsAll()
    {
        using var r = Rig();
        r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, Wave, true));
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 1) }, new CueEdit.ClearAll()));
        r.Update(5);
        Has(r, 0, Wave);

        using var l = Rig();
        l.Controller.Post(new Edit.SaveQueueAs("plain", false));
        l.Update();
        l.Controller.Post(new Edit.PickDance(new[] { Id(l, 0) }, Wave, true));
        l.Controller.Post(new Edit.LoadQueue("plain"));
        l.Update(5);
        Assert.All(l.Snap.Queue, q => Assert.Null(q.Cue));
        Assert.Null(Mod(l, "Solo"));
    }

    [Fact] // [EDGE-cue-all-dances-50]
    public void PendingPick_VfxEdit_DanceChangesSame_NotSuperseded()
    {
        using var r = Rig(start: false);
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Pickles" });
        r.Start();
        r.Add("a");
        r.Update(3);
        var id = Id(r, 0);
        r.Controller.Post(new Edit.PickDance(new[] { id }, Wave, true));
        r.Controller.Post(new Edit.EditCue(new[] { id }, new CueEdit.Set(new CueChange("Pickles", "Snow", new[] { "Light" }))));
        r.Update(5);
        Assert.Contains(Wave, r.Snap.Queue[0].Cue!.Changes);
    }

    [Fact] // [EDGE-cue-all-dances-30]
    public void PendingPick_FaultedScanRetries_ThenResolves()
    {
        using var r = Rig();
        r.FailNextScan = true;
        Pick(r, Wave, rows: 0);
        r.Update(3);
        Assert.Null(r.Snap.Queue[0].Cue);
        Assert.True(Mod(r, "Solo")!.AutoTicked);   // held while it waits
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 2);
        Has(r, 0, Wave);
    }

    [Fact] // [EDGE-cue-all-dances-26][EDGE-cue-all-dances-43]
    public void PendingPick_NotPersisted_StartupPrunesUnheldPanelMod()
    {
        var config = new Configuration();
        config.CueMods.Add(new CueModData { ModDirectory = "Solo", AutoTicked = true });
        config.CueMods.Add(new CueModData { ModDirectory = "Pickles" });
        using var r = new ControllerRig(config);
        r.Build();
        Assert.Equal(new[] { "Pickles" }, r.Config.CueMods.Select(m => m.ModDirectory));
    }

    [Fact] // [EDGE-cue-all-dances-39]
    public void PendingPick_HoldsPanelMod_UntilResolvedOrDropped()
    {
        using var r = Rig();
        r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, Wave, true));
        r.Controller.Post(new Edit.MoveEntry(Id(r, 1), -1));   // a queue change: prune runs, the pick holds Solo
        r.Update();
        Assert.NotNull(Mod(r, "Solo"));
    }

    public static TheoryData<string> LastUses => new() { "clearRole", "clearOne", "clearAll", "paste", "remove", "clearQueue", "load" };

    [Theory] // [AC-cue-all-dances-12][EDGE-cue-all-dances-37]
    [MemberData(nameof(LastUses))]
    public void PanelMod_PrunedWhenLastQueueReferenceGone_WhileStopped(string kind)
    {
        using var r = Rig();
        r.Controller.Post(new Edit.SaveQueueAs("plain", false));
        r.Update();
        Want(r);
        Pick(r, Wave, rows: 0);
        Assert.NotNull(Mod(r, "Solo"));
        var id = Id(r, 0);
        r.Controller.Post(kind switch
        {
            "clearRole" => new Edit.EditCue(new[] { id }, new CueEdit.ClearRole(CueRole.Dance)),
            "clearOne" => new Edit.EditCue(new[] { id }, new CueEdit.Clear("Solo", "Dance")),
            "clearAll" => new Edit.EditCue(new[] { id }, new CueEdit.ClearAll()),
            "paste" => new Edit.EditCue(new[] { id }, new CueEdit.Replace(Cue.Empty)),
            "remove" => new Edit.RemoveEntry(id),
            "clearQueue" => new Edit.ClearQueue(),
            _ => new Edit.LoadQueue("plain"),
        });
        r.Update(2);
        Assert.Null(Mod(r, "Solo"));
        Assert.Single(r.Config.RecentDances);   // recently used survives
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-38]
    public void SavedQueue_DoesNotHold_LoadAndAppendAdoptDanceMods_OverCapMessage()
    {
        using var r = Rig(start: false);
        ManyDanceMods(r, Configuration.MaxAutoCueMods);
        r.Start();
        r.Add("a", "b");
        r.Update();
        Want(r);
        Pick(r, Wave, rows: 0);
        r.Controller.Post(new Edit.SaveQueueAs("set", false));
        r.Controller.Post(new Edit.ClearQueue());
        r.Update(2);
        Assert.Null(Mod(r, "Solo"));   // the saved queue doesn't hold it
        r.Controller.Post(new Edit.LoadQueue("set"));
        r.Update(2);
        Assert.True(Mod(r, "Solo")!.AutoTicked);   // adopted back
        Has(r, 0, Wave);

        r.Controller.Post(new Edit.ClearQueue());
        r.Update(2);
        r.Add("a");
        r.Update();
        for (int i = 0; i < Configuration.MaxAutoCueMods; i++)   // the queue really holds 32 panel-added mods
        {
            r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, new CueChange("D" + i, "Dance", new[] { "A" + i }), false));
            r.Update();
        }
        r.Controller.Post(new Edit.AppendQueue("set"));
        r.Update();
        Assert.Equal(string.Format(Strings.Cue.LoadDanceCapFmt, 1), r.Snap.EditMessage);
        Assert.Null(Mod(r, "Solo"));
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-44][EDGE-cue-all-dances-45]
    public void LiveMod_LaterConflictingPickTurnsItsGroupOff()
    {
        using var r = Rig();
        r.Add("c");
        r.Update();
        Want(r);
        Pick(r, Hop, rows: 0);   // Other's Moves has an Off
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        r.Controller.Post(new Edit.RemoveEntry(Id(r, 0)));
        r.Update(2);
        Assert.NotNull(Mod(r, "Other"));   // live: held by what Cue-cumber wrote
        Pick(r, Twirl, rows: 1);           // the same dance files, later in the set
        r.Pen.OptionWrites.Clear();
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Contains(r.Pen.OptionWrites, w => w.Mod == "Other" && w.Groups.TryGetValue("Moves", out var o) && o!.SequenceEqual(new[] { "Off" }));
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-44][EDGE-cue-all-dances-45]
    public void LiveMod_PlayedSongRemovedMidSet_StaysInCatalog_PrunedWhenBaselineDrops()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Twirl, rows: 0);
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Contains(r.Pen.OptionWrites, w => w.Mod == "Solo");
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        r.Controller.Post(new Edit.RemoveEntry(Id(r, 0)));   // the played song that used Solo
        r.Update(2);
        Assert.NotNull(Mod(r, "Solo"));   // its dance is still on: Cue-cumber wrote it
        Assert.NotNull(r.Snap.Cues.Catalog.Mod("Solo"));
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Null(Mod(r, "Solo"));   // put back on Stop: nothing holds it
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-40]
    public void HandTickInSettings_PromotesPanelMod_NeverPruned_FullRolesAndSavedOverrides()
    {
        using var r = Rig(start: false);
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl")), Group("Sparkle", Off(), VfxOption("On")));
        r.Start();
        r.Add("a");
        r.Update();
        Want(r);
        Pick(r, Wave, rows: 0);
        Mod(r, "Solo")!.Roles.Add(new CueRoleData { GroupName = "Sparkle", Role = CueRole.LeaveAlone });   // an override kept while panel-added
        Assert.Equal(CueRole.LeaveAlone, r.Snap.Cues.Catalog.Find("Solo", "Sparkle")!.Role);
        r.Controller.Post(new Edit.SetCueMods(new[] { "Solo" }));
        r.Update();
        Assert.False(Mod(r, "Solo")!.AutoTicked);
        Assert.Equal(CueRole.Dance, r.Snap.Cues.Catalog.Find("Solo", "Dance")!.Role);
        Assert.Equal(CueRole.LeaveAlone, r.Snap.Cues.Catalog.Find("Solo", "Sparkle")!.Role);   // the saved override applies now
        r.Controller.Post(new Edit.SetCueRole("Solo", "Sparkle", null));
        r.Update();
        Assert.Equal(CueRole.Vfx, r.Snap.Cues.Catalog.Find("Solo", "Sparkle")!.Role);   // full roles: its VFX too
        r.Controller.Post(new Edit.ClearQueue());
        r.Update(2);
        Assert.NotNull(Mod(r, "Solo"));
        Assert.Contains(r.Snap.Cues.Choices, c => c.Directory == "Solo" && c.Ticked);
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-46]
    public void HandUntick_DanceReferenced_DemotedToPanelAdded_UnreferencedRemoved()
    {
        using var r = Rig();
        Want(r);
        r.Controller.Post(new Edit.SetCueMods(new[] { "Solo", "Other" }));
        r.Update();
        Pick(r, Wave, rows: 0);
        r.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.Update();
        Assert.True(Mod(r, "Solo")!.AutoTicked);
        Assert.Null(Mod(r, "Other"));
        Has(r, 0, Wave);
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-46]
    public void HandUntick_BeforeIndexIsWanted_DanceKept_ByCatalogRole()
    {
        using var r = Rig(start: false);
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Solo" });
        r.Start();
        r.Add("a");
        r.Update(3);
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 0) }, new CueEdit.Set(Twirl)));
        r.Update();
        Assert.Equal(DanceIndexState.NotWanted, r.Snap.Cues.IndexState);
        r.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.Update();
        Assert.True(Mod(r, "Solo")!.AutoTicked);   // the catalog knew Twirl is a dance
        Assert.NotNull(r.Snap.Cues.Catalog.Mod("Solo"));
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-46]
    public void HandUntick_VfxOnlyReferenced_Removed_AutoCapFull_Removed()
    {
        using var r = Rig(start: false);
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl")), Group("Sparkle", Off(), VfxOption("On")));
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Solo" });
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Other" });
        r.Start();
        r.Add("a", "b");
        r.Update(3);
        Want(r);
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 0) }, new CueEdit.Set(new CueChange("Solo", "Sparkle", new[] { "On" }))));
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 1) }, new CueEdit.Set(Hop)));
        r.Update();
        for (int i = 0; i < Configuration.MaxAutoCueMods; i++) r.Config.CueMods.Add(new CueModData { ModDirectory = "auto" + i, AutoTicked = true });
        r.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.Update();
        Assert.Null(Mod(r, "Solo"));    // only its VFX was used: removed as before
        Assert.Null(Mod(r, "Other"));   // used for a dance, but no room among the panel-added mods
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-46]
    public void HandUntick_DanceOnlyByOverride_Removed()
    {
        using var r = Rig(start: false);
        r.Mods.V4("Poses", "Pose pack", Group("Sits", PlainOption("Sit A"), PlainOption("Sit B")));
        r.Pen.List!["Poses"] = "Pose pack";
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Poses", Roles = [new CueRoleData { GroupName = "Sits", Role = CueRole.Dance }] });
        r.Start();
        r.Add("a");
        r.Update(3);
        Want(r);
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 0) }, new CueEdit.Set(new CueChange("Poses", "Sits", new[] { "Sit B" }))));
        r.Update();
        Assert.Equal(CueRole.Dance, r.Snap.Cues.Catalog.Find("Poses", "Sits")!.Role);
        r.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.Update();
        Assert.Null(Mod(r, "Poses"));   // as a panel mod it would be left alone: removed as before
    }

    [Fact] // [AC-cue-all-dances-3][EDGE-cue-all-dances-17]
    public void PickDance_CapRefusal_LeavesWaitingPickOnSameSong()
    {
        using var r = Rig();
        Pick(r, Wave, rows: 1);   // waits for Solo's read
        Assert.Null(r.Snap.Queue[1].Cue);
        for (int i = 0; i < Configuration.MaxAutoCueMods; i++) r.Config.CueMods.Add(new CueModData { ModDirectory = "auto" + i, AutoTicked = true });
        Pick(r, Hop, rows: 1);   // a 33rd mod: refused, and nothing changes
        Assert.Equal(string.Format(Strings.Cue.DanceModCapFmt, Configuration.MaxAutoCueMods), r.Snap.EditMessage);
        r.Update(3);
        Has(r, 1, Wave);   // the waiting pick still resolved
    }

    [Fact] // [EDGE-cue-all-dances-41]
    public void SetCueModsFromSettings_KeepsPanelEntries_HandCapCountsHandOnly()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Wave, rows: 0);
        var hand = Enumerable.Range(0, Configuration.MaxCueMods).Select(i => "m" + i).ToList();
        r.Controller.Post(new Edit.SetCueMods(hand));
        r.Update();
        Assert.Null(r.Snap.EditMessage);
        Assert.True(Mod(r, "Solo")!.AutoTicked);
        Assert.Equal(Configuration.MaxCueMods + 1, r.Config.CueMods.Count);
    }

    [Fact] // [AC-cue-all-dances-13][EDGE-cue-all-dances-42][EDGE-cue-all-dances-49]
    public void SettingsChoices_PanelModNotTicked_VfxTabHasNoPanelModGroups_NoticeCountsHandOnly()
    {
        using var r = Rig(start: false);
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl")), Group("Sparkle", Off(), VfxOption("On")));
        r.Start();
        r.Add("a");
        r.Update();
        Want(r);
        Pick(r, Wave, rows: 0);
        Assert.True(r.Snap.ShowCueNotice);
        Assert.DoesNotContain(r.Snap.Cues.Choices, c => c.Directory == "Solo" && c.Ticked);
        Assert.Empty(r.Snap.Cues.Catalog.VfxGroups);
        Assert.Equal(CueRole.LeaveAlone, r.Snap.Cues.Catalog.Find("Solo", "Sparkle")!.Role);
    }

    [Fact] // [EDGE-cue-all-dances-47]
    public void ReadMemo_PickAThenBThenA_SetsASameFrame_NoNewScan_EventForADropsMemo()
    {
        using var r = Rig();   // the index is never wanted: only the memo knows Solo's read
        Pick(r, Wave, rows: 0);
        r.Update(3);
        Has(r, 0, Wave);
        Pick(r, Hop, rows: 0);
        r.Update(3);
        Has(r, 0, Hop);
        Assert.Null(Mod(r, "Solo"));
        int scans = r.Scans;
        Pick(r, Twirl, rows: 0);
        Has(r, 0, Twirl);   // same frame, from the memo
        Assert.Equal(scans, r.Scans);   // no new scan
        Pick(r, Hop, rows: 0);
        r.Update();
        Assert.Null(Mod(r, "Solo"));
        r.Pen.EditedMods.Add("Solo");   // Solo changed on disk: its memo goes
        r.Update();
        Pick(r, Twirl, rows: 0);
        Assert.Equal(string.Format(Strings.Cue.AddingDanceModFmt, "Solo"), r.Snap.EditMessage);
    }

    [Fact] // [EDGE-cue-all-dances-47]
    public void ReadMemo_FullRescanBeforeIndexWanted_DropsMemo()
    {
        using var r = Rig();
        Pick(r, Wave, rows: 0);
        r.Update(3);
        Pick(r, Hop, rows: 0);
        r.Update(3);
        Assert.Null(Mod(r, "Solo"));   // only the memo knows Solo now
        r.Controller.Post(new Edit.Rescan(true));
        r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, Twirl, true));
        r.Update();
        Assert.Equal(string.Format(Strings.Cue.AddingDanceModFmt, "Solo"), r.Snap.EditMessage);   // not from the memo
        Has(r, 0, Hop);
    }

    [Fact] // [EDGE-cue-all-dances-31]
    public void FailedIndexPass_RefreshButtonRetriesAtOnce()
    {
        int runs = 0;
        using var r = Rig(start: false);
        r.DanceIndex = new DanceIndexStore(r.Log, null, f => ++runs == 2 ? Task.FromException<DanceIndexPass?>(new IOException("disk")) : Task.FromResult(f()));
        r.Start();
        r.Controller.Post(new Edit.WantDanceIndex());
        r.Update(3);
        Assert.Equal(DanceIndexState.Looking, r.Snap.Cues.IndexState);
        r.Controller.Post(new Edit.RescanDances());
        r.Update(2);
        Assert.Equal(3, runs);
        Assert.Equal(DanceIndexState.Ready, r.Snap.Cues.IndexState);
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-46]
    public void HandUntick_ModNotRead_IndexListsItsDance_Demoted()
    {
        using var r = Rig(start: false);
        r.Pen.List!.Remove("Solo");   // no scan reads it, so it isn't in the catalog
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Solo" });
        // The saved list still has Solo; the stamp pass after it is held, so the index keeps listing it.
        var saved = new DanceIndexStoreTests.MemoryFile { Saved = new DanceIndex(r.Mods.Root, new[] { DanceIndexFileTests.Mod("Solo", ("Dance", new[] { "Wave", "Twirl" })) }) };
        int runs = 0;
        r.DanceIndex = new DanceIndexStore(r.Log, saved, f => ++runs == 1 ? Task.FromResult(f()) : new TaskCompletionSource<DanceIndexPass?>().Task);
        r.Start();
        r.Add("a");
        r.Update(3);
        Want(r);
        Assert.Contains("Solo", r.Snap.Cues.Installed.Select(m => m.Directory));
        Assert.Null(r.Snap.Cues.Catalog.Mod("Solo"));
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 0) }, new CueEdit.Set(Twirl)));
        r.Update();
        r.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.Update();
        Assert.True(Mod(r, "Solo")!.AutoTicked);   // no read: the index's dance group keeps it
    }

    [Fact] // [AC-cue-all-dances-12][EDGE-cue-all-dances-46]
    public void HandUntick_GuessedDanceOverriddenAway_RemovedEvenWithIndexReady()
    {
        using var r = Rig(start: false);
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Solo", Roles = [new CueRoleData { GroupName = "Dance", Role = CueRole.Vfx }] });
        r.Start();
        r.Add("a");
        r.Update(3);
        Want(r);
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 0) }, new CueEdit.Set(Twirl)));
        r.Update();
        Assert.True(r.Snap.Cues.Installed.Any(m => m.Directory == "Solo"));   // the index lists the group by its guess
        r.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.Update();
        Assert.Null(Mod(r, "Solo"));   // the DJ took it out of Dance: not kept as a panel mod
    }

    [Fact] // [EDGE-cue-all-dances-48]
    public void Prune_NothingToRemove_AcrossQueueMove_NoSave()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Wave, rows: 0);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        var mods = r.Config.CueMods.ToList();
        var view = r.Snap.Cues.Version;
        var current = r.Config.CurrentQueue;
        r.Controller.Post(new Edit.MoveEntry(Id(r, 1), -1));
        r.Update();
        Assert.Equal(mods, r.Config.CueMods);
        Assert.Equal(view, r.Snap.Cues.Version);
        // Only the queue's own change is saved: a second move back with nothing pruned writes once, as without panel mods.
        int saves = r.Saves;
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.Equal(saves + 1, r.Saves);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.Equal(saves + 1, r.Saves);
    }

    [Fact] // [EDGE-cue-all-dances-45]
    public void Prune_ScansReferencesOnlyOnQueueChangePendingSettleStopOrStartup()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Wave, rows: 0);
        int checks = r.Controller.PruneChecks;
        r.Wait(10);   // idle frames
        Assert.Equal(checks, r.Controller.PruneChecks);
        r.Controller.Post(new Edit.MoveEntry(Id(r, 1), -1));
        r.Update();
        Assert.Equal(checks + 1, r.Controller.PruneChecks);
    }

    [Fact] // [EDGE-cue-all-dances-30]
    public void PendingPick_CancelledScan_RearmsScan()
    {
        using var r = Rig();
        r.CancelNextScan = true;
        int scans = r.Scans;
        Pick(r, Wave, rows: 0);
        r.Update(2);   // the scan that would read Solo ends cancelled
        Assert.Null(r.Snap.Queue[0].Cue);
        r.Update(3);
        Assert.True(r.Scans >= scans + 2);   // another one was queued for the waiting pick
        Has(r, 0, Wave);
    }

    [Fact] // [EDGE-cue-all-dances-32]
    public void PickDance_EditCueCapRefusal_ReturnedAndNoUseRecorded()
    {
        using var r = Rig();
        Want(r);
        var full = new Cue(Enumerable.Range(0, Configuration.MaxCueChanges).Select(i => new CueChange("f" + i, "g", new[] { "o" })));
        r.Controller.Post(new Edit.EditCue(new[] { Id(r, 0) }, new CueEdit.Replace(full)));
        r.Update();
        Assert.Equal(Configuration.MaxCueChanges, r.Snap.Queue[0].Cue!.Changes.Count);
        Pick(r, Twirl, rows: 0);
        Assert.Equal(string.Format(Strings.Cue.TooManyChangesFmt, Configuration.MaxCueChanges), r.Snap.EditMessage);
        Assert.Empty(r.Config.RecentDances);
    }

    [Fact] // [EDGE-cue-all-dances-38]
    public void Load_BeforeIndexReady_AdoptsWhenIndexPublishes_SwitchBeforeThenSkipsAsModMissing()
    {
        var config = new Configuration();
        config.SavedQueues.Add(new SavedQueue
        {
            Name = "set",
            Items = [new QueueItemData { ModDirectory = "Muzik", GroupName = "Love", OptionName = "a",
                                         Cue = [new CueItemData { ModDirectory = "Solo", GroupName = "Dance", Options = ["Twirl"] }] }],
        });
        using var r = new ControllerRig(config);
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl")));
        r.Pen.List!["Solo"] = "Solo Dances by Ann";
        var gate = new List<TaskCompletionSource<DanceIndexPass?>>();
        r.DanceIndex = new DanceIndexStore(r.Log, null, f =>
        {
            var t = new TaskCompletionSource<DanceIndexPass?>();
            gate.Add(t);
            return t.Task.ContinueWith(_ => f(), TaskScheduler.Default);
        });
        r.Start();
        r.Controller.Post(new Edit.LoadQueue("set"));
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Null(Mod(r, "Solo"));   // the index isn't ready: nothing adopted yet
        Assert.DoesNotContain(r.Pen.OptionWrites, w => w.Mod == "Solo");   // the switch skipped it (mod missing)
        // Release each pass (the saved list, then the stamp pass) and wait for it, not for a fixed time: the full suite is slow.
        for (int i = 0; i < 10 && Mod(r, "Solo") == null; i++)
        {
            foreach (var g in gate.ToList()) g.TrySetResult(null);
            r.DanceIndex!.Running?.Wait(TimeSpan.FromSeconds(10));
            r.Update();
        }
        Assert.True(Mod(r, "Solo")!.AutoTicked);   // adopted once the index published
    }

    [Fact] // [AC-cue-all-dances-5][EDGE-cue-all-dances-34]
    public void ModMovedEditedOrModsChanged_IndexFollows()
    {
        using var r = Rig();
        Want(r);
        // Edited: the named mod is read again whatever its stamp.
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl"), DanceOption("Spin")));
        r.Pen.EditedMods.Add("Solo");
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(3, r.Snap.Cues.Installed.Single(m => m.Directory == "Solo").Groups[0].Options.Count);
        // Moved: the new folder is listed, the old one gone.
        Directory.Move(Path.Combine(r.Mods.Root, "Other"), Path.Combine(r.Mods.Root, "Other2"));
        r.Pen.List!.Remove("Other");
        r.Pen.List["Other2"] = "Other Moves";
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Moved, "Other", "Other2"));
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Contains("Other2", r.Snap.Cues.Installed.Select(m => m.Directory));
        Assert.DoesNotContain("Other", r.Snap.Cues.Installed.Select(m => m.Directory));
        // ModsChanged: a stamp check finds a mod that changed without an event.
        r.Mods.V4("Pickles", "DJ Pickles Base Mod Pack", Group("Dances", DanceOption("Only A"), DanceOption("Only B")));
        File.SetLastWriteTimeUtc(Path.Combine(r.Mods.Root, "Pickles", "meta.json"), DateTime.UtcNow.AddMinutes(5));
        r.Pen.PendingEvents |= PenumbraEvents.ModsChanged;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 1);
        Assert.Contains("Only A", r.Snap.Cues.Installed.Single(m => m.Directory == "Pickles").Groups.SelectMany(g => g.Options));
    }

    [Fact] // [EDGE-cue-all-dances-7]
    public void ModEventDuringRunningPass_DoesNotCancelIt_ForceDoes()
    {
        using var r = Rig(start: false);
        var gates = new List<TaskCompletionSource<bool>>();
        r.DanceIndex = new DanceIndexStore(r.Log, null, f =>
        {
            var t = new TaskCompletionSource<bool>();
            gates.Add(t);
            return t.Task.ContinueWith(_ => f(), TaskScheduler.Default);
        });
        r.Start();
        void Release(int i)
        {
            gates[i].TrySetResult(true);
            r.DanceIndex!.Running?.Wait(TimeSpan.FromSeconds(5));
            r.Update();
        }
        r.Controller.Post(new Edit.WantDanceIndex());
        r.Update(2);
        Release(0);   // the saved list (none); the stamp pass starts
        Assert.Equal(2, gates.Count);
        r.Pen.EditedMods.Add("Solo");
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);   // due while the pass runs
        Release(1);
        Assert.NotEmpty(r.Snap.Cues.Installed);   // it finished and published (a cancelled pass never does)
        Assert.Equal(3, gates.Count);   // then the event's re-read
        Release(2);

        // The refresh button cancels a running pass: it never publishes, and a forced pass follows.
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl"), DanceOption("Spin")));
        r.Pen.EditedMods.Add("Other");
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(4, gates.Count);
        r.Controller.Post(new Edit.RescanDances());
        r.Update();   // drained: forced
        r.Update();   // the forced request cancels the running pass
        Release(3);   // cancelled: the change it read isn't shown
        Assert.Equal(2, r.Snap.Cues.Installed.Single(m => m.Directory == "Solo").Groups[0].Options.Count);
        Assert.Equal(5, gates.Count);
        Release(4);   // the forced pass reads every mod, Solo's new option too
        Assert.Equal(3, r.Snap.Cues.Installed.Single(m => m.Directory == "Solo").Groups[0].Options.Count);
    }

    [Fact] // [EDGE-cue-all-dances-31]
    public void FailedIndexPass_RetriedAfterInterval()
    {
        int runs = 0;
        using var r = Rig(start: false);
        r.DanceIndex = new DanceIndexStore(r.Log, null, f => ++runs == 2 ? Task.FromException<DanceIndexPass?>(new IOException("disk")) : Task.FromResult(f()));
        r.Start();
        r.Controller.Post(new Edit.WantDanceIndex());
        r.Update(3);
        Assert.Equal(2, runs);   // the saved list, then the stamp pass, which failed
        Assert.Equal(DanceIndexState.Looking, r.Snap.Cues.IndexState);
        r.Update(5);
        Assert.Equal(2, runs);   // not every frame
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        Assert.Equal(DanceIndexState.Ready, r.Snap.Cues.IndexState);
        Assert.NotEmpty(r.Snap.Cues.Installed);
    }

    [Fact] // [AC-cue-all-dances-7][EDGE-cue-all-dances-20]
    public void Uses_RecordedAfterSuccess_MoveToFront_CappedAt50()
    {
        using var r = Rig();
        Want(r);
        Pick(r, Wave, rows: 0);
        Pick(r, Twirl, rows: 0);
        Pick(r, Wave, rows: 0);
        Assert.Equal(new[] { "Wave", "Twirl" }, r.Config.RecentDances.Select(d => d.OptionName));
        r.Config.RecentDances.AddRange(Enumerable.Range(0, 60).Select(i => new RecentDanceData { ModDirectory = "x", GroupName = "g", OptionName = "o" + i }));
        Pick(r, Twirl, rows: 0);
        Assert.Equal(Configuration.MaxRecentDances, r.Config.RecentDances.Count);
        Assert.Equal("Twirl", r.Config.RecentDances[0].OptionName);
    }

    [Fact] // [EDGE-cue-all-dances-18]
    public void ToggleDance_TickOnRecordsUseAfterSuccess_TickOffDoesNot()
    {
        using var r = Rig(start: false);
        CueModCatalogTests.WriteMixed(r.Mods);
        r.Pen.List!["Mixed"] = "other dj mod";
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Mixed" });
        r.Start();
        r.Add("a");
        r.Update(3);
        var id = Id(r, 0);
        var on = new CueChange("Mixed", "Dance Animations", new[] { "Spin" });
        r.Controller.Post(new Edit.ToggleDance(new[] { (id, on) }, new DanceKey("Mixed", "Dance Animations", "Spin")));
        r.Update();
        Has(r, 0, on);
        Assert.Single(r.Config.RecentDances);
        r.Controller.Post(new Edit.ToggleDance(new[] { (id, on with { Options = Array.Empty<string>() }) }, null));
        r.Update();
        Assert.Single(r.Config.RecentDances);
    }

    [Fact] // [AC-cue-all-dances-9][EDGE-cue-all-dances-28]
    public void IndexPassPicksAdoptionAndPrunes_MakeNoPenumbraWrites()
    {
        using var r = Rig();
        int before = r.Pen.Calls.Count(IsWrite);
        Want(r);
        Pick(r, Wave, rows: 0);
        r.Controller.Post(new Edit.SaveQueueAs("s", false));
        r.Controller.Post(new Edit.ClearQueue());
        r.Update(2);
        r.Controller.Post(new Edit.LoadQueue("s"));
        r.Update(3);
        Assert.Equal(before, r.Pen.Calls.Count(IsWrite));

        static bool IsWrite(string c) => c.StartsWith("Set") || c.StartsWith("Enable") || c.StartsWith("Remove");
    }

    // ------------------------------------------------------------------ from adversarial QA

    private static void ManyDanceMods(ControllerRig r, int n)
    {
        for (int i = 0; i < n; i++)
        {
            r.Mods.V4("D" + i, "Dance Mod " + i, Group("Dance", Off(), DanceOption("A" + i, $"chara/x/a{i}.pap"), DanceOption("B" + i, $"chara/x/b{i}.pap")));
            r.Pen.List!["D" + i] = "Dance Mod " + i;
        }
    }

    [Fact] // [AC-cue-all-dances-12][AC-cue-all-dances-3] QA regression: Load over a queue full of panel-added mods
    public void Load_OverQueueFullOfPanelMods_ReplacedQueuesModsDontTakeTheRoom()
    {
        using var r = Rig(start: false);
        ManyDanceMods(r, 40);
        r.Start();
        r.Add("a", "b");
        r.Update();
        Want(r);
        for (int i = 32; i < 40; i++)
        {
            r.Controller.Post(new Edit.PickDance(new[] { Id(r, 1) }, new CueChange("D" + i, "Dance", new[] { "A" + i }), false));
            r.Update();
        }
        r.Controller.Post(new Edit.SaveQueueAs("B", false));
        r.Controller.Post(new Edit.ClearQueue());
        r.Update(2);
        r.Add("a");
        r.Update();
        for (int i = 0; i < 32; i++)
        {
            r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, new CueChange("D" + i, "Dance", new[] { "A" + i }), false));
            r.Update();
        }
        Assert.Equal(Configuration.MaxAutoCueMods, r.Config.CueMods.Count(m => m.AutoTicked));
        r.Controller.Post(new Edit.LoadQueue("B"));
        r.Update(3);
        Assert.Equal(Enumerable.Range(32, 8).Select(i => "D" + i), r.Config.CueMods.Where(m => m.AutoTicked).Select(m => m.ModDirectory).Order(StringComparer.Ordinal));
        Assert.NotEqual(string.Format(Strings.Cue.LoadDanceCapFmt, 8), r.Snap.EditMessage);
    }

    [Fact] // [AC-cue-all-dances-5] QA regression: a mod edited after a full scan
    public void PickDance_ModEditedAfterFullScan_UsesIndexsNewRead()
    {
        using var r = Rig();
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        Want(r);
        r.Mods.V4("Solo", "Solo Dances by Ann", Group("Dance", DanceOption("Wave"), DanceOption("Twirl"), DanceOption("Floss", "chara/x/floss.pap")));
        r.Pen.EditedMods.Add("Solo");
        r.Update();
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 1);
        Assert.Contains("Floss", r.Snap.Cues.Installed.Single(m => m.Directory == "Solo").Groups[0].Options);
        var floss = new CueChange("Solo", "Dance", new[] { "Floss" });
        r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, floss, true));
        r.Update();
        Has(r, 0, floss);
    }

    [Fact] // [AC-cue-all-dances-12] QA regression: a refused pick
    public void PickDance_Refused_ModAddedForItIsDroppedAgain()
    {
        using var r = Rig();
        Want(r);
        r.Controller.Post(new Edit.PickDance(new[] { Id(r, 0) }, new CueChange("Other", "Moves", new[] { "Gone" }), true));
        r.Update();
        Assert.Equal(string.Format(Strings.Cue.DanceGoneFmt, "Other Moves"), r.Snap.EditMessage);
        r.Update(2);
        Assert.Null(Mod(r, "Other"));
    }
}
