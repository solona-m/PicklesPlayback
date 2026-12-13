using PicklesPlayback.Audio;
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
    /// <paramref name="preview"/> a preview starts, switches, ends and stops around every step. Returns everything the
    /// performed set did: Penumbra's calls, the playback states and the queue versions, frame by frame.
    /// </summary>
    private static (List<string> Calls, List<string> States, int Saves) RunSet(bool preview)
    {
        using var r = new ControllerRig();
        r.Start();
        var audio = new FakePreviewAudio();
        var runner = new PreviewRunner();
        var (scd, _, _) = ScdFixtures.Wrap(VorbisFixture.Ogg(), ScdLayout.A);
        var p = new SongPreview(audio, new FakeLog(), runner.Run, (_, _, _) => new PreviewRead(scd, PreviewFailure.None),
                                a => { a(); return Task.CompletedTask; });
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
            var song = r.Snap.Library.Get(r.Key(option))!;
            p.Toggle(song, song.Parsed.Base, r.Snap.ModRoot);
        }

        r.Add("a (00:01:00)", "b (00:01:00)");
        Frame();
        Press("c (00:01:00)");   // the DJ previews a song that isn't queued while the set starts
        r.Controller.Post(new Cmd.Play());
        Frame(4);
        Press("b (00:01:00)");   // and one that is queued next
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
