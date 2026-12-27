using PicklesPlayback.Emotes;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using static PicklesPlayback.Tests.Support.ModFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>When autoplay runs out of songs with the window open, it acts as if Stop was pressed: Off at once, then the On Stop emote.</summary>
public class EndAsStopTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)";
    private const ushort StepDance = 101, Bow = 7;
    private static readonly Cmd PlayCmd = new Cmd.Play(), NextCmd = new Cmd.Next(), StopCmd = new Cmd.Stop();

    private static bool IsWrite(string call) => FakePenumbra.IsPenumbraWrite(call) || call == "Redraw";
    private static List<string> Writes(FakePenumbra pen, int mark) => pen.Calls.Skip(mark).Where(IsWrite).ToList();
    private static IEnumerable<string> Debug(ControllerRig r) => r.Log.Lines.Where(l => l.Level is "Debug" or "Info").Select(l => l.Text);
    private static string Line(ushort id, string reason) => $"[Pickles] Stop emote {id} skipped: {reason}.";

    // ------------------------------------------------------------------ engine helpers (times assume startedAt = 0)

    /// <summary>Play the first entry and let it redraw: Playing from t = 0.</summary>
    private static EngineRig Playing(params string[] songs)
    {
        var r = new EngineRig(songs.Select(n => S(n)).ToArray());
        r.AddAll(songs);
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        return r;
    }

    private static void UntilQueueEnd(EngineRig r)
    {
        for (int i = 0; i < 2000 && !r.Engine.Stopping; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.True(r.Engine.Stopping);
    }

    private static void UntilIdle(EngineRig r)
    {
        for (int i = 0; i < 2000 && r.Engine.State != PlaybackState.Idle; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    private static void UntilFailed(EngineRig r, int index)
    {
        for (int i = 0; i < 2000 && r.Queue.Entries[index].Status != EntryStatus.Failed; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.Equal(EntryStatus.Failed, r.Queue.Entries[index].Status);
    }

    // ------------------------------------------------------------------ controller helpers

    /// <summary>A rig with the given songs queued (a, b, c by default), playing the first and dancing from t = 0.</summary>
    private static ControllerRig Dancing(string[]? songs = null, Action<ControllerRig>? setup = null)
    {
        var r = new ControllerRig();
        setup?.Invoke(r);
        r.Start();
        r.Add(songs ?? new[] { A });
        r.Update();
        r.Controller.Post(PlayCmd);
        r.Update(2);   // select, then redraw: playing from now
        r.Wait(2);
        return r;
    }

    private static void UntilQueueEnd(ControllerRig r)
    {
        for (int i = 0; i < 2000 && !r.Snap.Playback.Stopping; i++) { r.Clock.Advance(0.25); r.Update(); }
        Assert.True(r.Snap.Playback.Stopping);
    }

    private static void UntilIdle(ControllerRig r)
    {
        for (int i = 0; i < 2000 && r.Snap.Playback.State != PlaybackState.Idle; i++) { r.Clock.Advance(0.25); r.Update(); }
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
    }

    private static void UntilFailed(ControllerRig r, int index)
    {
        for (int i = 0; i < 2000 && r.Snap.Queue[index].Status != EntryStatus.Failed; i++) { r.Clock.Advance(0.25); r.Update(); }
        Assert.Equal(EntryStatus.Failed, r.Snap.Queue[index].Status);
    }

    // ------------------------------------------------------------------ engine

    [Fact] // [AC-end-as-stop-1][AC-stop-removes-temp-2]
    public void Engine_LastSongEnds_RestoresAtOnce_RedrawNextFrame_IdleNoMessage()
    {
        var r = Playing(A);
        var a = r.Queue.Entries[0].EntryId;
        r.Wait(60);
        Assert.Single(r.Pen.Calls, c => c == "Restore");
        Assert.Equal("Off", r.Selected);
        Assert.True(r.Engine.Stopping);
        Assert.Equal(1, r.Pen.Redraws);
        Assert.True(r.Engine.TakeQueueEnd());
        Assert.False(r.Engine.TakeQueueEnd());   // one-shot
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Null(r.Engine.Message);
        Assert.Equal(a, r.Engine.LastPlayedEntryId);
    }

    [Fact] // [AC-end-as-stop-1]
    public void Engine_TwoSongs_AutoplayStillWaitsDelay_EndDoesNot()
    {
        var r = Playing(A, B);
        r.Wait(60);   // a ends: b selected, its redraw waits the 2 s delay
        Assert.Equal((B, 1), (r.Selected, r.Pen.Redraws));
        Assert.False(r.Engine.TakeQueueEnd());
        r.Wait(1.75);
        Assert.Equal(1, r.Pen.Redraws);
        r.Wait(0.25);
        Assert.Equal(2, r.Pen.Redraws);   // b playing from t = 62
        r.Wait(60);   // b ends: the queue ran out
        Assert.Equal(("Off", 2), (r.Selected, r.Pen.Redraws));
        Assert.True(r.Engine.TakeQueueEnd());
        r.Frame();
        Assert.Equal(3, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [AC-end-as-stop-5]
    public void Engine_ClosedAtLastSongEnd_NoQueueEnd()
    {
        var r = Playing(A);
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        for (int i = 0; i < 260; i++)
        {
            r.Clock.Advance(0.25);
            r.Frame();
            Assert.False(r.Engine.TakeQueueEnd());
        }
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal((PlaybackState.Idle, Messages.StoppedWhileClosed), (r.Engine.State, r.Engine.Message));
    }

    [Theory] // [EDGE-end-as-stop-1]
    [InlineData(10)]
    [InlineData(0)]
    public void Engine_QueueEnd_IgnoresDelay_Theory(int delaySeconds)
    {
        var r = Playing(A);
        r.Delay = TimeSpan.FromSeconds(delaySeconds);
        r.Wait(60);
        Assert.Equal(("Off", 1), (r.Selected, r.Pen.Redraws));   // never the same frame
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [EDGE-end-as-stop-3][AC-stop-removes-temp-3]
    public void Engine_QueueEnd_NoOffOption_RestoresAndRedraws_FlagRaised()
    {
        var r = new EngineRig(S(A));
        r.Library = Lib(Mod("M", G("M", "P", S(A), S("other (00:01:00)"))));
        r.AddAll(A);
        r.Frame(PlayCmd);
        r.Frame();
        int redraws = r.Pen.Redraws;
        UntilIdle(r);   // no Off option needed: the temporary settings are removed
        Assert.Null(r.Engine.Message);
        Assert.Single(r.Pen.Calls, c => c == "Restore");
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.True(r.Engine.TakeQueueEnd());
    }

    [Fact] // [EDGE-end-as-stop-4]
    public void Engine_StopOnSongEndFrame_OneRestore_NoQueueEndFlag()
    {
        var r = Playing(A);
        r.Wait(59.75);
        r.Clock.Advance(0.25);
        r.Frame(StopCmd);   // the song's end frame: Stop applies first
        Assert.Single(r.Pen.Calls, c => c == "Restore");   // [EDGE-stop-removes-temp-13]
        Assert.False(r.Engine.TakeQueueEnd());
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Single(r.Pen.Calls, c => c == "Restore");
    }

    [Fact] // [EDGE-end-as-stop-9]
    public void Engine_AutoplayRetryAtEnd_ClosedBeforeRetry_NoQueueEnd()
    {
        var r = Playing(A, B, C);
        r.Frame(new Cmd.Play(r.Queue.Entries[1].EntryId));   // b, then c is last
        r.Frame();
        r.Pen.FailSetOption[C] = 5;
        UntilFailed(r, 2);   // b ends; autoplay's attempt on c fails, its retry is due next frame
        Assert.False(r.Engine.TakeQueueEnd());
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Wait(5);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.False(r.Engine.TakeQueueEnd());
        Assert.Equal((PlaybackState.Idle, Messages.StoppedWhileClosed), (r.Engine.State, r.Engine.Message));
    }

    [Fact] // [EDGE-end-as-stop-11]
    public void Engine_NextOnLast_RestoresAtOnce_NoQueueEndFlag()
    {
        var r = Playing(A);
        r.Frame(NextCmd);
        Assert.Equal("Off", r.Selected);
        Assert.False(r.Engine.TakeQueueEnd());
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [EDGE-end-as-stop-12]
    public void Engine_QueueEnd_SnapshotLikeStop()
    {
        var r = Playing(A);
        r.Wait(60);
        var s = r.Engine.Snapshot();
        Assert.True(s.Stopping);
        Assert.Equal(TimeSpan.Zero, s.RedrawIn);
        Assert.Null(s.Message);
        Assert.Null(s.Song);
        r.Frame();
        s = r.Engine.Snapshot();
        Assert.Equal(PlaybackState.Idle, s.State);
        Assert.Null(s.Message);
        Assert.Null(s.Song);
    }

    // ------------------------------------------------------------------ controller

    [Fact] // [AC-end-as-stop-2]
    public void Controller_QueueRunsOutWhileDancing_DanceEnded_BowOneSecondAfterSilenceRedraw()
    {
        using var r = Dancing();
        r.Emote.BusyAtStop = true;   // the emote waits for after the redraw
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        int isDoing = r.Emote.IsDoingCalls;
        int redraws = r.Pen.Redraws;
        UntilQueueEnd(r);
        Assert.Equal(isDoing + 2, r.Emote.IsDoingCalls);   // checked at the queue's end, before the redraw
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Clock.Advance(StopEmote.EffectStop.TotalSeconds);
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);   // the silence redraw, once the dance's effects could stop
        r.Wait(0.75);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        r.Wait(0.5);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(10);
        Assert.Equal(2, r.Emote.Played.Count);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
    }

    [Fact] // [AC-end-as-stop-3]
    public void Controller_QueueRunsOut_StopEmoteOff_LocalStopAtOnce_NoBow()
    {
        using var r = Dancing(setup: x => x.Config.StopEmoteEnabled = false);
        int isDoing = r.Emote.IsDoingCalls;
        UntilQueueEnd(r);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(7);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Equal(isDoing, r.Emote.IsDoingCalls);
    }

    [Fact] // [AC-end-as-stop-3]
    public void Controller_QueueRunsOut_BowNotUnlocked_DanceStillEnded()
    {
        using var r = Dancing(setup: x => x.Emote.UnlockedFor = id => id != Bow);
        UntilQueueEnd(r);
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(1.75);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Contains(Line(Bow, "not unlocked"), Debug(r));
    }

    [Fact] // [AC-end-as-stop-4]
    public void Controller_AutoplayChainAllFail_BowAfterSilenceRedraw_MessageAllFailed()
    {
        using var r = Dancing(new[] { A, B });
        r.Pen.FailSetOption[B] = 5;
        UntilQueueEnd(r);
        r.Update();
        r.Wait(1.75);   // the dance's effects stop (0.5 s), the redraw, then the settle
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Equal((PlaybackState.Idle, Messages.AllFailed), (r.Snap.Playback.State, r.Snap.Playback.Message));
    }

    [Fact] // [AC-end-as-stop-5]
    public void Controller_ClosedAtLastSongEnd_NoWrite_NoBow_NoLocalStop_DanceKept()
    {
        using var r = Dancing();
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count, isDoing = r.Emote.IsDoingCalls;
        r.Wait(65);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal(A, r.Pen.Selected("Muzik", "Love"));
        Assert.Equal((PlaybackState.Idle, Messages.StoppedWhileClosed), (r.Snap.Playback.State, r.Snap.Playback.Message));
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
        Assert.Equal(isDoing, r.Emote.IsDoingCalls);
        r.WindowOpen = true;
        r.Controller.Post(StopCmd);   // the song was left on, so this Stop is a real one
        r.Wait(4);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
    }

    [Fact] // [EDGE-end-as-stop-2]
    public void Controller_QueueEnd_HeldSilenceRedraw_StillHappens_NoBow()
    {
        using var r = Dancing();
        r.Emote.BusyAtStop = true;   // the emote waits for after the redraw
        UntilQueueEnd(r);
        r.Game.PlayerPresent = false;
        int redraws = r.Pen.Redraws;
        r.Wait(3);
        Assert.Equal(redraws, r.Pen.Redraws);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Contains(Line(Bow, "no character"), Debug(r));   // back from a loading screen, nobody is dancing
        r.Game.PlayerPresent = true;
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(3);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
    }

    [Fact] // [EDGE-end-as-stop-3][AC-stop-removes-temp-3]
    public void Controller_QueueEnd_NoOffOption_BowStillRuns()
    {
        using var r = Dancing(setup: x => x.Mods.V4("Muzik", "Muzik Mod",
            Group("Love", SongOption(A, "a.scd"), SongOption(B, "b.scd"))));
        UntilIdle(r);   // no Off option needed: the temporary settings are removed
        Assert.Null(r.Snap.Playback.Message);
        Assert.Contains("Restore", r.Pen.Calls);
        r.Wait(1.25);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
    }

    [Fact] // [EDGE-end-as-stop-4]
    public void Controller_StopOnSongEndFrame_OneBow()
    {
        using var r = Dancing();
        r.Wait(57.75);   // t = 59.75
        r.Clock.Advance(0.25);
        r.Controller.Post(StopCmd);
        r.Update();   // the song's end frame, with the Stop
        r.Wait(5);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Single(r.Pen.Calls, c => c == "Restore");   // [EDGE-stop-removes-temp-13]
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
    }

    [Fact] // [EDGE-end-as-stop-5]
    public void Controller_StopDuringBowWaitAfterQueueEnd_OneBow()
    {
        using var r = Dancing();
        UntilQueueEnd(r);
        r.Update();   // the silence redraw
        r.Wait(0.5);
        int mark = r.Pen.Calls.Count;
        r.Controller.Post(StopCmd);
        r.Wait(4);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Empty(Writes(r.Pen, mark));
    }

    [Fact] // [EDGE-end-as-stop-6]
    public void Controller_PlayDuringBowWaitAfterQueueEnd_CancelsBow_OnPlayRunsAgain()
    {
        using var r = Dancing();
        r.Emote.BusyAtStop = true;   // the emote waits for after the redraw
        UntilQueueEnd(r);
        r.Update();
        r.Wait(0.5);
        r.Controller.Post(PlayCmd);
        r.Wait(4);
        Assert.Equal(new[] { StepDance, StepDance }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Contains(Line(Bow, "playback resumed"), Debug(r));
    }

    [Fact] // [EDGE-end-as-stop-6]
    public void Controller_NextDuringBowWaitAfterQueueEnd_NoBow_LocalStop()
    {
        using var r = Dancing(new[] { A, B });
        r.Emote.BusyAtStop = true;   // the emote waits for after the redraw
        UntilQueueEnd(r);   // a, then b: the queue ran out
        r.Update();
        r.Wait(0.5);
        r.Controller.Post(NextCmd);   // from Idle: plays the first song again
        r.Wait(4);
        Assert.Equal((PlaybackState.Playing, A), (r.Snap.Playback.State, r.Pen.Selected("Muzik", "Love")));
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Contains(Line(Bow, "playback resumed"), Debug(r));
    }

    [Fact] // [EDGE-end-as-stop-7]
    public void Controller_QueueEnd_OnPlayOff_NothingHappens()
    {
        using var r = Dancing(setup: x => x.Config.PlayEmoteEnabled = false);
        UntilQueueEnd(r);
        r.Wait(4);
        Assert.Empty(r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
        Assert.Equal(0, r.Emote.IsDoingCalls);
    }

    [Fact] // [EDGE-end-as-stop-7]
    public void Controller_QueueEnd_NotDancing_NoBow_ReasonLogged()
    {
        using var r = Dancing();
        r.Emote.StillDoing = false;
        UntilQueueEnd(r);
        r.Wait(4);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Equal(0, r.Emote.StopIfDoingCalls);
        Assert.Contains(Line(Bow, "not dancing at Stop"), Debug(r));
    }

    [Fact] // [EDGE-end-as-stop-8]
    public void Controller_ClosedBetweenQueueEndAndRedraw_BowStillRuns()
    {
        using var r = Dancing();
        UntilQueueEnd(r);
        r.WindowOpen = false;
        int redraws = r.Pen.Redraws;
        r.Clock.Advance(StopEmote.EffectStop.TotalSeconds);
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(1.25);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
    }

    [Fact] // [EDGE-end-as-stop-9]
    public void Controller_AutoplayRetryAtEnd_ClosedBeforeRetry_NoRemoval_NoBow()
    {
        using var r = Dancing(new[] { A, B });
        r.Pen.FailSetOption[B] = 5;
        UntilFailed(r, 1);   // a ends; autoplay's attempt on b fails, its retry is due next frame
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        UntilIdle(r);
        r.Wait(4);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal(Messages.StoppedWhileClosed, r.Snap.Playback.Message);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
    }

    [Fact] // [EDGE-end-as-stop-10][AC-stop-removes-temp-2] the On Stop emote is for Stop and the queue running out only
    // [EDGE-cue-issues-31]
    public void Controller_CommandChainAllFailed_NoBow()
    {
        using var r = Dancing(new[] { A, B, C });
        r.Pen.FailSetOption[B] = 5;
        r.Pen.FailSetOption[C] = 5;
        r.Controller.Post(NextCmd);
        UntilQueueEnd(r);
        r.Wait(5);
        Assert.Equal((PlaybackState.Idle, Messages.AllFailed), (r.Snap.Playback.State, r.Snap.Playback.Message));
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
    }

    [Fact] // [EDGE-end-as-stop-11]
    // [EDGE-cue-issues-31]
    public void Controller_NextOnLast_NoBow()
    {
        using var r = Dancing();
        int redraws = r.Pen.Redraws;
        r.Controller.Post(NextCmd);
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);   // our loop ends, on this screen only
        r.Wait(0.25);
        Assert.Equal(redraws, r.Pen.Redraws);   // its effects get the stop signal first
        r.Wait(5);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
    }

    // ------------------------------------------------------------------ README

    [Fact] // [AC-end-as-stop-6]
    public void Readme_QueueEndActsAsStop()
    {
        var readme = System.Text.RegularExpressions.Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        Assert.Contains("When the queue runs out, it acts as if you pressed Stop: Cue-cumber's temporary settings are removed at once, with no autoplay delay, you're redrawn (half a second later if you were doing the On Play emote), and the On Stop emote runs.", readme);
        Assert.Contains("when you press Stop, or the queue runs out, while still doing the On Play emote", readme);
        Assert.Contains("only autoplay waits; the end of the queue switches at once, like Stop", readme);
        Assert.Contains("with no next song, no automatic stop and no On Stop emote.", readme);
        Assert.Contains("keep dancing after Stop when the On Stop emote is off or can't run (or at the end of the queue, which acts as Stop)", readme);
    }
}
