using Dalamud.Interface;
using PicklesPlayback.Audio;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Headphone mode's row buttons and line (docs/design/headphone-mode.md).</summary>
public class PreviewViewModelTests
{
    private const string Root = "C:\\mods";
    internal readonly FakePreviewAudio Audio = new();
    internal readonly PreviewRunner Runner = new();
    internal readonly List<EditCommand> Posted = new();
    internal readonly SongPreview Preview;
    internal readonly PreviewViewModel Vm;

    public PreviewViewModelTests()
    {
        var (scd, _, _) = ScdFixtures.Wrap(VorbisFixture.Ogg(), ScdLayout.A);
        Preview = new SongPreview(Audio, new FakeLog(), Runner.Run, (_, _, _) => new PreviewRead(scd, PreviewFailure.None),
                                  a => { a(); return Task.CompletedTask; });
        Vm = new PreviewViewModel(Preview, Posted.Add);
    }

    internal static Song SongN(int n, SongFlag flags = SongFlag.None, bool scd = true)
    {
        string name = $"Song {n} - Test (00:00:01)";
        return new(new SongKey("M", "G", name), "M", SongNameParser.Parse(name), scd ? ["sound/bpmloop.scd"] : [], flags,
                   scd ? new Dictionary<string, string> { ["sound/bpmloop.scd"] = "s.scd" } : null);
    }

    internal static ControllerSnapshot Snap(int volume) =>
        new(PlaybackSnapshot.Initial, [], SongLibrary.Empty, default, default, null, false, [], [], 2f, TimeSpan.Zero, 0, 0, true, true,
            PreviewVolume: volume);

    internal void PlayNow(Song song)
    {
        Vm.Press(song, Root);
        Runner.RunAll();
        Vm.Frame(Snap(50));
    }

    [Fact] // [AC-headphone-mode-1]
    public void ButtonLabel_PlayAndStop_EndInPreviewId()
    {
        Assert.Equal(FontAwesomeIcon.Play.ToIconString() + "###preview", PreviewViewModel.ButtonLabel(false));
        Assert.Equal(FontAwesomeIcon.Stop.ToIconString() + "###preview", PreviewViewModel.ButtonLabel(true));
        Assert.EndsWith("###previewstop", PreviewViewModel.StopLabel());
    }

    [Fact] // [AC-headphone-mode-3]
    public void Button_ActiveSong_ShowsStopWithStopTip_OthersPlay()
    {
        PlayNow(SongN(1));
        Assert.Equal((true, true, Strings.Library.PreviewStopTip), Vm.Button(SongN(1), Root));
        Assert.Equal((false, true, Strings.Library.PreviewPlayTip), Vm.Button(SongN(2), Root));
        Vm.Press(SongN(1), Root);   // pressing Stop stops
        Assert.Equal(PreviewState.Idle, Preview.View.State);
        Assert.Equal((false, true, Strings.Library.PreviewPlayTip), Vm.Button(SongN(1), Root));
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-6][EDGE-headphone-mode-7]
    public void Button_NoScd_DisabledNoFileTip_NoRoot_DisabledNoRootTip_ActiveStaysStoppable()
    {
        Assert.Equal((false, false, Strings.Library.PreviewNoFileTip), Vm.Button(SongN(1, scd: false), Root));
        Assert.Equal((false, false, Strings.Library.PreviewNoRootTip), Vm.Button(SongN(1), null));
        PlayNow(SongN(2));
        Assert.Equal((true, true, Strings.Library.PreviewStopTip), Vm.Button(SongN(2), null));   // the root went: still stoppable
        Assert.Equal(PreviewState.Playing, Preview.View.State);
    }

    [Fact] // [EDGE-headphone-mode-22]
    public void Button_NotLoadedOrDuplicateName_Enabled()
    {
        Assert.True(Vm.Button(SongN(1, SongFlag.NotLoaded), Root).Enabled);
        Assert.True(Vm.Button(SongN(1, SongFlag.DuplicateName), Root).Enabled);
    }

    [Fact] // [AC-headphone-mode-5]
    public void Line_IdleLoadingPlayingFailed_TextToneAndStopEnabled()
    {
        Assert.Equal((Strings.Library.PreviewIdle, Tone.Info, false), Vm.Line());
        var song = SongN(1);
        Vm.Press(song, Root);
        Assert.Equal((string.Format(Strings.Library.PreviewLoadingFmt, song.Parsed.Base), Tone.Info, true), Vm.Line());
        Runner.RunAll();
        Vm.Frame(Snap(50));
        Assert.Equal((string.Format(Strings.Library.PreviewPlayingFmt, song.Parsed.Base), Tone.Ok, true), Vm.Line());
        Audio.Sounds[0].Failed = true;
        Vm.Frame(Snap(50));
        Assert.Equal((string.Format(Strings.Library.PreviewFailedFmt, song.Parsed.Base, Strings.Library.PreviewReasonPlaybackFailed), Tone.Warn, true),
                     Vm.Line());
        Vm.Stop();
        Assert.Equal((Strings.Library.PreviewIdle, Tone.Info, false), Vm.Line());
    }

    [Fact] // [AC-headphone-mode-7]
    public void Reason_EveryFailureHasItsOwnText()
    {
        var reasons = Enum.GetValues<PreviewFailure>().Where(f => f != PreviewFailure.None).Select(PreviewViewModel.Reason).ToList();
        Assert.Equal(reasons.Count, reasons.Distinct().Count());
        Assert.All(reasons, r => Assert.False(string.IsNullOrWhiteSpace(r)));
    }

    [Fact] // [AC-headphone-mode-5][EDGE-headphone-mode-16]
    public void Volume_DragAppliesLive_PostsOnceOnRelease_SyncsFromSnapshotWhenIdle()
    {
        Vm.Frame(Snap(30));
        Assert.Equal(30, Vm.Volume);
        PlayNow(SongN(1));
        Vm.VolumeChanged(70);
        Vm.Frame(Snap(30));   // dragging: the saved 30 doesn't pull it back, and the preview hears 70 now
        Assert.Equal(70, Vm.Volume);
        Assert.Equal(0.7f, Audio.Sounds[0].LastVolume);
        Vm.VolumeChanged(80);
        Assert.Empty(Posted);
        Vm.VolumeDeactivated(Snap(30));
        Assert.Equal(new EditCommand.SetPreviewVolume(80), Assert.Single(Posted));
        Vm.VolumeDeactivated(Snap(30));   // no second post without a new drag
        Assert.Single(Posted);
        Vm.Frame(Snap(80));
        Assert.Equal(80, Vm.Volume);
        Vm.VolumeChanged(500);
        Assert.Equal(100, Vm.Volume);
    }

    [Fact] // [EDGE-headphone-mode-16][EDGE-headphone-mode-20]
    public void Stop_EndsADragTheWindowClosedUnder_SliderFollowsSavedAgain()
    {
        Vm.Frame(Snap(30));
        Vm.VolumeChanged(70);   // mid-drag, the window closes (OnClose and EnterMini call Stop)
        Vm.Stop();
        Vm.Frame(Snap(30));
        Assert.Equal(30, Vm.Volume);
        Vm.VolumeDeactivated(Snap(30));
        Assert.Empty(Posted);
    }

    [Fact] // [AC-headphone-bgm-mute-2][EDGE-headphone-bgm-mute-11]
    public void VmStop_WindowCloseOrMini_RestoresMusic()
    {
        var music = new FakeGameMusic();
        var (scd, _, _) = ScdFixtures.Wrap(VorbisFixture.Ogg(), ScdLayout.A);
        var preview = new SongPreview(Audio, new FakeLog(), Runner.Run, (_, _, _) => new PreviewRead(scd, PreviewFailure.None),
                                      a => { a(); return Task.CompletedTask; }, music: music);
        var vm = new PreviewViewModel(preview, Posted.Add);
        vm.Press(SongN(1), Root);
        Runner.RunAll();
        vm.Frame(Snap(50));
        Assert.True(music.Muted);
        vm.Stop();   // what OnClose and EnterMini call
        Assert.False(music.Muted);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [EDGE-headphone-mode-5]
    public void Line_SongGoneFromLibrary_StillNamesItAndCanStop()
    {
        var song = SongN(9);
        PlayNow(song);
        // the library no longer has it (filtered, collapsed, removed): the line works from the preview alone
        var (text, _, stopEnabled) = Vm.Line();
        Assert.Contains(song.Parsed.Base, text);
        Assert.True(stopEnabled);
        Vm.Stop();
        Assert.Equal(PreviewState.Idle, Preview.View.State);
    }

    [Fact] // [AC-headphone-mode-9]
    public void PlayTip_SaysOtherPlayersDontHearIt()
    {
        Assert.Contains("Other players don't hear it", Strings.Library.PreviewPlayTip);
        Assert.Contains("queue keeps playing", Strings.Library.PreviewPlayTip);
        Assert.DoesNotContain("only you", Strings.Library.PreviewPlayTip, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // [AC-headphone-mode-2]
    public void NoPreview_ButtonsDisabled_NothingThrows()
    {
        var vm = new PreviewViewModel(null, Posted.Add);
        Assert.False(vm.Button(SongN(1), Root).Enabled);
        vm.Press(SongN(1), Root);
        vm.Frame(Snap(50));
        vm.Stop();
        Assert.Equal((Strings.Library.PreviewIdle, Tone.Info, false), vm.Line());
    }
}

/// <summary>Switches the global language table, so it runs with the other language-switch tests, alone.</summary>
[Collection("Localization switch")]
public class PreviewViewModelLanguageTests
{
    [Fact] // [EDGE-headphone-mode-25]
    public void Line_ReadsStringsAtCallTime_FollowsLanguageReload()
    {
        var t = new PreviewViewModelTests();
        t.PlayNow(PreviewViewModelTests.SongN(1));
        string english = t.Vm.Line().Text;
        try
        {
            PicklesLanguage.Use("de");
            string german = t.Vm.Line().Text;
            Assert.NotEqual(english, german);
            Assert.Equal(string.Format(LocalizationTests.Load("de")["Library.Preview.Playing.Fmt"].Message, PreviewViewModelTests.SongN(1).Parsed.Base), german);
        }
        finally { PicklesLanguage.Use("en"); }
        Assert.Equal(english, t.Vm.Line().Text);
    }
}
