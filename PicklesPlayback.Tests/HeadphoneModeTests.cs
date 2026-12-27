using PicklesPlayback.Audio;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Support;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Headphone mode never reaches the queue, the engine or Penumbra (docs/design/headphone-mode.md).</summary>
public class HeadphoneModeTests
{
    /// <summary>
    /// A set: two songs queued and played to the autoplay switch, with Next and Stop on the way. With
    /// <paramref name="preview"/> a preview starts, switches, ends and stops around every step (with
    /// <paramref name="fromQueue"/>, from the queue rows' buttons, the playing song's too). Returns everything the
    /// performed set did: Penumbra's calls, the playback states and the queue versions, frame by frame.
    /// </summary>
    private static (List<string> Calls, List<string> States, int Saves) RunSet(bool preview, bool fromQueue = false)
    {
        using var r = new ControllerRig();
        r.Start();
        var audio = new FakePreviewAudio();
        var runner = new PreviewRunner();
        var (scd, _, _) = ScdFixtures.Wrap(VorbisFixture.Ogg(), ScdLayout.A);
        var p = new SongPreview(audio, new FakeLog(), runner.Run, (_, _, _) => new PreviewRead(scd, PreviewFailure.None),
                                a => { a(); return Task.CompletedTask; });
        var vm = new PreviewViewModel(p, r.Controller.Post);
        int pressed = 0;
        var states = new List<string>();
        void Frame(int n = 1)
        {
            for (int i = 0; i < n; i++)
            {
                r.Update();
                if (preview) { runner.RunAll(); p.Update(50); }
                var s = r.Snap;
                states.Add($"{s.Playback.State} {s.Playback.CurrentEntryId != null} {s.Playback.Song?.Key.OptionName} q{r.Controller.Queue.Version}");
            }
        }
        void Press(string option)
        {
            if (!preview) return;
            if (fromQueue && r.Snap.Queue.FirstOrDefault(q => q.Key.Equals(r.Key(option))) is { } row)
            {
                vm.PressQueue(row, r.Snap.ModRoot);
                Assert.Equal(row.Key, p.View.Key);   // it really loads
                pressed++;
                return;
            }
            var song = r.Snap.Library.Get(r.Key(option))!;
            p.Toggle(song, song.Parsed.Base, r.Snap.ModRoot);
        }

        r.Add("a (00:01:00)", "b (00:01:00)");
        Frame();
        Press("c (00:01:00)");   // the DJ previews a song that isn't queued while the set starts
        r.Controller.Post(new Cmd.Play());
        Frame(4);
        Press("b (00:01:00)");   // and one that is queued next
        if (fromQueue) { Assert.True(r.Snap.Queue[0].IsCurrent); Press("a (00:01:00)"); }   // the one being performed
        for (int t = 0; t < 70 * 4; t++) { r.Clock.Advance(0.25); Frame(); }   // past a's end: autoplay switches to b
        if (preview) audio.Sounds[^1].Finished = true;   // the preview ends by itself
        Frame(2);
        Press("a (00:01:00)");
        r.Controller.Post(new Cmd.Next());
        Frame(4);
        if (preview) p.Stop();
        r.Controller.Post(new Cmd.Stop());
        Frame(8);
        p.Dispose();
        if (preview && fromQueue) Assert.Equal(3, pressed);
        return (r.Pen.Calls.ToList(), states, r.Saves);
    }

    [Fact] // [AC-headphone-mode-2][EDGE-headphone-mode-21]
    public void Preview_DuringPlayback_LeavesEngineAndPenumbraUntouched()
    {
        var control = RunSet(preview: false);
        var withPreview = RunSet(preview: true);
        Assert.Contains("Redraw", control.Calls);                 // the set really played and switched
        Assert.Contains(control.States, s => s.Contains("b (00:01:00)"));
        Assert.Equal(control.Calls, withPreview.Calls);           // the same Penumbra calls, in the same order
        Assert.Equal(control.States, withPreview.States);         // the same playback, frame for frame
        Assert.Equal(control.Saves, withPreview.Saves);
    }

    [Fact] // [AC-headphone-queue-1][EDGE-headphone-queue-6]
    public void QueuePreview_DuringPlayback_LeavesEngineAndPenumbraUntouched()
    {
        var control = RunSet(preview: false);
        var withPreview = RunSet(preview: true, fromQueue: true);
        Assert.Contains(control.States, s => s.Contains("b (00:01:00)"));
        Assert.Equal(control.Calls, withPreview.Calls);
        Assert.Equal(control.States, withPreview.States);
        Assert.Equal(control.Saves, withPreview.Saves);
    }

    private static (SongPreview Preview, PreviewViewModel Vm, PreviewRunner Runner) Headphones(ControllerRig r)
    {
        var runner = new PreviewRunner();
        var (scd, _, _) = ScdFixtures.Wrap(VorbisFixture.Ogg(), ScdLayout.A);
        var p = new SongPreview(new FakePreviewAudio(), new FakeLog(), runner.Run, (_, _, _) => new PreviewRead(scd, PreviewFailure.None),
                                a => { a(); return Task.CompletedTask; });
        return (p, new PreviewViewModel(p, r.Controller.Post), runner);
    }

    private static (bool Stop, bool Enabled, string Tip) Button(PreviewViewModel vm, ControllerSnapshot s, int row) =>
        vm.QueueButton(s.Queue[row], s.ModRoot, s.LibraryLoaded, s.Scanning);

    [Fact] // [EDGE-headphone-queue-12]
    public void QueueRows_CarryTheLibrarysSong_NullWhenMissing_NewAfterRescan()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Update();
        var (p, vm, runner) = Headphones(r);
        var before = r.Snap.Queue[0].Song;
        Assert.NotNull(before);
        Assert.Same(r.Snap.Library.Get(r.Key("a (00:01:00)")), before);
        vm.PressQueue(r.Snap.Queue[0], r.Snap.ModRoot);
        runner.RunAll();
        vm.Frame(r.Snap);

        // the mod is read again without b
        r.Mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off(), ModFixtures.SongOption("a (00:01:00)", "a.scd"),
                                                          ModFixtures.SongOption("c (00:01:00)", "c.scd")));
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(4);
        Assert.NotSame(before, r.Snap.Queue[0].Song);
        Assert.Same(r.Snap.Library.Get(r.Key("a (00:01:00)")), r.Snap.Queue[0].Song);
        Assert.True(Button(vm, r.Snap, 0).Stop);   // the same key: still the one playing
        Assert.Null(r.Snap.Queue[1].Song);
        var gone = Button(vm, r.Snap, 1);
        Assert.False(gone.Enabled);
        Assert.Equal(QueueViewModel.RowReason(r.Snap.Queue[1]), gone.Tip);
        p.Dispose();
    }

    [Fact] // [AC-headphone-queue-4][EDGE-headphone-queue-2]
    public void QueueButton_BeforeTheFirstScanIsApplied_SaysReading_ThenPlayable()
    {
        var config = new Configuration();
        config.SavedQueues.Add(new SavedQueue { Name = "Friday", Items = [new QueueItemData { ModDirectory = "Muzik", GroupName = "Love", OptionName = "a (00:01:00)" }] });
        using var r = new ControllerRig(config);
        r.Build();
        r.Controller.Post(new Edit.LoadQueue("Friday"));
        r.Update();
        var s = r.Snap;
        Assert.True(s is { Scanning: true, LibraryLoaded: false, ModRoot: null } && s.Queue.Count == 1, "the first scan runs, not applied yet");
        var (p, vm, _) = Headphones(r);
        Assert.Equal((false, false, Strings.Main.ReadingSongMods), Button(vm, s, 0));
        r.Update(2);
        Assert.Equal((false, true, Strings.Library.PreviewPlayTip), Button(vm, r.Snap, 0));
        p.Dispose();
    }

    [Fact] // [EDGE-headphone-queue-9]
    public void QueueEntryRemovedMovedOrCleared_PreviewPlaysOn_LineStops()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Update();
        var (p, vm, runner) = Headphones(r);
        var row = r.Snap.Queue[0];
        vm.PressQueue(row, r.Snap.ModRoot);
        runner.RunAll();
        foreach (Edit edit in new Edit[] { new Edit.MoveEntryTo(row.EntryId, 2), new Edit.RemoveEntry(row.EntryId), new Edit.ClearQueue() })
        {
            r.Controller.Post(edit);
            r.Update();
            vm.Frame(r.Snap);
            Assert.Equal(PreviewState.Playing, p.View.State);
            Assert.True(vm.Line().StopEnabled);
        }
        Assert.Empty(r.Snap.Queue);
        Assert.Contains(row.Song!.Parsed.Base, vm.Line().Text);
        vm.Stop();
        Assert.Equal(PreviewState.Idle, p.View.State);
        p.Dispose();
    }

    [Fact] // [AC-headphone-mode-2][AC-headphone-mode-5][EDGE-headphone-mode-16]
    public void SetPreviewVolume_SetsConfigAndSnapshot_NoQueueOrPenumbraChange()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Update();
        Assert.Equal(Configuration.DefaultPreviewVolume, r.Snap.PreviewVolume);
        int calls = r.Pen.Calls.Count, version = r.Controller.Queue.Version;
        var state = r.Snap.Playback.State;
        r.Controller.Post(new Edit.SetPreviewVolume(80));
        r.Update();
        Assert.Equal(80, r.Config.PreviewVolume);
        Assert.Equal(80, r.Snap.PreviewVolume);
        r.Controller.Post(new Edit.SetPreviewVolume(250));
        r.Update();
        Assert.Equal(100, r.Snap.PreviewVolume);
        r.Controller.Post(new Edit.SetPreviewVolume(-5));
        r.Update();
        Assert.Equal(0, r.Snap.PreviewVolume);
        Assert.Equal(calls, r.Pen.Calls.Count);
        Assert.Equal(version, r.Controller.Queue.Version);
        Assert.Equal(state, r.Snap.Playback.State);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.True(r.Saves > 0);   // saved with the settings
    }

    [Fact] // [AC-headphone-mode-5][EDGE-headphone-mode-16]
    public void PreviewVolume_Default50_ClampedTo0To100()
    {
        var c = new Configuration();
        Assert.Equal(50, c.PreviewVolume);
        c.PreviewVolume = 250;
        c.Clamp();
        Assert.Equal(100, c.PreviewVolume);
        c.PreviewVolume = -5;
        c.Clamp();
        Assert.Equal(0, c.PreviewVolume);
        Assert.Equal(37, Configuration.ClampPreviewVolume(37));
    }
}
