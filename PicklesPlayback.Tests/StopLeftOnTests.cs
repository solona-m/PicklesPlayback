using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>Stop turns off a song left on by a held redraw, a zone change, a logout or a closed window.</summary>
public class StopLeftOnTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)";
    private static readonly Cmd PlayCmd = new Cmd.Play(), NextCmd = new Cmd.Next(), StopCmd = new Cmd.Stop();

    private static EngineRig Playing(params string[] songs)
    {
        var r = new EngineRig(songs.Select(n => S(n)).ToArray());
        r.AddAll(songs);
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        return r;
    }

    private static void Away(EngineRig r, bool loggedOut = false)
    {
        r.Game.PlayerPresent = false;
        r.Game.LoggedIn = !loggedOut;
        r.Pen.Lookup = CollectionLookup.NoCharacter;
    }

    private static void Back(EngineRig r)
    {
        r.Game.PlayerPresent = r.Game.LoggedIn = true;
        r.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
    }

    private static int Removals(EngineRig r) => r.Pen.Calls.Count(c => c is "Restore" or "RestoreAll");

    [Fact] // [AC-cue-issues-1]
    public void HeldPlay_NoCharacter_Stop_RemovesAll_SongNeverRedrawn()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B);
        r.Frame(PlayCmd);
        Away(r);
        r.Wait(2);
        Assert.Equal(0, r.Pen.Redraws);
        r.Frame(StopCmd);
        Assert.Equal("Off", r.Selected);
        Assert.Empty(r.Pen.TemporaryMods);
        Back(r);
        r.Wait(3);
        Assert.Equal(1, r.Pen.Redraws);   // with the saved settings
        Assert.Equal((PlaybackState.Idle, "Off"), (r.Engine.State, r.Selected));
        Assert.False(r.Engine.SongLeftOn);
    }

    [Fact] // [AC-cue-issues-2]
    public void ClosedEnd_Stop_OneRemovalOneRedraw()
    {
        var r = Playing(A, B);
        r.WindowOpen = false;
        r.Wait(62);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.True(r.Engine.Snapshot().SongLeftOn);
        int redraws = r.Pen.Redraws, sets = r.SetCalls;
        r.Frame(StopCmd);
        r.Wait(3);
        Assert.Equal((1, redraws + 1, sets), (Removals(r), r.Pen.Redraws, r.SetCalls));
        Assert.Equal("Off", r.Selected);
        Assert.False(r.Engine.Snapshot().SongLeftOn);
    }

    [Fact] // [AC-cue-issues-3]
    public void Interrupted_Stop_RemovesThenRedraws_HeldWhileAbsent()
    {
        var r = Playing(A, B);
        Away(r);
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        int redraws = r.Pen.Redraws;
        r.Frame(StopCmd);
        Assert.Equal("Off", r.Selected);
        r.Wait(3);
        Assert.Equal(redraws, r.Pen.Redraws);
        Back(r);
        r.Wait(1);
        Assert.Equal((redraws + 1, PlaybackState.Idle), (r.Pen.Redraws, r.Engine.State));
    }

    [Fact] // [AC-cue-issues-4]
    public void LastSongEndsWhileAway_ActsAsStop()
    {
        var r = Playing(A);
        Away(r);
        r.Wait(65);
        Assert.True(r.Engine.TakeQueueEnd());
        Assert.True(r.Engine.Stopping);
        Assert.Equal((1, "Off"), (Removals(r), r.Selected));
        int redraws = r.Pen.Redraws;
        Back(r);
        r.Wait(1);
        Assert.Equal((redraws + 1, PlaybackState.Idle), (r.Pen.Redraws, r.Engine.State));

        // Back before the end: the removal and the redraw are never in one frame.
        r = Playing(A);
        Away(r);
        r.Frame();
        Back(r);
        for (int i = 0; i < 400 && !r.Engine.Stopping; i++)
        {
            redraws = r.Pen.Redraws;
            r.Clock.Advance(0.25);
            r.Frame();
        }
        Assert.True(r.Engine.Stopping);
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Frame();
        r.Frame();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Fact] // [AC-cue-issues-5]
    public void LogoutDuringSwitch_SettingsRemoved_NoSongAtLogin_PlayResumesIt()
    {
        var r = Playing(A, B);
        r.Wait(60.25);   // b is selected and waits the autoplay delay
        Assert.Equal((PlaybackState.Switching, B), (r.Engine.State, r.Selected));
        int redraws = r.Pen.Redraws;
        Away(r, loggedOut: true);
        r.Frame();
        Assert.Equal((PlaybackState.Interrupted, "Off"), (r.Engine.State, r.Selected));
        Assert.False(r.Engine.SongLeftOn);
        r.Wait(5);
        Back(r);
        r.Wait(5);
        Assert.Equal((redraws, 1), (r.Pen.Redraws, Removals(r)));
        r.Frame(PlayCmd);
        r.Wait(1);
        Assert.Equal((PlaybackState.Playing, B), (r.Engine.State, r.Selected));
    }

    [Fact] // [AC-cue-issues-6]
    public void AutoSwitchAway_WindowClosed_SettingsRemoved_PlayStartsSameSong()
    {
        var r = Playing(A, B);
        r.Wait(60.25);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
        Away(r);
        r.Wait(3);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);   // window open: held, as before
        r.WindowOpen = false;
        r.Frame();
        Assert.Equal((PlaybackState.Interrupted, "Off"), (r.Engine.State, r.Selected));
        int redraws = r.Pen.Redraws;
        Back(r);
        r.Wait(5);
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Frame(PlayCmd);
        r.Wait(1);
        Assert.Equal((PlaybackState.Playing, B), (r.Engine.State, r.Selected));
    }

    [Fact] // [EDGE-cue-issues-3]
    public void Idle_NothingLeftOn_StopNoCalls()
    {
        var r = EngineRig.Abc();
        r.AddAll(A);
        r.Frame(StopCmd);
        Assert.Empty(r.Pen.Calls);
        r.Frame(PlayCmd);
        r.Frame();
        r.Frame(StopCmd);
        r.Wait(1);
        int calls = r.Pen.Calls.Count;
        r.Frame(StopCmd);
        r.Wait(1);
        Assert.Equal(calls, r.Pen.Calls.Count);
    }

    [Theory] // [EDGE-cue-issues-4]
    [InlineData(true)]
    [InlineData(false)]
    public void EndWhileAway_SongsLeftOrClosed_NoWrites(bool songsLeft)
    {
        var r = songsLeft ? Playing(A, B) : Playing(A);
        r.WindowOpen = songsLeft;
        Away(r);
        r.Frame();
        int calls = r.Pen.Calls.Count;
        r.Wait(70);
        Back(r);
        r.Wait(5);
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Equal(calls, r.Pen.Calls.Count);
        Assert.True(r.Engine.SongLeftOn);
    }

    [Fact] // [EDGE-cue-issues-5]
    public void LogoutDuringSilence_NoRedrawAtLogin()
    {
        var r = Playing(A, B);
        r.Frame(StopCmd);
        Away(r, loggedOut: true);
        int redraws = r.Pen.Redraws;
        r.Frame();
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.True(r.Engine.TakeSilenceLost());
        Assert.False(r.Engine.SongLeftOn);
        Back(r);
        r.Wait(3);
        Assert.Equal(redraws, r.Pen.Redraws);
    }

    [Fact] // [EDGE-cue-issues-6]
    public void CommandHeld_Closed_StillRedraws()
    {
        var r = Playing(A, B);
        r.Frame(NextCmd);
        r.WindowOpen = false;
        Away(r);
        r.Wait(3);
        int redraws = r.Pen.Redraws;
        Back(r);
        r.Wait(1);
        Assert.Equal((redraws + 1, PlaybackState.Playing, B), (r.Pen.Redraws, r.Engine.State, r.Selected));
    }

    [Fact] // [EDGE-cue-issues-7]
    public void SilenceRedrawFails_StillLeftOn()
    {
        var r = Playing(A, B);
        r.Pen.RedrawOk = false;
        r.Frame(StopCmd);
        r.Wait(1);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.True(r.Engine.SongLeftOn);
        Assert.True(r.Engine.TakeSilenceLost());
        r.Pen.RedrawOk = true;
        r.Frame(StopCmd);
        r.Wait(1);
        Assert.False(r.Engine.SongLeftOn);
    }

    [Fact] // [EDGE-cue-issues-35]
    public void InterruptedFromSwitch_NeverEndsQueue()
    {
        var r = Playing(A, B);
        r.Wait(60.25);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
        Away(r, loggedOut: true);
        r.Frame();
        Back(r);
        int calls = r.Pen.Calls.Count;
        r.Wait(130);
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Equal(calls, r.Pen.Calls.Count);
        Assert.False(r.Engine.TakeQueueEnd());
    }

    [Fact] // [EDGE-cue-issues-37]
    public void PartlyAcceptedSwitch_StopCleans()
    {
        var r = EngineRig.Abc();
        r.AddAll(A);
        r.Pen.Mods["M"] = new ModState(false, Sel(("P", "Off"), ("Q", "Off")));
        r.Pen.FailSetOption[A] = 5;   // the mod is enabled, then the song is refused
        r.Frame(PlayCmd);
        r.Wait(1);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.True(r.Engine.SongLeftOn);
        r.Frame(StopCmd);
        r.Wait(1);
        Assert.Empty(r.Pen.TemporaryMods);
        Assert.False(r.Engine.SongLeftOn);
    }

    [Fact] // [EDGE-cue-issues-38]
    public void LogoutRemovalRefused_StillLeftOn()
    {
        var r = Playing(A, B);
        r.Wait(60.25);
        r.Pen.FailRestore = 19;
        Away(r, loggedOut: true);
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.True(r.Engine.SongLeftOn);
        r.Pen.FailRestore = null;
        Back(r);
        r.Frame(StopCmd);
        r.Wait(1);
        Assert.Equal("Off", r.Selected);
        Assert.False(r.Engine.SongLeftOn);
    }
}
