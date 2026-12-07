using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>A controller over real mod files in a temp folder, scanned synchronously.</summary>
internal sealed class ControllerRig : IDisposable
{
    public readonly ModFixtures Mods = new();
    public readonly FakePenumbra Pen = new();
    public readonly FakeClock Clock = new();
    public readonly FakeGameState Game = new();
    public readonly FakeLog Log = new();
    public readonly FakeModWatcher Watcher = new();
    public readonly Configuration Config;
    public int Saves;
    public int Scans;
    public PlaybackController Controller = null!;

    public ControllerRig(Configuration? config = null)
    {
        Config = config ?? new Configuration();
        Pen.Root = Mods.Root;
        Mods.V4("Muzik", "Muzik Mod",
            Group("Love", Off(), SongOption("a (00:01:00)", "a.scd"), SongOption("b (00:01:00)", "b.scd"), SongOption("c (00:01:00)", "c.scd")));
        Mods.V4("Base", "Base Mod", Group("Dances", PlainOption("Dance")));
        Pen.List = new Dictionary<string, string> { ["Muzik"] = "Muzik Mod", ["Base"] = "Base Mod" };
        Pen.Mods["Muzik"] = new ModState(true, SongLibraryTests.Sel(("Love", "Off")));
    }

    public PlaybackController Build()
    {
        Controller = new PlaybackController(Pen, Clock, Game, Config, () => Saves++, Log, (root, list, only, ct) =>
        {
            Scans++;
            return Task.FromResult(SongModScanner.Scan(root, list, only, ct));
        }, watcher: Watcher);
        return Controller;
    }

    /// <summary>Frames until the scan has been applied.</summary>
    public void Start()
    {
        Build();
        Update();
        Update();
    }

    public void Update(int frames = 1)
    {
        for (int i = 0; i < frames; i++) Controller.OnFrameworkUpdate();
    }

    public void Wait(double seconds, double step = 0.25)
    {
        for (double t = 0; t < seconds - 1e-9; t += step)
        {
            Clock.Advance(Math.Min(step, seconds - t));
            Update();
        }
    }

    public SongKey Key(string option) => new("Muzik", "Love", option);

    public void Add(params string[] options) => Controller.Post(new Edit.AddToQueue(options.Select(Key).ToList()));

    public ControllerSnapshot Snap => Controller.Snapshot;

    public void Dispose() => Mods.Dispose();
}

public class PlaybackControllerTests
{
    [Fact] // [AC-playback-plugin-2][EDGE-playback-plugin-32][EDGE-playback-plugin-49]
    public void FirstUpdate_DoesInitialRefreshAndScan_AutoPicksSingleSongMod()
    {
        using var r = new ControllerRig();
        r.Build();
        Assert.Equal(0, r.Pen.Refreshes);
        Assert.Empty(r.Pen.Calls);
        r.Update(2);
        Assert.Equal(1, r.Scans);
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories);
        Assert.False(r.Config.SongModsChosen);
        Assert.Equal(3, r.Snap.Library.Songs.Count);
        Assert.True(r.Snap.LibraryLoaded);
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-5]
    public void UiEdits_And_PostedCommands_NoMutationOrIpcUntilUpdate()
    {
        using var r = new ControllerRig();
        r.Start();
        int calls = r.Pen.Calls.Count;
        r.Add("a (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        Assert.Equal(0, r.Controller.Queue.Count);
        Assert.Equal(calls, r.Pen.Calls.Count);
        r.Update();
        Assert.Equal(1, r.Controller.Queue.Count);
        Assert.Equal("a (00:01:00)", r.Pen.Selected("Muzik", "Love")); // edits drain before playback commands
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-34]
    public void QueueEdit_ConfigMirrorsQueue_SavedOnceGapPasses()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;
        r.Add("a (00:01:00)");
        r.Add("b (00:01:00)");
        r.Update();
        Assert.Equal(saves + 1, r.Saves);
        Assert.Equal(2, r.Config.CurrentQueue.Count);
        r.Update(3);
        Assert.Equal(saves + 1, r.Saves);
    }

    [Fact] // [EDGE-playback-plugin-34] no high-rate disk writes
    public void RapidEdits_SaveAtMostOncePerInterval_PendingFlushedLater()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Update();
        var id = r.Controller.Queue.Entries[0].EntryId;
        int saves = r.Saves;
        for (int i = 0; i < 600; i++) // ten seconds of dragging at 60 fps
        {
            r.Controller.Post(new Edit.MoveEntry(id, i % 2 == 0 ? +1 : -1));
            r.Clock.Advance(1.0 / 60);
            r.Update();
        }
        Assert.InRange(r.Saves - saves, 1, 3);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        Assert.Equal(r.Controller.Queue.ToData().Select(d => d.OptionName), r.Config.CurrentQueue.Select(d => d.OptionName));
        int settled = r.Saves;
        r.Wait(30);
        Assert.Equal(settled, r.Saves); // nothing written while idle or playing
    }

    [Fact] // [EDGE-playback-plugin-34]
    public void FlushConfig_WritesPendingChangeNow()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Update();
        r.Add("b (00:01:00)");
        r.Update();
        int saves = r.Saves;
        r.Controller.FlushConfig();
        Assert.Equal(saves + 1, r.Saves);
        r.Controller.FlushConfig();
        Assert.Equal(saves + 1, r.Saves);
    }

    [Fact] // no high-rate disk writes during playback
    public void Playback_WritesNothing()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;
        r.Controller.Post(new Cmd.Play());
        r.Wait(200);
        Assert.Equal(saves, r.Saves);
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-34]
    public void RestoredQueue_StartsIdle()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik"] };
        config.CurrentQueue.Add(new QueueItemData { ModDirectory = "Muzik", GroupName = "Love", OptionName = "b (00:01:00)" });
        using var r = new ControllerRig(config);
        r.Start();
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Single(r.Snap.Queue);
        Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("Set"));
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-28]
    public void LoadWhileSwitchingOrPlaying_RefusedByController_WithMessage_QueueUnchanged()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Edit.SaveQueueAs("Set", false));
        r.Update();
        r.Controller.Post(new Cmd.Play());
        r.Update();
        r.Add("b (00:01:00)");
        r.Controller.Post(new Edit.LoadQueue("Set"));
        r.Update();
        Assert.Equal("Stop first, or use Append.", r.Snap.EditMessage);
        Assert.Equal(2, r.Controller.Queue.Count);
        r.Controller.Post(new Edit.AppendQueue("Set"));
        r.Update();
        Assert.Equal(3, r.Controller.Queue.Count);
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-60]
    public void LoadThenPlay_SameFrameFromIdle_PlaysNewQueueFirstPlayable()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("c (00:01:00)");
        r.Controller.Post(new Edit.SaveQueueAs("Set", false));
        r.Update();
        r.Controller.Post(new Edit.ClearQueue());
        r.Add("a (00:01:00)");
        r.Update();
        r.Controller.Post(new Edit.LoadQueue("Set"));
        r.Controller.Post(new Cmd.Play());
        r.Update();
        Assert.Equal("c (00:01:00)", r.Pen.Selected("Muzik", "Love"));
    }

    [Fact] // [EDGE-playback-plugin-60]
    public void PlayThenLoad_SameFrameFromIdle_LoadDrainedFirst_PlayAppliesToNewQueue()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("c (00:01:00)");
        r.Controller.Post(new Edit.SaveQueueAs("Set", false));
        r.Controller.Post(new Edit.ClearQueue());
        r.Add("a (00:01:00)");
        r.Update();
        r.Controller.Post(new Cmd.Play());
        r.Controller.Post(new Edit.LoadQueue("Set"));
        r.Update();
        Assert.Equal("c (00:01:00)", r.Pen.Selected("Muzik", "Love"));
    }

    [Fact] // [EDGE-playback-plugin-60]
    public void PlayOldEntryIdAfterReplace_Message_NoIpc()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Edit.SaveQueueAs("Set", false));
        r.Update();
        var oldId = r.Controller.Queue.Entries[0].EntryId;
        r.Controller.Post(new Edit.LoadQueue("Set"));
        r.Update();
        int calls = r.Pen.Calls.Count;
        r.Controller.Post(new Cmd.Play(oldId));
        r.Update();
        Assert.Equal(calls, r.Pen.Calls.Count);
        Assert.Equal(Messages.EntryStale, r.Snap.Playback.Message);
    }

    [Fact] // [EDGE-playback-plugin-60]
    public void LoadAndPlay_SameFrameFromPlaying_LoadRefused_PlayUsesOldQueue()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("c (00:01:00)");
        r.Controller.Post(new Edit.SaveQueueAs("Set", false));
        r.Controller.Post(new Edit.ClearQueue());
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Update();
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Edit.LoadQueue("Set"));
        r.Controller.Post(new Cmd.Next());
        r.Update();
        Assert.Equal("b (00:01:00)", r.Pen.Selected("Muzik", "Love"));
        Assert.Equal(2, r.Controller.Queue.Count);
    }

    [Fact] // [AC-playback-plugin-1][EDGE-playback-plugin-54]
    public void Refresh_CachesNoCollection_DisablesTransport_ClearsWhenFixed()
    {
        using var r = new ControllerRig();
        r.Pen.Lookup = CollectionLookup.Found(Guid.Empty);
        r.Start();
        Assert.Equal(CollectionState.NoCollection, r.Snap.Collection);
        Assert.False(r.Snap.TransportEnabled);
        r.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
        r.Wait(5.25);
        Assert.Equal(CollectionState.Ok, r.Snap.Collection);
        Assert.True(r.Snap.TransportEnabled);
    }

    [Fact] // [AC-playback-plugin-1][EDGE-playback-plugin-54]
    public void Refresh_RunsEvery5s_OnPlayerRisingEdge_OnInitialized()
    {
        using var r = new ControllerRig();
        r.Start();
        int n = r.Pen.Refreshes;
        r.Wait(4.5);
        Assert.Equal(n, r.Pen.Refreshes);
        r.Wait(0.75);
        Assert.Equal(n + 1, r.Pen.Refreshes);

        r.Game.PlayerPresent = false;
        r.Update();
        r.Game.PlayerPresent = true;
        r.Update();
        Assert.Equal(n + 2, r.Pen.Refreshes);

        int scans = r.Scans;
        r.Pen.PendingEvents = PenumbraEvents.Initialized;
        r.Update(2);
        Assert.Equal(n + 3, r.Pen.Refreshes);
        Assert.Equal(scans + 1, r.Scans);
    }

    [Fact] // [EDGE-playback-plugin-54]
    public void CachedNoCharacter_WhenPlayerAbsent_NoLookupCall()
    {
        using var r = new ControllerRig();
        r.Game.PlayerPresent = false;
        r.Start();
        Assert.Equal(CollectionState.NoCharacter, r.Snap.Collection);
        Assert.DoesNotContain("Collection", r.Pen.Calls);
    }

    [Fact] // [AC-playback-plugin-1][EDGE-playback-plugin-48]
    public void EnabledChangeFalse_WhilePlaying_Interrupted_ThenTrue_Recovers()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.Update();
        Assert.Equal(PlaybackState.Interrupted, r.Snap.Playback.State);
        Assert.False(r.Snap.TransportEnabled);
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.Update();
        Assert.True(r.Snap.TransportEnabled);
        Assert.Equal(PlaybackState.Interrupted, r.Snap.Playback.State);
    }

    [Fact] // [AC-playback-plugin-8][EDGE-playback-plugin-4]
    public void Initialized_RefreshAndRescan_StaysInterrupted()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Pen.NextStatus = PenumbraStatus.Missing;
        r.Pen.PendingEvents = PenumbraEvents.Disposed;
        r.Update();
        Assert.Equal(PlaybackState.Interrupted, r.Snap.Playback.State);
        int scans = r.Scans;
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Pen.PendingEvents = PenumbraEvents.Initialized;
        r.Update(2);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Equal(PlaybackState.Interrupted, r.Snap.Playback.State);
    }

    [Fact] // [AC-playback-plugin-9][EDGE-playback-plugin-13]
    public void Renamed_KeyUpdatedSaved()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik"] };
        config.CurrentQueue.Add(new QueueItemData { ModDirectory = "Muzik", GroupName = "Love", OptionName = "b" });
        using var r = new ControllerRig(config);
        int saves = r.Saves;
        r.Start();
        Assert.Equal("b (00:01:00)", r.Config.CurrentQueue[0].OptionName);
        Assert.True(r.Saves > saves);
    }

    [Fact] // [EDGE-playback-plugin-31]
    public void ModRemoved_EntriesStale()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik"] };
        config.CurrentQueue.Add(new QueueItemData { ModDirectory = "Muzik", GroupName = "Love", OptionName = "a (00:01:00)" });
        using var r = new ControllerRig(config);
        r.Pen.List!.Remove("Muzik");
        r.Start();
        Assert.Equal(EntryStatus.Stale, r.Snap.Queue[0].Status);
        Assert.Contains(r.Snap.SongMods, m => m.Directory == "Muzik" && m.Missing);
    }

    [Fact] // [AC-playback-plugin-6][EDGE-playback-plugin-53]
    public void LibrarySwapMidSong_CurrentKeepsSnapshotLength_ReResolvedAtNextSwitch()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        // The editor renames b and drops a on disk; a rescan swaps the library mid-song.
        r.Mods.V4("Muzik", "Muzik Mod", Group("Love", Off(), SongOption("b (00:01:00) [Remix]", "b.scd")));
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(2);
        Assert.Equal(TimeSpan.FromMinutes(1), r.Snap.Playback.Length);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        r.Wait(60);
        Assert.Equal("Off", r.Pen.Selected("Muzik", "Love")); // b went stale, so the queue ends
    }

    [Fact] // [EDGE-playback-plugin-35]
    public void RunsWithoutWindow()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(64);
        Assert.Equal("b (00:01:00)", r.Pen.Selected("Muzik", "Love"));
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-51]
    public void SetDelay_OneSave_Clamped()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;
        r.Controller.Post(new Edit.SetDelay(42f));
        r.Update();
        Assert.Equal(10f, r.Config.SwitchDelaySeconds);
        Assert.Equal(saves + 1, r.Saves);
    }

    [Fact] // [AC-playback-plugin-2][EDGE-playback-plugin-32]
    public void SetSongMods_MarksChosen_Rescans()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        r.Controller.Post(new Edit.SetSongMods(Array.Empty<string>()));
        r.Update(3); // edit, scan start, scan applied
        Assert.True(r.Config.SongModsChosen);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Empty(r.Snap.Library.Songs);
    }

    [Fact] // [EDGE-playback-plugin-16]
    public void NotLoadedCrossCheck_FlagsUnknownOptions()
    {
        using var r = new ControllerRig();
        r.Pen.Available["Muzik"] = new Dictionary<string, (string[], int)> { ["Love"] = (new[] { "Off", "a (00:01:00)" }, 0) };
        r.Start();
        Assert.Equal(SongFlag.NotLoaded, r.Snap.Library.Get(r.Key("b (00:01:00)"))!.Flags);
        Assert.True(r.Snap.Library.Get(r.Key("a (00:01:00)"))!.IsPlayable);
    }

    [Fact] // [AC-playback-plugin-1]
    public void TransportCommands_DroppedWhenPenumbraMissing_StopStillApplies()
    {
        using var r = new ControllerRig();
        r.Pen.NextStatus = PenumbraStatus.Missing;
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Update();
        Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("Set"));
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
    }

    [Fact] // [AC-playback-plugin-4]
    public void RemainingTime_FromCurrent()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Update();
        Assert.Equal(TimeSpan.FromMinutes(3), r.Snap.RemainingKnown);
        r.Controller.Post(new Cmd.Next());
        r.Update();
        r.Controller.Post(new Cmd.Next());
        r.Update();
        Assert.Equal(TimeSpan.FromMinutes(2), r.Snap.RemainingKnown);
    }

    [Fact] // [EDGE-playback-plugin-42]
    public void NoInfoLevelLogContainsCollectionOrPath()
    {
        using var r = new ControllerRig();
        r.Mods.WriteFile("Muzik", "group_bad.json", "{");
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(70);
        foreach (var (level, text) in r.Log.Lines.Where(l => l.Level != "Debug"))
        {
            Assert.DoesNotContain(r.Mods.Root, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(FakePenumbra.Collection.ToString(), text);
        }
    }

    [Fact] // no per-frame retries while Penumbra's mod list fails
    public void ModListFailure_RetriedOncePerInterval()
    {
        using var r = new ControllerRig();
        var list = r.Pen.List;
        r.Pen.List = null;
        r.Build();
        for (int i = 0; i < 120; i++) { r.Clock.Advance(1.0 / 60); r.Update(); }
        Assert.Equal(0, r.Scans);
        r.Pen.List = list;
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds);
        Assert.Equal(1, r.Scans);
    }

    // ---------------------------------------------------------------- song-mod changes

    private static ControllerRig WithSongsAdded(ControllerRig r)
    {
        r.Mods.V4("Muzik", "Muzik Mod",
            Group("Love", Off(), SongOption("a (00:01:00)", "a.scd"), SongOption("b (00:01:00)", "b.scd"), SongOption("c (00:01:00)", "c.scd"),
                  SongOption("d (00:02:00)", "d.scd")),
            Group("Party", Off(), SongOption("p (00:03:00)", "p.scd")));
        return r;
    }

    [Fact] // the editor adds songs and a playlist on disk: picked up after the quiet gap
    public void FileChange_RescansAfterQuietGap_NewSongsAndGroups()
    {
        using var r = new ControllerRig();
        r.Start();
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        int scans = r.Scans;
        WithSongsAdded(r);
        r.Watcher.Changed = true;
        r.Update();
        Assert.Equal(scans, r.Scans);
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Equal(5, r.Snap.Library.Songs.Count);
        Assert.Equal(2, r.Snap.Library.Groups.Count);
    }

    [Fact] // a burst of editor writes reads the mod once
    public void BurstOfChanges_OneRescan()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        for (int i = 0; i < 40; i++) { r.Watcher.Changed = true; r.Clock.Advance(0.05); r.Update(); }
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(scans + 1, r.Scans);
    }

    [Fact] // Penumbra's Edited event for a chosen song mod rescans it; other mods are ignored
    public void PenumbraEdited_ChosenModOnly()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        r.Pen.EditedMods.Add("Base");
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(scans, r.Scans);
        WithSongsAdded(r);
        r.Pen.EditedMods.Add("Muzik");
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Equal(5, r.Snap.Library.Songs.Count);
    }

    [Fact] // a mod added or removed in Penumbra triggers a full scan (the settings list refreshes)
    public void ModsChanged_FullRescan_NewSongModAutoJoinsWhenNotChosen()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Mods.V4("Muzik2", "Second Muzik", Group("Hits", Off(), SongOption("h (00:01:00)", "h.scd")));
        r.Pen.List!["Muzik2"] = "Second Muzik";
        r.Pen.PendingEvents = PenumbraEvents.ModsChanged;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(new[] { "Muzik", "Muzik2" }, r.Config.SongModDirectories.OrderBy(d => d));
        Assert.Equal(4, r.Snap.Library.Songs.Count);
        Assert.Contains(r.Snap.SongMods, m => m.Directory == "Muzik2");
    }

    [Fact] // the DJ's own choice isn't overridden by a newly installed song mod
    public void ModsChanged_ChosenModsKept()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik"] };
        using var r = new ControllerRig(config);
        r.Start();
        r.Mods.V4("Muzik2", "Second Muzik", Group("Hits", Off(), SongOption("h (00:01:00)", "h.scd")));
        r.Pen.List!["Muzik2"] = "Second Muzik";
        r.Pen.PendingEvents = PenumbraEvents.ModsChanged;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories);
        Assert.Contains(r.Snap.SongMods, m => m.Directory == "Muzik2" && !m.Selected);
    }

    [Fact] // switching songs never causes a rescan, Penumbra write or redraw of its own
    public void OwnSongSwitches_NoRescanNoExtraWrites()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        int scans = r.Scans;
        r.Controller.Post(new Cmd.Play());
        r.Wait(200);
        Assert.Equal(scans, r.Scans);
        Assert.Equal(3, r.Pen.Calls.Count(c => c.StartsWith("Set Muzik/Love=") && !c.EndsWith("=Off"))); // one per song
        Assert.Equal(4, r.Pen.Redraws); // three songs plus the final silence
    }

    [Fact] // a rescan mid-song doesn't touch Penumbra or interrupt the song
    public void RescanMidSong_NoPenumbraWrites_SongContinues()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(5);
        int writes = r.Pen.Calls.Count(c => c.StartsWith("Set") || c.StartsWith("Enable") || c == "Redraw");
        WithSongsAdded(r);
        r.Watcher.Changed = true;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(writes, r.Pen.Calls.Count(c => c.StartsWith("Set") || c.StartsWith("Enable") || c == "Redraw"));
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
    }

    [Fact] // songs on disk before Penumbra reloads the mod become playable once it does, without a rescan
    public void NotLoaded_RecheckedOnRefresh_UntilPenumbraLoadsThem()
    {
        using var r = new ControllerRig();
        r.Pen.Available["Muzik"] = new Dictionary<string, (string[], int)> { ["Love"] = (new[] { "Off", "a (00:01:00)" }, 0) };
        r.Start();
        Assert.False(r.Snap.Library.Get(r.Key("b (00:01:00)"))!.IsPlayable);
        int scans = r.Scans;
        r.Pen.Available["Muzik"] = new Dictionary<string, (string[], int)>
        {
            ["Love"] = (new[] { "Off", "a (00:01:00)", "b (00:01:00)", "c (00:01:00)" }, 0),
        };
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 0.5);
        Assert.True(r.Snap.Library.Get(r.Key("b (00:01:00)"))!.IsPlayable);
        Assert.Equal(scans, r.Scans);
        int checks = r.Pen.Calls.Count(c => c.StartsWith("Available"));
        r.Wait(30);
        Assert.Equal(checks, r.Pen.Calls.Count(c => c.StartsWith("Available"))); // stops once everything is loaded
    }
}
