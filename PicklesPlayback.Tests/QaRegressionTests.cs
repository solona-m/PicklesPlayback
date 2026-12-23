using PicklesPlayback.Gui;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Regressions for the adversarial QA pass on the Cue-cumber branch.</summary>
public class QaRegressionTests
{
    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-15]
    public void StopDuringPendingRetry_WhilePlaying_StaysStopped()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(new Cmd.Play());
        r.Frame();
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Frame(new Cmd.Next());   // b fails: retry waits for the next frame
        r.Frame(new Cmd.Stop());
        r.Wait(5);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal("Off", r.Selected);
    }

    [Fact] // [AC-playback-plugin-7][AC-playback-plugin-20][EDGE-playback-plugin-120]
    public void StopDuringPendingRetry_FromIdle_NothingPlays_NoEmoteArm()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Pen.FailSetOption["a (00:01:00)"] = 5;
        r.Frame(new Cmd.Play());
        r.Frame(new Cmd.Stop());
        r.Wait(5);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(0, r.Pen.Redraws);
        Assert.False(r.Engine.TakePlayStart());
    }

    [Fact] // [EDGE-playback-plugin-124]
    public void PendingRetry_DroppedWhilePenumbraAway_NeverResumesAlone()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Pen.FailSetOption["a (00:01:00)"] = 5;
        r.Frame(new Cmd.Play());
        r.Pen.Status = PenumbraStatus.Missing;
        r.Wait(10);
        r.Pen.Status = PenumbraStatus.Available;
        r.Wait(3);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(0, r.Pen.Redraws);
    }

    [Fact] // [EDGE-playback-plugin-15][EDGE-playback-plugin-20]
    public void RetryAnchorRemoved_RetriesAfterCurrentSong()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(new Cmd.Play());
        r.Frame();
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Frame(new Cmd.Next());
        r.Queue.Remove(ids[1], r.Engine.CurrentEntryId);
        r.Frame();
        Assert.False(r.Engine.Stopping);
        Assert.Equal("c (00:01:00)", r.Selected);
    }

    [Fact] // [AC-playback-plugin-1][AC-playback-plugin-7]
    public void TransportCommand_ClearsStaleEditMessage_PlaybackErrorShows()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Update();
        r.Controller.Post(new Edit.SaveQueueAs("set", false));
        r.Update();
        Assert.NotNull(r.Snap.EditMessage);
        r.Controller.Post(new Cmd.Play());
        r.Update(2);
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Controller.Post(new Cmd.Next());
        r.Update();
        Assert.Null(r.Snap.EditMessage);
        Assert.NotNull(r.Snap.Playback.Message);
        Assert.Equal(r.Snap.Playback.Message, QueueViewModel.MessageText(r.Snap));
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-3]
    public void AddSelected_CountsShownOnly_HiddenPicksStaySelected()
    {
        using var r = new ControllerRig();
        r.Start();
        var lib = r.Snap.Library;
        var posted = new List<EditCommand>();
        var vm = new LibraryViewModel(posted.Add);
        foreach (var s in lib.Songs) vm.ToggleSelected(s.Key, true);
        Assert.Equal(3, vm.Selected.Count);
        vm.SetName("b");
        Assert.Equal(1, vm.SelectedShown(lib));
        vm.AddSelected(lib);
        Assert.Single(Assert.IsType<Edit.AddToQueue>(Assert.Single(posted)).Keys);
        Assert.Equal(2, vm.Selected.Count);   // a and c were hidden: still picked
        Assert.Equal(0, vm.SelectedShown(lib));
    }

    [Fact] // [AC-playback-plugin-29][EDGE-end-as-stop-4]
    public void StopDuringEndOfQueueSilence_NoSecondStop()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Update();
        r.Controller.Post(new Cmd.Play());
        r.Update(2);
        r.Wait(2);
        Assert.Single(r.Emote.Played);
        r.Wait(58);   // a ends: the queue ran out, Off is selected and its redraw is due next frame
        Assert.True(r.Snap.Playback.Stopping);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        r.Wait(5);   // past the silence redraw, the Stop emote's settle and its give-up
        Assert.Equal(new ushort[] { 101, 7 }, r.Emote.Played);   // one Bow, for the queue's end
        Assert.Equal(new ushort[] { 101 }, r.Emote.Stopped);   // the dance is ended once
        Assert.Single(r.Pen.Calls, c => c == "Restore");   // [EDGE-stop-removes-temp-14]
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
    }

    [Theory] // [AC-playback-plugin-2][AC-playback-plugin-19]
    [InlineData("Weird ## name")]
    [InlineData("A ### B")]
    [InlineData("####")]
    [InlineData("F#")]
    [InlineData("a##")]
    [InlineData("plain")]
    public void Label_WholeTextStaysVisible_BeforeAnyIdSuffix(string text)
    {
        var label = LibraryViewModel.Label(text);
        Assert.Equal(label.Length, (label + "##row").IndexOf("##", StringComparison.Ordinal));   // ImGui shows up to the first ##
        Assert.Equal(text.Count(c => c == '#'), label.Count(c => c == '#'));                      // every # survives
        if (!text.Contains('#')) Assert.Equal(text, label);
    }

    [Fact] // [AC-playback-plugin-26]
    public void LibraryMenu_OnSelection_KeepsHiddenPicks()
    {
        using var r = new ControllerRig();
        r.Start();
        var lib = r.Snap.Library;
        var posted = new List<EditCommand>();
        var vm = new LibraryViewModel(posted.Add);
        foreach (var song in lib.Songs) vm.ToggleSelected(song.Key, true);
        vm.SetName("b");
        var shown = lib.Songs.First(x => x.Key.OptionName.StartsWith("b"));
        vm.OpenMenu(new LibraryRow(LibraryViewModel.FolderKeyOf(shown.Key), shown.Parsed.Base, 1, true, shown));
        vm.QueueNext(lib);
        Assert.Single(Assert.IsType<Edit.QueueNext>(Assert.Single(posted)).Keys);
        Assert.Equal(2, vm.Selected.Count);
    }

    [Fact] // [AC-playback-plugin-12]
    public void Controller_NinthSongMod_RefusalReachesSettings()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Controller.Post(new Edit.SetSongMods(Enumerable.Range(0, Configuration.MaxSongMods + 1).Select(i => "m" + i).ToList()));
        r.Update();
        Assert.Equal(Messages.TooManySongMods(Configuration.MaxSongMods), SettingsViewModel.SongModMessage(r.Snap));
    }

    [Fact] // [AC-playback-plugin-12]
    public void SongModCapRefusal_ShownInSettings_OtherMessagesNot()
    {
        var s = ControllerSnapshot.Initial with { EditMessage = Messages.TooManySongMods(Configuration.MaxSongMods) };
        Assert.Equal(s.EditMessage, SettingsViewModel.SongModMessage(s));
        Assert.Null(SettingsViewModel.SongModMessage(s with { EditMessage = "Saved 'set'." }));
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "SettingsWindow.cs"));
        Assert.Contains("SettingsViewModel.SongModMessage(s)", src);
    }
}
