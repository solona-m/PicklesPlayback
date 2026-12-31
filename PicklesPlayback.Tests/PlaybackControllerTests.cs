using PicklesPlayback.Emotes;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.TitleVfx;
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
    public readonly FakeMainModSource Registry = new();
    public readonly Configuration Config;
    public int Saves;
    public int SaveAttempts;
    public readonly List<TimeSpan> SaveTimes = new();
    public bool SaveFails;
    public int Scans;
    public bool FailNextScan;
    public bool CancelNextScan;   // the scan ends cancelled, as at unload (CueAllDancesControllerTests)
    public bool HoldSaves;
    public bool WindowOpen = true;   // the DJ's window (ClosedWindowTests)
    public readonly FakeEmotePlayer Emote = new();
    public EmoteCatalog Emotes = FakeEmotePlayer.Catalog;
    public readonly List<bool> ScanFull = new();
    public PlaybackController Controller = null!;
    public FakeSeekFiles? Seeks;   // SeekControllerTests
    public readonly FakeHonorific Honorific = new();   // HonorificTitleTests
    public ITitleVfxFiles? TitleFiles;                 // TitleVfxTests
    public ITitleTextureFactory? TitleTextures;
    public Func<string>? TitleIds;
    public ISongEmitter? SongEmitter;                  // SongSwapSettingsTests
    public ISongStartProbe? SongStarts;                // SongStartCheckTests
    public int SilentTold;
    // The song-tag pass (SongTagDisplayTests): synchronous by default, so a scan's tags apply in the frame that applies it.
    public Func<Func<SongTagIndex?>, Task<SongTagIndex?>> TagRun = f => Task.FromResult(f());
    public Func<string, SongTagFileResult>? TagRead;
    public Func<string, (long, DateTime)?>? TagStat;
    // The installed-dances index (CueAllDancesControllerTests): synchronous, so a pass publishes in the frame that starts it.
    public DanceIndexStore? DanceIndex;
    public DanceCopyStore? DanceCopies;   // CuedDanceVfxTests: synchronous by default
    public DanceMusicStore? DanceMusic;   // CuedDanceMusicTests: synchronous by default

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
        Controller = new PlaybackController(Pen, Clock, Game, Config, () =>
        {
            SaveAttempts++;
            SaveTimes.Add(Clock.Now);
            if (SaveFails) throw new IOException("locked");
            Saves++;
        }, Log, (root, list, only, ct) =>
        {
            Scans++;
            ScanFull.Add(only == null);
            if (FailNextScan) { FailNextScan = false; return Task.FromException<ScanResult>(new InvalidOperationException("disk")); }
            if (CancelNextScan) { CancelNextScan = false; return Task.FromCanceled<ScanResult>(new CancellationToken(true)); }
            return Task.FromResult(SongModScanner.Scan(root, list, only, ct));
        }, watcher: Watcher, mainMod: Registry, holdSavesUntilEdit: HoldSaves, emotePlayer: Emote, emotes: Emotes,
            windowOpen: () => WindowOpen, seeks: Seeks, honorific: Honorific,
            titleFiles: TitleFiles, titleTextures: TitleTextures, titleIds: TitleIds, songEmitter: SongEmitter,
            songTags: new SongTagStore(Log, TagRun, TagStat, TagRead),
            danceIndex: DanceIndex ??= new DanceIndexStore(Log, null, f => Task.FromResult(f())),
            songStarts: SongStarts, tellSilent: () => SilentTold++,
            danceMusic: DanceMusic ??= new DanceMusicStore(Log, f => Task.FromResult(f())),
            danceCopies: DanceCopies ??= new DanceCopyStore(Log, f => Task.FromResult(f())));
        return Controller;
    }

    public PlaybackController BuildWith(IMainModSource source)
    {
        Controller = new PlaybackController(Pen, Clock, Game, Config, () => Saves++, Log, (root, list, only, ct) =>
        {
            Scans++;
            ScanFull.Add(only == null);
            return Task.FromResult(SongModScanner.Scan(root, list, only, ct));
        }, watcher: Watcher, mainMod: source, windowOpen: () => WindowOpen, songTags: new SongTagStore(Log, TagRun, TagStat, TagRead));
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
    [Fact] // [AC-waveform-1][EDGE-waveform-7][EDGE-waveform-33]
    public void Snapshot_ModRoot_NullBeforeScan_SetWithAppliedLibrary_KeptOnFailedScan()
    {
        using var r = new ControllerRig();
        r.Build();
        r.FailNextScan = true;
        r.Update(2);
        Assert.Null(r.Snap.ModRoot);   // the failed scan applied nothing
        Assert.Equal(0, r.Snap.Library.Songs.Count);
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        Assert.Equal(3, r.Snap.Library.Songs.Count);
        Assert.Equal(r.Mods.Root, r.Snap.ModRoot);   // published with the library it read
        var library = r.Snap.Library;

        // Penumbra's mod folder moves, but the scan under the new root fails: Library and ModRoot both stay the old scan's
        int scans = r.Scans;
        r.Pen.Root = Path.Combine(r.Mods.Root, "moved-elsewhere");
        r.FailNextScan = true;
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Same(library, r.Snap.Library);
        Assert.Equal(r.Mods.Root, r.Snap.ModRoot);
    }

    [Fact] // [AC-playback-plugin-2][EDGE-playback-plugin-32][EDGE-playback-plugin-49]
    public void FirstUpdate_DoesInitialRefreshAndScan_AutoPicksSingleSongMod()
    {
        using var r = new ControllerRig();
        r.Build();
        Assert.Equal(0, r.Pen.Refreshes);
        Assert.Empty(r.Pen.Calls);
        Assert.Equal(0, r.Registry.Reads);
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

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-74][AC-playback-plugin-10][EDGE-playback-plugin-34]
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

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-74][EDGE-playback-plugin-34] no high-rate disk writes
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

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-74][EDGE-playback-plugin-34]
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

    [Fact] // [AC-playback-plugin-13] no high-rate disk writes during playback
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
        Assert.DoesNotContain(r.Pen.Calls, FakePenumbra.IsPenumbraWrite);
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

    [Fact] // [EDGE-playback-plugin-31][EDGE-playback-plugin-63]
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

    [Fact] // [AC-playback-plugin-6][AC-playback-plugin-14][AC-playback-plugin-15][EDGE-playback-plugin-53][EDGE-playback-plugin-65]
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
        r.Update(3); // edit, scan start, scan applied
        Assert.Equal(TimeSpan.FromMinutes(1), r.Snap.Playback.Length);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        var current = r.Snap.Queue.Single(q => q.IsCurrent);
        Assert.Equal(EntryStatus.Stale, current.Status); // a was dropped on disk, yet keeps playing
        Assert.NotNull(current.Reason);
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
        Assert.DoesNotContain(r.Pen.Calls, FakePenumbra.IsPenumbraWrite);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
    }

    [Fact] // [AC-playback-plugin-4]
    public void RemainingTime_FromCurrent()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Update();
        r.Controller.Post(new EditCommand.SetDelay(0f));
        r.Update();
        Assert.Equal(TimeSpan.FromMinutes(3), r.Snap.RemainingKnown);
        r.Controller.Post(new EditCommand.SetDelay(5f));   // counted at once, between the songs only
        r.Update();
        Assert.Equal(new TimeSpan(0, 3, 10), r.Snap.RemainingKnown);
        r.Controller.Post(new Cmd.Next());
        r.Update();
        r.Controller.Post(new Cmd.Next());
        r.Update();
        Assert.Equal(new TimeSpan(0, 2, 5), r.Snap.RemainingKnown);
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

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-73] no per-frame retries while Penumbra's mod list fails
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

    [Fact] // [AC-playback-plugin-14] the editor adds songs and a playlist on disk: picked up after the quiet gap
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

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-70] a burst of editor writes reads the mod once
    public void BurstOfChanges_OneRescan()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        for (int i = 0; i < 40; i++) { r.Watcher.Changed = true; r.Clock.Advance(0.05); r.Update(); }
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(scans + 1, r.Scans);
    }

    [Fact] // [AC-playback-plugin-14][AC-playback-plugin-17][EDGE-playback-plugin-76]
    public void PenumbraEdited_MainModOnly()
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

    [Fact] // [AC-playback-plugin-14][AC-playback-plugin-17][EDGE-playback-plugin-71][EDGE-playback-plugin-90]
    public void UnrelatedModAdded_NoScan_NewSongModOfferedButNotTicked()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        AddMuzik2(r);
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "Muzik2", null));
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 5);
        Assert.Equal(scans, r.Scans); // not the main mod: no scan
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories); // never added behind the DJ's back
        Assert.Contains(r.Snap.SongMods, m => m.Directory == "Muzik2" && !m.Selected);
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-71] the DJ's own choice isn't overridden by a newly installed song mod
    public void FullScan_ChosenModsKept()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik"] };
        using var r = new ControllerRig(config);
        r.Start();
        AddMuzik2(r);
        r.Pen.PendingEvents = PenumbraEvents.ModsChanged;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories);
        Assert.Contains(r.Snap.SongMods, m => m.Directory == "Muzik2" && !m.Selected);
    }

    [Fact] // [AC-playback-plugin-13][AC-playback-plugin-15][EDGE-playback-plugin-69][EDGE-playback-plugin-75] switching songs never causes a rescan, Penumbra write or redraw of its own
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

    [Fact] // [AC-playback-plugin-15][EDGE-playback-plugin-53] a rescan mid-song doesn't touch Penumbra or interrupt the song
    public void RescanMidSong_NoPenumbraWrites_SongContinues()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(5);
        int writes = r.Pen.Calls.Count(c => FakePenumbra.IsPenumbraWrite(c) || c == "Redraw");
        WithSongsAdded(r);
        r.Watcher.Changed = true;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(writes, r.Pen.Calls.Count(c => FakePenumbra.IsPenumbraWrite(c) || c == "Redraw"));
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-72] songs on disk before Penumbra reloads the mod become playable once it does, without a rescan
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

    // ---------------------------------------------------------------- v5 gaps

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-67]
    public void LibrarySummary_InfoOnlyOnFirstLoadOrCountChange()
    {
        using var r = new ControllerRig();
        r.Start();
        Assert.Single(r.Log.Lines, l => l.Level == "Info" && l.Text.Contains("Library:"));
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        Assert.Single(r.Log.Lines, l => l.Level == "Info" && l.Text.Contains("Library:"));
        Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("Library:"));
        WithSongsAdded(r);
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        Assert.Equal(2, r.Log.Lines.Count(l => l.Level == "Info" && l.Text.Contains("Library:")));
    }

    [Theory] // [AC-playback-plugin-13][EDGE-playback-plugin-67]
    [InlineData("missing")]
    [InlineData("modlistfails")]
    [InlineData("playing")]
    [InlineData("idle")]
    public void SteadyState_LogLinesBounded(string scenario)
    {
        using var r = new ControllerRig();
        if (scenario == "missing") r.Pen.NextStatus = PenumbraStatus.Missing;
        if (scenario == "modlistfails") r.Pen.List = null;
        r.Start();
        if (scenario == "playing")
        {
            r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
            r.Controller.Post(new Cmd.Play());
        }
        int before = r.Log.Lines.Count;
        const double seconds = 600;
        for (int i = 0; i < seconds * 60; i++) { r.Clock.Advance(1.0 / 60); r.Update(); }
        var added = r.Log.Lines.Skip(before).ToList();
        Assert.DoesNotContain(added, l => l.Level is "Warning" or "Error");
        // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-23] Penumbra change lines are the feature: exactly the switches' own.
        static bool IsChange(string t) => t.StartsWith("[Pickles] Penumbra change", StringComparison.Ordinal) || t.StartsWith("[Pickles] Penumbra redraw", StringComparison.Ordinal);
        var penumbraLines = added.Where(l => IsChange(l.Text)).ToList();
        if (scenario == "playing")
        {
            Assert.All(penumbraLines, l => Assert.Equal("Info", l.Level));
            int redraws = penumbraLines.Count(l => l.Text.StartsWith("[Pickles] Penumbra redraw", StringComparison.Ordinal));
            int writes = penumbraLines.Count(l => l.Text.StartsWith("[Pickles] Penumbra change:", StringComparison.Ordinal) && l.Text.Contains("Result:"));
            Assert.Equal(4, redraws);   // 3 song starts + the silence
            Assert.Equal(r.Pen.WriteCalls, writes);   // [AC-stop-removes-temp-8] Restore included
            Assert.Equal(redraws + writes, penumbraLines.Count);   // nothing else
        }
        else Assert.Empty(penumbraLines);
        // The On Stop emote's outcome is Info too: one stop and one result, for the queue's end.
        int stops = added.Count(l => l.Text.StartsWith("[Pickles] Stop emote ", StringComparison.Ordinal) || (l.Text.StartsWith("[Pickles] Emote ", StringComparison.Ordinal) && l.Text.EndsWith(" stopped.", StringComparison.Ordinal)));
        Assert.True(stops <= 2, $"{stops} stop lines");
        // A count, not a set difference: a repeated identical Info line must still fail the bound.
        Assert.True(added.Count(l => l.Level == "Info") - penumbraLines.Count - stops <= 1, string.Join("\n", added.Select(l => l.Text)));
        Assert.True(added.Count(l => l.Level == "Debug") <= seconds / 5 + 10, $"{added.Count} lines");
    }

    [Fact] // [AC-playback-plugin-15][EDGE-playback-plugin-64]
    public void RescanWhileSwitching_RedrawOnSchedule_NoExtraWrites()
    {
        var config = new Configuration { SwitchDelaySeconds = 5f };
        using var r = new ControllerRig(config);
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Update();
        r.Controller.Post(new Cmd.Play());
        r.Update(2);
        r.Wait(60); // a ends: autoplay to b waits the 5 s delay
        int writes = r.Pen.WriteCalls;
        r.Wait(0.5);
        WithSongsAdded(r);
        r.Pen.EditedMods.Add("Muzik");
        r.Wait(3); // the scan applies mid-switch
        Assert.Equal(5, r.Snap.Library.Songs.Count);
        Assert.Equal(PlaybackState.Switching, r.Snap.Playback.State);
        Assert.Equal(1, r.Pen.Redraws);
        r.Wait(1.75);
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.Equal(writes, r.Pen.WriteCalls);
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-66]
    public void NewGroupAfterRescan_ConflictTurnedOffOnNextSwitch()
    {
        using var r = new ControllerRig();
        r.Start();
        WithSongsAdded(r);
        r.Pen.Mods["Muzik"] = new ModState(true, SongLibraryTests.Sel(("Love", "Off"), ("Party", "p (00:03:00)")));
        r.Watcher.Changed = true;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        r.Add("a (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Update();
        int off = r.Pen.Calls.IndexOf("Set Muzik/Party=Off");
        int on = r.Pen.Calls.IndexOf("Set Muzik/Love=a (00:01:00)");
        Assert.True(off >= 0 && on > off, string.Join(" | ", r.Pen.Calls));
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-61]
    public void HalfWrittenGroup_SkippedThenRecoveredOnNextSignal()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["V3"] };
        using var r = new ControllerRig(config);
        r.Mods.V3("V3", "Old Mod", Group("Hits", Off(), SongOption("h (00:01:00)", "h.scd")));
        r.Pen.List!["V3"] = "Old Mod";
        r.Pen.Mods["V3"] = new ModState(true, SongLibraryTests.Sel(("Hits", "Off")));
        r.Start();
        r.Controller.Post(new Edit.AddToQueue(new[] { new SongKey("V3", "Hits", "h (00:01:00)") }));
        r.Update();
        Assert.Equal(EntryStatus.Ok, r.Snap.Queue[0].Status);
        string file = Directory.GetFiles(Path.Combine(r.Mods.Root, "V3"), "group_*.json").Single();
        string full = File.ReadAllText(file);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;

        File.WriteAllText(file, "{");
        r.Watcher.Changed = true;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(EntryStatus.Stale, r.Snap.Queue[0].Status);
        Assert.Equal(saves, r.Saves); // no re-key, nothing to save

        File.WriteAllText(file, full);
        r.Watcher.Changed = true;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 0.5);
        Assert.Equal(EntryStatus.Ok, r.Snap.Queue[0].Status);
    }

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-78]
    public void SaveFailure_RetriedNextInterval_FlushOnUnloadWrites_WarningBounded()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        r.SaveFails = true;
        int first = r.SaveTimes.Count;
        for (int i = 0; i < 30; i++) // 5 minutes of failing saves while edits continue
        {
            r.Add("a (00:01:00)");
            r.Wait(10);
        }
        var attempts = r.SaveTimes.Skip(first).ToList();
        Assert.InRange(attempts.Count, 2, 300 / 5 + 1);
        for (int i = 1; i < attempts.Count; i++)
            Assert.True(attempts[i] - attempts[i - 1] >= PlaybackController.SaveInterval, "attempts closer than the interval");
        var warnings = r.Log.Lines.Where(l => l.Level == "Warning" && l.Text.Contains("Couldn't save")).ToList();
        Assert.InRange(warnings.Count, 1, 6);
        Assert.All(warnings.Skip(1), w => Assert.Contains("more failures", w.Text));

        int before = r.SaveAttempts;
        r.Controller.FlushConfig(); // unload while still failing: tried once more
        Assert.Equal(before + 1, r.SaveAttempts);

        r.SaveFails = false;
        int saves = r.Saves;
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(saves + 1, r.Saves);
        Assert.Equal(r.Controller.Queue.Entries.Count, r.Config.CurrentQueue.Count);
        r.Wait(30);
        Assert.Equal(saves + 1, r.Saves);
    }

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-83]
    public void RekeyDuringPlayback_OneSave_NotRepeated()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        int saves = r.Saves;
        r.Mods.V4("Muzik", "Muzik Mod",
            Group("Love", Off(), SongOption("a (00:01:00)", "a.scd"), SongOption("b (128 BPM) (00:01:00)", "b.scd"), SongOption("c (00:01:00)", "c.scd")));
        r.Watcher.Changed = true;
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(saves + 1, r.Saves);
        Assert.Equal("b (128 BPM) (00:01:00)", r.Config.CurrentQueue[1].OptionName);
        r.Wait(60); // includes the switch to b: no more writes
        Assert.Equal(saves + 1, r.Saves);
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-79]
    public void NotLoadedRecheck_Unchanged_SameLibraryAndRows()
    {
        using var r = new ControllerRig();
        r.Pen.Available["Muzik"] = new Dictionary<string, (string[], int)> { ["Love"] = (new[] { "Off", "a (00:01:00)", "b (00:01:00)" }, 0) };
        r.Start();
        r.Add("a (00:01:00)");
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        var lib = r.Snap.Library;
        var rows = r.Snap.Queue;
        int saves = r.Saves;
        int checks = r.Pen.Calls.Count(c => c.StartsWith("Available"));
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds * 3);
        Assert.True(r.Pen.Calls.Count(c => c.StartsWith("Available")) > checks); // still rechecking
        Assert.Same(lib, r.Snap.Library);
        Assert.Same(rows, r.Snap.Queue);
        Assert.Equal(saves, r.Saves);
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19]
    public void MoveEntryTo_ReordersAndSaves_PlayingSongKeepsPlaying()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        var a = r.Snap.Queue[0].EntryId;
        r.Controller.Post(new Edit.MoveEntryTo(a, 2));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(new[] { "b (00:01:00)", "c (00:01:00)", "a (00:01:00)" }, r.Snap.Queue.Select(q => q.Key.OptionName));
        Assert.Equal("a (00:01:00)", r.Config.CurrentQueue[2].OptionName);
        Assert.True(r.Snap.Queue[2].IsCurrent);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19][EDGE-playback-plugin-112]
    public void SortQueue_ReordersAndSaves_PlayingSongKeepsPlaying()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("c (00:01:00)", "a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Edit.SortQueue(SongSort.Name, false));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(new[] { "a (00:01:00)", "b (00:01:00)", "c (00:01:00)" }, r.Snap.Queue.Select(q => q.Key.OptionName));
        Assert.Equal("a (00:01:00)", r.Config.CurrentQueue[0].OptionName);
        Assert.True(r.Snap.Queue[2].IsCurrent);   // c is still the one playing
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
    }

    // ---------------------------------------------------------------- main DJ mod (AC-17)

    private static void AddMuzik2(ControllerRig r, int songs = 1)
    {
        var options = new List<string> { Off() };
        for (int i = 0; i < songs; i++) options.Add(SongOption($"h{i} (00:01:00)", $"h{i}.scd"));
        r.Mods.V4("Muzik2", "Second Muzik", Group("Hits", options.ToArray()));
        r.Pen.List!["Muzik2"] = "Second Muzik";
        r.Pen.Mods["Muzik2"] = new ModState(true, SongLibraryTests.Sel(("Hits", "Off")));
    }

    private static double Gap => PlaybackController.ChangeQuiet.TotalSeconds + 0.5;

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-32]
    public void FirstRun_RegistryModFirst_OtherAutoPicksKept()
    {
        using var r = new ControllerRig();
        AddMuzik2(r);
        r.Registry.Name = "Muzik2";
        r.Start();
        Assert.Equal(new[] { "Muzik2", "Muzik" }, r.Config.SongModDirectories); // watching one mod doesn't drop the other's songs
        Assert.False(r.Config.SongModsChosen);
        Assert.Equal(new[] { "Muzik2" }, r.Watcher.Watched);
        Assert.Equal(MainModOrigin.Registry, r.Snap.Following!.Origin);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-84]
    public void RegistryModNotInstalled_AutoPickDefault_EditorNoteShown()
    {
        using var r = new ControllerRig();
        AddMuzik2(r);
        r.Registry.Name = "Gone";
        r.Start();
        Assert.Equal(new[] { "Muzik", "Muzik2" }, r.Config.SongModDirectories.OrderBy(d => d));
        Assert.Equal(new FollowedMod("Muzik", "Muzik Mod", MainModOrigin.MostSongs), r.Snap.Following);
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        Assert.Contains("isn't installed", r.Snap.EditorNote);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-94]
    public void ExplicitChoice_NotOverriddenByRegistry_MainIsMostSongsChosen()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        r.Registry.Name = "Muzik2";
        r.Start();
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories);
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        Assert.Equal(MainModOrigin.MostSongs, r.Snap.Following.Origin);
        Assert.Contains("isn't one of your song mods", r.Snap.EditorNote);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-85]
    public void RegistryChangesMidSession_ReReadAfterRefresh_WatcherRepointed_DefaultFollows()
    {
        using var r = new ControllerRig();
        AddMuzik2(r);
        r.Start();
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        int scans = r.Scans;
        r.Registry.Name = "Muzik2";
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + Gap);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Equal("Muzik2", r.Config.SongModDirectories[0]);
        Assert.Equal(new[] { "Muzik2" }, r.Watcher.Watched);
        Assert.Single(r.Log.Lines, l => l.Level == "Info" && l.Text.Contains("Following changes to Muzik2"));
        r.Wait(30);
        Assert.Equal(scans + 1, r.Scans); // unchanged value: no more re-reads
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-87]
    public void MainModRenamedInPenumbra_FullScan_RegistryStale_FallsBack()
    {
        using var r = new ControllerRig();
        r.Registry.Name = "Muzik";
        r.Start();
        Assert.Equal(MainModOrigin.Registry, r.Snap.Following!.Origin);
        int scans = r.Scans;
        Directory.Move(Path.Combine(r.Mods.Root, "Muzik"), Path.Combine(r.Mods.Root, "Muzik New"));
        r.Pen.List!.Remove("Muzik");
        r.Pen.List["Muzik New"] = "Muzik Mod";
        r.Pen.Mods["Muzik New"] = r.Pen.Mods["Muzik"];
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Moved, "Muzik", "Muzik New"));
        r.Wait(Gap);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Equal(new[] { "Muzik New" }, r.Config.SongModDirectories);
        Assert.Equal(new FollowedMod("Muzik New", "Muzik Mod", MainModOrigin.MostSongs), r.Snap.Following);
        Assert.Contains("isn't installed", r.Snap.EditorNote);
    }

    [Fact] // [AC-playback-plugin-17][AC-playback-plugin-14][EDGE-playback-plugin-90]
    public void UnrelatedModEvents_NoScan_MainModEventsScan()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "Base", null));
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Deleted, "Base", null));
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Moved, "Base", "Base 2"));
        r.Wait(30);
        Assert.Equal(scans, r.Scans);
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Deleted, "Muzik", null));
        r.Wait(Gap);
        Assert.Equal(scans + 1, r.Scans);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-91]
    public void NoMainMod_ModAdded_FullScanFindsFirstSongMod()
    {
        using var r = new ControllerRig();
        Directory.Delete(Path.Combine(r.Mods.Root, "Muzik"), true);
        r.Pen.List!.Remove("Muzik");
        r.Start();
        Assert.Null(r.Snap.Following);
        AddMuzik2(r);
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "Muzik2", null));
        r.Wait(Gap);
        Assert.Equal(new[] { "Muzik2" }, r.Config.SongModDirectories);
        Assert.Equal("Muzik2", r.Snap.Following!.Directory);
        Assert.Equal(new[] { "Muzik2" }, r.Watcher.Watched);
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-92]
    public void ModRootMoved_FullRescan_WatcherRepointed()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        r.Watcher.Watched.Clear();
        r.Pen.PendingEvents = PenumbraEvents.ModsChanged;
        r.Wait(Gap);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-88]
    public void ChosenNonMainModEdited_NotFollowed_LookAgainPicksItUp()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik", "Muzik2"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        r.Start();
        Assert.Equal("Muzik", r.Snap.Following!.Directory);   // 3 songs beat 1
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        int scans = r.Scans;
        AddMuzik2(r, songs: 2);
        r.Pen.EditedMods.Add("Muzik2");
        r.Wait(Gap + 5);
        Assert.Equal(scans, r.Scans);
        Assert.Equal(4, r.Snap.Library.Songs.Count);
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        Assert.Equal(5, r.Snap.Library.Songs.Count);
    }

    // ---------------------------------------------------------------- v8: critique of v7

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-99]
    public void RegistrySetAtStartup_OneScan()
    {
        using var r = new ControllerRig();
        r.Registry.Name = "Muzik";
        r.Start();
        int scans = r.Scans;
        r.Wait(30);
        Assert.Equal(1, scans);
        Assert.Equal(scans, r.Scans); // the first read is the baseline, not a change
    }

    [Fact] // [AC-playback-plugin-14][AC-playback-plugin-17][EDGE-playback-plugin-95]
    public void MainModDeletedThenReAdded_WithSecondChosenMod_FollowedAgain()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik", "Muzik2"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        r.Start();
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        string muzik = Path.Combine(r.Mods.Root, "Muzik"), aside = Path.Combine(r.Mods.Root, "aside");
        Directory.Move(muzik, aside);
        r.Pen.List!.Remove("Muzik");
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Deleted, "Muzik", null));
        r.Wait(Gap);
        Assert.Equal("Muzik2", r.Snap.Following!.Directory);
        Directory.Move(aside, muzik);
        r.Pen.List["Muzik"] = "Muzik Mod";
        int scans = r.Scans;
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "Muzik", null)); // a chosen mod that was "not found"
        r.Wait(Gap);
        Assert.Equal(scans + 1, r.Scans);
        Assert.True(r.ScanFull[^1]);
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        Assert.Equal(4, r.Snap.Library.Songs.Count);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-96]
    public void RegistryModInstalledMidSession_ModAdded_FullScanFollowsIt()
    {
        using var r = new ControllerRig();
        r.Registry.Name = "Muzik2";
        r.Start();
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        AddMuzik2(r);
        int scans = r.Scans;
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "muzik2", null)); // the editor's spelling may differ in case
        r.Wait(Gap);
        Assert.Equal(scans + 1, r.Scans);
        Assert.True(r.ScanFull[^1]);
        Assert.Equal("Muzik2", r.Config.SongModDirectories[0]);
        Assert.Equal(new[] { "Muzik2" }, r.Watcher.Watched);
        Assert.Equal(new FollowedMod("Muzik2", "Second Muzik", MainModOrigin.Registry), r.Snap.Following);
        Assert.Null(r.Snap.EditorNote);
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-17][EDGE-playback-plugin-97]
    public void V6TwoAutoPickedMods_RegistrySet_SecondModKept()
    {
        var config = new Configuration { SongModsChosen = false, SongModDirectories = ["Muzik", "Muzik2"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        r.Registry.Name = "Muzik2";
        r.Start();
        Assert.Equal(new[] { "Muzik2", "Muzik" }, r.Config.SongModDirectories);
        Assert.Equal(4, r.Snap.Library.Songs.Count);
    }

    [Fact] // [AC-playback-plugin-13][AC-playback-plugin-17][EDGE-playback-plugin-98]
    public void FullScan_DefaultAlreadyApplied_NoSave()
    {
        using var r = new ControllerRig();
        AddMuzik2(r);
        r.Registry.Name = "Muzik2";
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        int saves = r.Saves;
        r.Pen.PendingEvents = PenumbraEvents.ModsChanged;
        r.Wait(Gap + PlaybackController.SaveInterval.TotalSeconds);
        Assert.Equal(saves, r.Saves);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-86][EDGE-playback-plugin-101]
    public void ThrowingRegistrySource_PlaybackContinues()
    {
        var log = new FakeLog();
        var source = new RegistryMainModSource(log, () => true, (_, _) => throw new InvalidOperationException("odd registry"));
        using var r = new ControllerRig();
        r.BuildWith(source);
        r.Update(2);
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(70);
        Assert.Equal("b (00:01:00)", r.Pen.Selected("Muzik", "Love"));
        Assert.Contains(log.Lines, l => l.Text.Contains("unreadable (InvalidOperationException)"));
        Assert.All(log.Lines, l => Assert.Equal("Debug", l.Level));
        Assert.Single(log.Lines); // logged once, not every refresh
    }

    [Fact] // [AC-playback-plugin-14][AC-playback-plugin-17][EDGE-playback-plugin-102]
    public void HalfWrittenMainMod_NoRegistry_WatcherStays_RecoversOnNextSignal()
    {
        var config = new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik", "Muzik2"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        r.Start();
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        string file = Path.Combine(r.Mods.Root, "Muzik", "meta.json");
        string full = File.ReadAllText(file);
        File.WriteAllText(file, "{");          // mid-save: Muzik reads as no songs, fewer than Muzik2
        r.Watcher.Changed = true;
        r.Wait(Gap);
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        File.WriteAllText(file, full);
        r.Watcher.Changed = true;
        r.Wait(Gap);
        Assert.Equal(4, r.Snap.Library.Songs.Count);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-100]
    public void RegistryChangeSeenAtScanStart_ScanUpgradedToFull_NoSecondScan()
    {
        using var r = new ControllerRig();
        AddMuzik2(r);
        r.Start();
        r.Wait(1);
        r.Registry.Name = "Muzik2";
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        Assert.True(r.ScanFull[^1]); // a chosen-only rescan, upgraded because the editor's mod changed
        Assert.Equal("Muzik2", r.Config.SongModDirectories[0]);
        int scans = r.Scans;
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + Gap);
        Assert.Equal(scans, r.Scans);
    }

    // ---------------------------------------------------------------- v9: critique of v8

    private static void AddThird(ControllerRig r)
    {
        r.Mods.V4("Emotes", "Emote Sounds", Group("Bits", Off(), SongOption("e (00:00:05)", "e.scd")));
        r.Pen.List!["Emotes"] = "Emote Sounds";
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-17][EDGE-playback-plugin-104]
    public void NotChosen_ThreeSongModsInstalled_RegistrySet_ExistingDefaultsKept()
    {
        var config = new Configuration { SongModsChosen = false, SongModDirectories = ["Muzik", "Muzik2"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        AddThird(r);   // three song mods: AutoPick ticks none
        r.Registry.Name = "Muzik2";
        r.Start();
        Assert.Equal(new[] { "Muzik2", "Muzik" }, r.Config.SongModDirectories);
        Assert.Equal(4, r.Snap.Library.Songs.Count);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(1, r.Saves);
    }

    [Fact] // [AC-playback-plugin-14][AC-playback-plugin-17][EDGE-playback-plugin-105]
    public void NotChosen_MainModDeletedThenReAdded_FollowedAgain()
    {
        using var r = new ControllerRig();
        AddMuzik2(r);  // two song mods, both auto-picked
        r.Start();
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        string muzik = Path.Combine(r.Mods.Root, "Muzik"), aside = Path.Combine(r.Mods.Root, "aside");
        Directory.Move(muzik, aside);
        r.Pen.List!.Remove("Muzik");
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Deleted, "Muzik", null));
        r.Wait(Gap);
        Assert.Equal(new[] { "Muzik", "Muzik2" }, r.Config.SongModDirectories); // kept: Muzik2 is still installed
        Assert.Equal("Muzik2", r.Snap.Following!.Directory);
        Directory.Move(aside, muzik);
        r.Pen.List["Muzik"] = "Muzik Mod";
        int scans = r.Scans;
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "Muzik", null)); // the update re-installs it
        r.Wait(Gap);
        Assert.Equal(scans + 1, r.Scans);
        Assert.True(r.ScanFull[^1]);
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        Assert.Equal(4, r.Snap.Library.Songs.Count);
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-17][EDGE-playback-plugin-105][EDGE-playback-plugin-106]
    public void NotChosen_ThreeSongMods_MainModDeletedThenReAdded_BackInList()
    {
        var config = new Configuration { SongModsChosen = false, SongModDirectories = ["Muzik", "Muzik2"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        AddThird(r);   // three song mods: AutoPick ticks none, so the list stays as it was
        r.Start();
        Assert.Equal(new[] { "Muzik", "Muzik2" }, r.Config.SongModDirectories);
        string muzik = Path.Combine(r.Mods.Root, "Muzik"), aside = Path.Combine(r.Mods.Root, "aside");
        Directory.Move(muzik, aside);
        r.Pen.List!.Remove("Muzik");
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Deleted, "Muzik", null));
        r.Wait(Gap);   // Muzik2 is still installed, so the list is kept as it is
        Assert.Equal(new[] { "Muzik", "Muzik2" }, r.Config.SongModDirectories);
        Directory.Move(aside, muzik);
        r.Pen.List["Muzik"] = "Muzik Mod";
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "Muzik", null));
        r.Wait(Gap);
        Assert.Equal(new[] { "Muzik", "Muzik2" }, r.Config.SongModDirectories);   // the third mod never got ticked
        Assert.Equal("Muzik", r.Snap.Following!.Directory);
        Assert.Equal(new[] { "Muzik" }, r.Watcher.Watched);
        Assert.Contains(r.Snap.Library.Songs, s => s.Key.ModDirectory == "Muzik");
    }

    [Fact] // [AC-playback-plugin-14][AC-playback-plugin-17][EDGE-playback-plugin-105][EDGE-playback-plugin-106]
    public void NotChosen_OnlyListedModDeleted_AutoPickReplaces_ReAddedModComesBack()
    {
        var config = new Configuration { SongModsChosen = false, SongModDirectories = ["Muzik"] };
        using var r = new ControllerRig(config);
        AddMuzik2(r);
        r.Start();
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories);
        string muzik = Path.Combine(r.Mods.Root, "Muzik"), aside = Path.Combine(r.Mods.Root, "aside");
        Directory.Move(muzik, aside);
        r.Pen.List!.Remove("Muzik");
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Deleted, "Muzik", null));
        r.Wait(Gap);   // nothing listed is installed: AutoPick fills it
        Assert.Equal(new[] { "Muzik2" }, r.Config.SongModDirectories);
        Directory.Move(aside, muzik);
        r.Pen.List["Muzik"] = "Muzik Mod";
        r.Pen.ModEvents.Add(new ModEvent(ModEventKind.Added, "Muzik", null));
        r.Wait(Gap);
        Assert.Equal(new[] { "Muzik2", "Muzik" }, r.Config.SongModDirectories);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-107]
    public void ScanFaults_LoggedWithContext_FullScanRetried()
    {
        using var r = new ControllerRig();
        r.Start();
        int scans = r.Scans;
        r.FailNextScan = true;
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("Library scan failed: InvalidOperationException: disk"));
        Assert.Equal(scans + 1, r.Scans);
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        Assert.Equal(scans + 2, r.Scans);
        Assert.True(r.ScanFull[^1]);   // the retry keeps the full scope
    }

    [Fact] // [AC-playback-plugin-10][AC-playback-plugin-13][EDGE-playback-plugin-26]
    public void HeldSaves_NoWriteUntilDjEdit_AutoDefaultDoesNotRelease()
    {
        using var r = new ControllerRig { HoldSaves = true };
        r.Start();   // first run: AutoPick ticks the song mod, which makes the config dirty
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories);
        r.Wait(10);
        r.Controller.FlushConfig();
        Assert.Equal(0, r.SaveAttempts);
        r.Controller.Post(new Edit.SetDelay(3));   // a DJ edit, while already dirty from the default
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(1, r.Saves);
        r.Add("a (00:01:00)");
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(2, r.Saves);
    }

    [Fact] // [AC-playback-plugin-10][AC-playback-plugin-13][EDGE-playback-plugin-26]
    public void HeldSaves_NoOpDjEdit_DoesNotRelease()
    {
        using var r = new ControllerRig { HoldSaves = true };
        r.Start();   // AutoPick makes the config dirty; that must not count for the edits below
        Assert.Equal(new[] { "Muzik" }, r.Config.SongModDirectories);   // the AutoPick dirt really happened
        r.Controller.Post(new Edit.SetDelay(r.Config.SwitchDelaySeconds));   // same value
        r.Controller.Post(new Edit.SetPlayEmoteId(r.Config.PlayEmoteId));
        r.Controller.Post(new Edit.SetPlayEmoteEnabled(r.Config.PlayEmoteEnabled));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        r.Controller.FlushConfig();
        Assert.Equal(0, r.SaveAttempts);
    }
}
