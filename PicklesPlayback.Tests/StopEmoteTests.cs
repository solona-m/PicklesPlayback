using System.Text.RegularExpressions;
using Newtonsoft.Json;
using PicklesPlayback.Emotes;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

public class StopEmoteTests
{
    private const ushort StepDance = 101;
    private const ushort Bow = 7;
    private const ushort Wave = 16;
    private static readonly Cmd PlayCmd = new Cmd.Play();

    private static string Line(ushort id, string reason) => $"[Pickles] Stop emote {id} skipped: {reason}.";

    // ---------------------------------------------------------------- scheduler rig

    private sealed class Sched
    {
        public readonly FakeEmotePlayer Player = new();
        public readonly FakeClock Clock = new();
        public readonly FakeGameState Game = new();
        public readonly FakeLog Log = new();
        public readonly Configuration Config = new();
        public readonly EmoteGuard Guard;
        public readonly StopEmote Emote;

        public Sched(EmoteCatalog? catalog = null)
        {
            Guard = new EmoteGuard(Player, Log);
            Emote = new StopEmote(Player, catalog ?? FakeEmotePlayer.Catalog, Clock, Game, Log, Guard);
            Player.BusyAtStop = true;   // these tests are of the emote after the redraw; the others clear it
        }

        /// <summary>Stop, then the redraw frame (the anchor).</summary>
        public void StopAndRedraw(ushort? loop = StepDance)
        {
            Emote.OnStop(loop, Config);
            Emote.Tick(stopSwitching: true, playbackResumed: false);
            Emote.Tick(stopSwitching: false, playbackResumed: false);
        }

        public void Run(double seconds, double step = 0.1)
        {
            for (double t = 0; t < seconds - 1e-9; t += step)
            {
                Clock.Advance(Math.Min(step, seconds - t));
                Emote.Tick(false, false);
            }
        }

        public IEnumerable<string> Debug => Log.Lines.Where(l => l.Level is "Debug" or "Info").Select(l => l.Text);
    }

    [Fact] // [AC-stop-emote-1]
    public void StopEmote_RunsAtSettle_Once_DanceEndedBeforeRedraw()
    {
        var s = new Sched();
        s.StopAndRedraw();
        Assert.True(s.Emote.Pending);
        s.Run(0.9);
        Assert.Empty(s.Player.Played);
        s.Run(0.2);
        Assert.Equal(new[] { Bow }, s.Player.Played);
        s.Run(5);
        Assert.Single(s.Player.Played);
        Assert.Equal(new[] { StepDance }, s.Player.Stopped);
        Assert.False(s.Emote.Pending);
    }

    [Theory] // [AC-stop-emote-5][EDGE-stop-emote-1][EDGE-stop-emote-8][EDGE-stop-emote-9]
    [InlineData("unlock")]
    [InlineData("blocked")]
    [InlineData("playfalse")]
    public void StopEmote_Fallbacks_Theory(string cause)
    {
        var s = new Sched();
        if (cause == "unlock") s.Player.Unlocked = false;
        if (cause == "blocked") s.Player.CanRun = false;
        if (cause == "playfalse") s.Player.PlayResult = false;
        s.StopAndRedraw();
        s.Run(1.05);
        if (cause == "blocked")
        {
            s.Run(0.8);   // 1.85 s after the redraw: still waiting
            Assert.DoesNotContain(Line(Bow, StopEmote.Blocked), s.Debug);
            s.Run(0.2);
        }
        Assert.Equal(new[] { StepDance }, s.Player.Stopped);
        string reason = cause switch { "unlock" => StopEmote.NotUnlocked, "blocked" => StopEmote.Blocked, _ => StopEmote.DidNotStart };
        Assert.Contains(Line(Bow, reason), s.Debug);
        int calls = s.Player.Calls;
        s.Run(5);
        Assert.Equal(calls, s.Player.Calls);
        Assert.Single(s.Player.Stopped);
        Assert.Equal(cause == "playfalse" ? 1 : 0, s.Player.PlayCalls);
    }

    [Fact] // [EDGE-stop-emote-1]
    public void StopEmote_NotUnlocked_NoCanPlayNoPlay_ReasonLine()
    {
        var s = new Sched();
        s.Player.Unlocked = false;
        s.StopAndRedraw();
        s.Run(3);
        Assert.Equal(0, s.Player.CanPlayCalls + s.Player.PlayCalls);
        Assert.Single(s.Debug, l => l == Line(Bow, "not unlocked"));
    }

    [Fact] // [EDGE-stop-emote-8]
    public void StopEmote_TransientBlock_ClearsAt1_5s_Runs()
    {
        var s = new Sched();
        s.Player.CanRun = false;
        s.StopAndRedraw();
        s.Run(1.5);
        Assert.Empty(s.Player.Played);
        s.Player.CanRun = true;
        s.Run(0.2);
        Assert.Equal(new[] { Bow }, s.Player.Played);
        Assert.Equal(new[] { StepDance }, s.Player.Stopped);
    }

    [Fact] // [EDGE-stop-emote-8]
    public void StopEmote_BlockedAtGiveUp_OneLocalStopAt2s_ReasonLine_NoLaterCalls()
    {
        var s = new Sched();
        s.Player.CanRun = false;
        s.StopAndRedraw();
        s.Run(1.9);
        Assert.DoesNotContain(Line(Bow, "couldn't run within 2 s"), s.Debug);
        s.Run(0.15);
        Assert.Equal(new[] { StepDance }, s.Player.Stopped);
        Assert.Single(s.Debug, l => l == Line(Bow, "couldn't run within 2 s"));
        int calls = s.Player.Calls;
        s.Run(5);
        Assert.Equal(calls, s.Player.Calls);
    }

    [Fact] // [EDGE-stop-emote-9]
    public void StopEmote_PlayReturnsFalse_OnePlay_ThenLocalStop_ReasonLine()
    {
        var s = new Sched();
        s.Player.PlayResult = false;
        s.StopAndRedraw();
        s.Run(3);
        Assert.Equal(1, s.Player.PlayCalls);
        Assert.Equal(new[] { StepDance }, s.Player.Stopped);
        Assert.Contains(Line(Bow, "didn't start"), s.Debug);
    }

    [Fact] // [EDGE-stop-emote-10]
    public void StopEmote_PlayerAbsentAfterSettle_NoCalls_DropAt2s_ReasonNoCharacter()
    {
        var s = new Sched();
        s.StopAndRedraw();
        int calls = s.Player.Calls;
        s.Game.PlayerPresent = false;
        s.Run(1.9);
        Assert.True(s.Emote.Pending);
        s.Run(0.2);
        Assert.False(s.Emote.Pending);
        Assert.Equal(calls, s.Player.Calls);
        Assert.Contains("[Pickles] Stop emote 7 skipped: no character.", s.Debug);
        s.Game.PlayerPresent = true;
        s.Run(3);
        Assert.Equal(calls, s.Player.Calls);
    }

    [Fact] // [EDGE-stop-emote-11]
    public void StopEmote_SecondOnStopWhilePending_KeepsFirstTiming()
    {
        var s = new Sched();
        s.StopAndRedraw();
        s.Run(0.5);
        s.Emote.OnStop(StepDance, s.Config);
        s.Emote.Tick(false, false);
        s.Run(0.6);   // 1.1 s after the first redraw
        Assert.Equal(new[] { Bow }, s.Player.Played);
    }

    [Fact] // [AC-stop-emote-1][EDGE-stop-emote-10]
    public void StopEmote_AnchorWaitsForTheRedraw_NotTheStopFrame()
    {
        var s = new Sched();
        s.Emote.OnStop(StepDance, s.Config);
        for (int i = 0; i < 30; i++)   // 3 s still switching to silence
        {
            s.Clock.Advance(0.1);
            s.Emote.Tick(stopSwitching: true, playbackResumed: false);
        }
        Assert.Empty(s.Player.Played);
        Assert.True(s.Emote.Pending);
        s.Emote.Tick(false, false);   // the redraw frame
        s.Run(0.9);
        Assert.Empty(s.Player.Played);
        s.Run(0.2);
        Assert.Equal(new[] { Bow }, s.Player.Played);
    }

    [Fact] // [EDGE-stop-emote-14]
    public void StopEmote_OnStopNullLoop_Nothing()
    {
        var s = new Sched();
        s.StopAndRedraw(loop: null);
        s.Run(3);
        Assert.Equal(0, s.Player.Calls);
        Assert.False(s.Emote.Pending);
        Assert.Empty(s.Log.Lines);
    }

    [Theory] // [EDGE-stop-emote-7]
    [InlineData("IsDoingAtStop")]
    [InlineData("IsDoing")]
    [InlineData("IsUnlocked")]
    [InlineData("CanPlay")]
    [InlineData("Play")]
    [InlineData("StopIfDoing")]
    public void StopEmote_ThrowOn_Theory(string member)
    {
        var s = new Sched();
        var play = new PlayEmote(s.Player, FakeEmotePlayer.Catalog, s.Clock, s.Game, s.Log, s.Guard);
        if (member == "IsDoingAtStop") s.Player.ThrowOn = "IsDoing";
        if (member == "StopIfDoing") s.Player.ThrowOn = member;   // called before the redraw
        s.StopAndRedraw();
        if (member is not ("IsDoingAtStop" or "StopIfDoing")) s.Player.ThrowOn = member;
        s.Run(3);
        Assert.False(s.Emote.Pending);
        Assert.True(s.Guard.Disabled);
        Assert.True(play.Disabled);   // one shared "emotes off"
        Assert.True(s.Emote.View(s.Config).EmotesOff);
        int calls = s.Player.Calls;
        s.StopAndRedraw();
        s.Emote.SettingUnticked();
        s.Emote.Refresh(true, true, s.Config);
        s.Run(3);
        Assert.Equal(calls, s.Player.Calls);
        Assert.Single(s.Log.Lines, l => l.Level == "Warning");
        Assert.Empty(s.Player.Played);
    }

    [Fact] // [EDGE-stop-emote-7]
    public void StopEmote_PlayerUnavailable_NoCalls()
    {
        var s = new Sched();
        s.Player.Available = false;
        s.StopAndRedraw();
        s.Emote.Refresh(true, true, s.Config);
        s.Run(3);
        Assert.Equal(0, s.Player.Calls);
        Assert.True(s.Emote.View(s.Config).EmotesOff);
        Assert.Contains(Messages.EmotesOff, SettingsViewModel.StopEmoteHints(s.Emote.View(s.Config)));
    }

    [Fact] // [EDGE-stop-emote-7]
    public void EmoteGuard_Off_TryMakesNoCall_ReturnsFalse()
    {
        var player = new FakeEmotePlayer { Available = false };
        var guard = new EmoteGuard(player, new FakeLog());
        bool called = false;
        Assert.False(guard.Try(() => called = true, out bool r1));
        Assert.False(r1);
        Assert.False(called);

        var player2 = new FakeEmotePlayer();
        var log = new FakeLog();
        var guard2 = new EmoteGuard(player2, log);
        Assert.False(guard2.Try(() => throw new InvalidOperationException("native"), out _));
        Assert.True(guard2.Disabled);
        Assert.False(guard2.Try(() => called = true, out bool r2));
        Assert.False(r2);
        Assert.False(called);
        Assert.Single(log.Lines);
        Assert.Equal("[Pickles] Emotes are off until the plugin reloads: InvalidOperationException", log.Lines[0].Text);
    }

    // ---- the dance ends before the Stop redraw, so it can't start effects after it ----

    [Fact] // [EDGE-cue-issues-30]
    public void StopEmote_DanceEndedWhileSwitching_BowStillRuns_LoggedAtInfo()
    {
        var s = new Sched();
        s.Player.StopEndsDance = true;   // as in the game: no longer dancing when the Bow is due
        s.Emote.OnStop(StepDance, s.Config);
        Assert.Empty(s.Player.Stopped);   // not before playback took the Stop
        s.Emote.Tick(stopSwitching: true, playbackResumed: false);
        Assert.Equal(new[] { StepDance }, s.Player.Stopped);
        s.Emote.Tick(false, false);   // the redraw frame
        s.Run(1.1);
        Assert.Equal(new[] { Bow }, s.Player.Played);
        Assert.Single(s.Player.Stopped);
        Assert.Contains(("Info", "[Pickles] Stop emote 7 ran; the dance was ended before the redraw."), s.Log.Lines);
    }

    [Fact] // [EDGE-cue-issues-30]
    public void StopEmote_DjMovedBeforeTheDanceWasEnded_NoBow()
    {
        var s = new Sched();
        s.Emote.OnStop(StepDance, s.Config);
        s.Player.StillDoing = false;
        s.Emote.Tick(true, false);
        Assert.False(s.Emote.Pending);
        s.Run(3);
        Assert.Empty(s.Player.Played);
        Assert.Contains(Line(Bow, StopEmote.EndedBeforeRun), s.Debug);
    }

    // ---------------------------------------------------------------- the emote at Stop, from the dance

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Controller_StopOrQueueEnd_EmoteRunsFromTheDance_BeforeAnyLocalEndOrRedraw(bool stop)
    {
        using var r = Dancing(busyAtStop: false);
        r.Emote.AfterPlay = _ => { Assert.Empty(r.Emote.Stopped); r.Emote.StillDoing = false; };   // the game leaves the loop itself
        int redraws = r.Pen.Redraws;
        if (stop) { r.Controller.Post(new Cmd.Stop()); r.Update(); }
        else for (int i = 0; i < 2000 && !r.Snap.Playback.Stopping; i++) { redraws = r.Pen.Redraws; r.Clock.Advance(0.25); r.Update(); }
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        redraws = r.Pen.Redraws;
        r.Wait(0.25);
        Assert.Equal(redraws, r.Pen.Redraws);   // the effects get their stop signal first
        r.Wait(0.5);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(10);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
        Assert.Contains("[Pickles] Stop emote 7 ran before the redraw, from the dance.", Debug(r));
    }

    [Fact]
    public void Controller_StopEmoteRan_LoopStillOn_EndedLocally_RedrawWaitsAgain()
    {
        using var r = Dancing(x => x.Emote.StopEndsDance = true, busyAtStop: false);
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Empty(r.Emote.Stopped);
        r.Clock.Advance(0.45);
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Clock.Advance(0.4);
        r.Update();
        Assert.Equal(redraws, r.Pen.Redraws);   // 0.85 s: held from the local end
        r.Clock.Advance(0.15);
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(5);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Single(r.Emote.Stopped);
    }

    [Fact]
    public void Controller_PlayRightAfterTheStopEmote_LoopEndedBeforeTheRedraw_OnPlayRunsAgain()
    {
        using var r = Dancing(x => x.Emote.StopEndsDance = true, busyAtStop: false);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        int redraws = r.Pen.Redraws;
        r.Controller.Post(PlayCmd);
        for (int i = 0; i < 60 && r.Pen.Redraws == redraws; i++) { r.Clock.Advance(0.05); r.Update(); }
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(3);
        Assert.Equal(new[] { StepDance, Bow, StepDance }, r.Emote.Played);
        Assert.Single(r.Emote.Stopped);
    }

    [Theory]
    [InlineData("unlock", StopEmote.NotUnlocked)]
    [InlineData("playfalse", StopEmote.DidNotStart)]
    public void StopEmote_CannotRunAtStop_LocalStopAtOnce(string cause, string reason)
    {
        var s = new Sched();
        s.Player.BusyAtStop = false;
        if (cause == "unlock") s.Player.Unlocked = false; else s.Player.PlayResult = false;
        s.Emote.OnStop(StepDance, s.Config);
        s.Emote.Tick(true, false);
        Assert.Equal(new[] { StepDance }, s.Player.Stopped);
        Assert.True(s.Emote.TakeDanceEnded());
        Assert.False(s.Emote.Pending);
        Assert.Contains(Line(Bow, reason), s.Debug);
        s.Run(5);
        Assert.Single(s.Player.Stopped);
    }

    [Fact]
    public void StopEmote_RanAtStop_CancelOrCharacterGone_NoLaterGameCall()
    {
        foreach (bool cancel in new[] { true, false })
        {
            var s = new Sched();
            s.Player.BusyAtStop = false;
            s.Emote.OnStop(StepDance, s.Config);
            s.Emote.Tick(true, false);
            Assert.Equal(new[] { Bow }, s.Player.Played);
            int calls = s.Player.Calls;
            if (cancel) s.Emote.Cancel(); else s.Game.PlayerPresent = false;
            s.Run(3);
            Assert.Equal(calls, s.Player.Calls);
        }
    }

    // ---------------------------------------------------------------- catalog

    private static (uint, IReadOnlyList<string>) En(uint id, params string[] commands) => (id, commands);

    [Fact] // [AC-stop-emote-1]
    public void Catalog_StopDefaultFromEnglishBowCommand_LowestId_AliasAndCaseMatch()
    {
        Assert.Equal(Bow, FakeEmotePlayer.Catalog.StopDefaultId);
        Assert.Equal("Bow (/bow)", FakeEmotePlayer.Catalog.EffectiveStop(0)!.Label);
        Assert.Equal("Wave", FakeEmotePlayer.Catalog.EffectiveStop(Wave)!.Name);
        var c = EmoteCatalog.Build(
            new[] { new EmoteRow(30, "Bow B", "/bowb"), new EmoteRow(20, "Bow A", "/bowa"), new EmoteRow(101, "Step Dance", "/stepdance") },
            new[] { En(30, "/bow"), En(20, "/x", " /BOW "), En(101, "/stepdance") });
        Assert.Equal((ushort)20, c.StopDefaultId);
        Assert.Equal(StepDance, c.DefaultId);
    }

    [Fact] // [EDGE-stop-emote-2]
    public void Catalog_NoBow_StopDefaultNull_ExplicitStillFound_NonEnglishViaEnglish()
    {
        var none = EmoteCatalog.Build(new[] { new EmoteRow(16, "Wave", "/wave") }, new[] { En(16, "/wave") });
        Assert.Null(none.StopDefaultId);
        Assert.Null(none.EffectiveStop(0));
        Assert.Equal("Wave", none.EffectiveStop(16)!.Name);
        var german = EmoteCatalog.Build(new[] { new EmoteRow(7, "Verbeugen", "/verbeugen") }, new[] { En(7, "/bow") });
        Assert.Equal("Verbeugen (/verbeugen)", german.EffectiveStop(0)!.Label);
        Assert.Null(EmoteCatalog.Empty.StopDefaultId);
    }

    // ---------------------------------------------------------------- controller

    private static ControllerRig Rig(Action<ControllerRig>? setup = null)
    {
        var r = new ControllerRig();
        setup?.Invoke(r);
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Update();
        return r;
    }

    /// <summary>Play, and the On Play emote runs. By default the On Stop emote can't run at Stop, only after the redraw.</summary>
    private static ControllerRig Dancing(Action<ControllerRig>? setup = null, bool busyAtStop = true)
    {
        var r = Rig(setup);
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        r.Emote.BusyAtStop = busyAtStop;
        return r;
    }

    /// <summary>Stop, then the Stop redraw frame.</summary>
    private static void StopAndRedraw(ControllerRig r)
    {
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        for (int i = 0; i < 60 && r.Pen.Redraws == redraws; i++) { r.Clock.Advance(0.05); r.Update(); }   // held after a dance was ended
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Theory] // [EDGE-cue-issues-49]
    [InlineData(true)]
    [InlineData(false)]
    public void Controller_StopWhileDancing_RedrawWaitsForTheEffectsToStop(bool onStop)
    {
        using var r = Dancing(x => { x.Emote.StopEndsDance = true; x.Config.StopEmoteEnabled = onStop; });
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Clock.Advance(0.4);
        r.Update();
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Clock.Advance(0.15);
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Theory] // [EDGE-cue-issues-50]
    [InlineData("play")]
    [InlineData("next")]
    [InlineData("previous")]
    public void Controller_PlayNextOrPreviousDuringTheWait_RedrawStillWaits(string command)
    {
        using var r = Dancing(x => x.Emote.StopEndsDance = true);
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        r.Clock.Advance(0.2);
        r.Controller.Post(command switch { "play" => PlayCmd, "next" => new Cmd.Next(), _ => new Cmd.Previous() });
        r.Update(3);
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Clock.Advance(0.35);
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Theory] // QA: a refused Play while Stop's redraw waits
    [InlineData(false)]
    [InlineData(true)]
    public void Controller_RefusedPlayDuringTheWait_NothingLeftOn_OrStopStillWorks(bool undoRefused)
    {
        using var r = new CueRig(setup: x => x.Emote.StopEndsDance = true);
        r.Pen.Mods["Muzik"] = new PicklesPlayback.Library.ModState(false, SongLibraryTests.Sel(("Love", "c (00:01:00)")));   // off, with a song as the saved choice
        r.Play(0);
        r.R.Wait(2);
        r.Do(new Cmd.Stop());
        int bows = r.R.Emote.Played.Count(id => id == Bow);
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.R.Wait(0.2, 0.1);
        if (undoRefused) r.Pen.FailRestore = 19;
        r.C.Post(new Cmd.Play(r.Id(1)));
        r.R.Update();
        r.Pen.FailRestore = null;
        r.R.Wait(3);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Equal(undoRefused, r.Snap.Playback.SongLeftOn);
        Assert.Equal(undoRefused, r.Pen.Mods["Muzik"].Enabled);
        if (!undoRefused) return;
        Assert.Equal(bows, r.R.Emote.Played.Count(id => id == Bow));   // the song is still on
        r.Do(new Cmd.Stop());
        r.R.Wait(2);
        Assert.False(r.Snap.Playback.SongLeftOn);
        Assert.False(r.Pen.Mods["Muzik"].Enabled);
    }

    [Fact] // QA: the last song ends while away, but the dance after the loading screen is the DJ's own
    public void Controller_ZoneChange_DanceStartedByHand_NotEnded()
    {
        using var r = Dancing(x => x.Emote.StopEndsDance = true);
        r.Controller.Post(new Cmd.Play(r.Controller.Queue.Entries[^1].EntryId));
        r.Update();
        r.Wait(5);
        r.Game.PlayerPresent = false;
        r.Update();
        r.Wait(5);
        r.Game.PlayerPresent = true;
        r.Emote.StillDoing = true;
        int stopped = r.Emote.Stopped.Count;
        r.Wait(65);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Equal(stopped, r.Emote.Stopped.Count);
        Assert.DoesNotContain(Bow, r.Emote.Played);
    }

    [Fact] // [EDGE-cue-issues-49]
    public void Controller_StopWhileNotDancing_RedrawNextFrame()
    {
        using var r = Dancing();
        r.Emote.StillDoing = false;
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    private static IEnumerable<string> Debug(ControllerRig r) => r.Log.Lines.Where(l => l.Level is "Debug" or "Info").Select(l => l.Text);

    [Fact] // [AC-stop-emote-1]
    public void Controller_StopWhileDancing_DanceEndedBeforeRedraw_BowOneSecondAfterIt()
    {
        using var r = Dancing();
        int isDoing = r.Emote.IsDoingCalls;
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(isDoing + 2, r.Emote.IsDoingCalls);   // checked at Stop, before the redraw
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);   // in the Stop frame, so the redraw clears its last effects
        int redraws = r.Pen.Redraws;
        r.Clock.Advance(StopEmote.EffectStop.TotalSeconds);
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(0.75);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        r.Wait(0.5);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(10);
        Assert.Equal(2, r.Emote.Played.Count);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
    }

    [Fact] // [AC-stop-emote-2]
    public void Defaults_StopEmoteOn_IdZero_AndRoundTrip()
    {
        var c = new Configuration();
        Assert.True(c.StopEmoteEnabled);
        Assert.Equal(0, c.StopEmoteId);
        var back = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(new Configuration { StopEmoteEnabled = false, StopEmoteId = 16 }))!;
        Assert.False(back.StopEmoteEnabled);
        Assert.Equal(16, back.StopEmoteId);
    }

    [Fact] // [AC-stop-emote-2]
    public void Controller_SetStopEmoteId_And_Enabled_UpdateConfigSnapshotAndUse()
    {
        using var r = Dancing();
        r.Controller.Post(new Edit.SetStopEmoteEnabled(false));
        r.Controller.Post(new Edit.SetStopEmoteId(Wave));
        r.Update();
        Assert.False(r.Config.StopEmoteEnabled);
        Assert.Equal(Wave, r.Config.StopEmoteId);
        Assert.Equal("Wave", r.Snap.StopEmote!.Effective!.Name);
        Assert.False(r.Snap.StopEmote.Enabled);
        r.Controller.Post(new Edit.SetStopEmoteEnabled(true));
        r.Update();
        StopAndRedraw(r);
        r.Wait(1.25);
        Assert.Equal(new[] { StepDance, Wave }, r.Emote.Played);
    }

    [Fact] // [AC-stop-emote-2]
    public void SettingsVm_ToggleStopEmote_PickStopEmote_PostCommands_ClearFilter()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        var view = new PlayEmoteView(true, 0, null, Array.Empty<EmoteChoice>(), true, false, null);
        vm.ToggleStopEmote(ControllerSnapshot.Initial with { StopEmote = view });
        vm.StopEmoteFilter = "wa";
        vm.PickStopEmote(Wave);
        Assert.Equal(new EditCommand[] { new Edit.SetStopEmoteEnabled(false), new Edit.SetStopEmoteId(Wave) }, posted);
        Assert.Equal("", vm.StopEmoteFilter);
        posted.Clear();
        vm.ToggleStopEmote(ControllerSnapshot.Initial);   // no view yet: Initial is on, so this turns it off
        Assert.Equal(new EditCommand[] { new Edit.SetStopEmoteEnabled(false) }, posted);
    }

    private static string WindowSource() => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "SettingsWindow.cs")).Replace("\r\n", "\n");   // CI checks files out with CRLF

    [Fact] // [AC-stop-emote-2]
    public void SettingsWindow_OnStopSection_Wired()
    {
        var src = WindowSource();
        foreach (var s in new[] { "Shiny.SectionHeading(p, Strings.Settings.HeadOnStop)", "Strings.Settings.StopEmoteCheck", "Messages.StopEmoteHelp",
                                  "SettingsViewModel.StopEmoteHints(", "vm.PickStopEmote", "vm.ToggleStopEmote(s)", "DrawOnStop(s);" })
            Assert.Contains(s, src);
        // [AC-settings-tabs-2] On the Character tab, after On Play.
        string tab = src[Needle.At(src, "private void DrawCharacterTab(")..];
        tab = tab[..tab.IndexOf("\n    }\n", StringComparison.Ordinal)];
        int play = Needle.At(tab, "DrawOnPlay(s);");
        int stop = Needle.At(tab, "DrawOnStop(s);");
        Assert.True(play > 0 && play < stop);
        Assert.Contains("vm.ToggleStopEmote(s);\n        Shiny.HelpMarker(p, Messages.StopEmoteHelp);", src);   // [AC-settings-tabs-4]
    }

    [Fact] // [EDGE-stop-emote-21]
    public void SettingsWindow_EmotePickerIds_Unique()
    {
        var src = WindowSource();
        var refs = new[] { "Strings.Settings.EmoteCombo", "\"##emotesearch\"", "Strings.Settings.StopEmoteCombo", "\"##stopemotesearch\"" };
        foreach (var r in refs) Assert.Single(Regex.Matches(src, Regex.Escape(r) + @"(?![A-Za-z])"));
        Assert.EndsWith("###emote", Strings.Settings.EmoteCombo);
        Assert.EndsWith("###stopemote", Strings.Settings.StopEmoteCombo);
        Assert.Contains("DrawEmoteCombo(Strings.Settings.EmoteCombo, \"##emotesearch\"", src);
        Assert.Contains("DrawEmoteCombo(Strings.Settings.StopEmoteCombo, \"##stopemotesearch\"", src);
    }

    [Fact] // [AC-stop-emote-3]
    public void Controller_StopEmoteOff_LocalStopAtOnce_NoBow_NoIsDoingCall()
    {
        using var r = Dancing(x => x.Config.StopEmoteEnabled = false);
        int isDoing = r.Emote.IsDoingCalls;
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(7);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Equal(isDoing, r.Emote.IsDoingCalls);
    }

    [Fact] // [AC-stop-emote-4][EDGE-stop-emote-4]
    public void Controller_NotDancingAtStop_NothingScheduled_ReasonLogged()
    {
        using var r = Dancing();
        r.Emote.StillDoing = false;
        r.Emote.UnlockIds.Clear();
        StopAndRedraw(r);
        r.Wait(4);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
        Assert.Equal(0, r.Emote.StopIfDoingCalls);
        Assert.Contains("[Pickles] Stop emote 7 skipped: not dancing at Stop.", Debug(r));
    }

    [Fact] // [AC-stop-emote-4][EDGE-end-as-stop-5]
    public void Controller_QueueRanOut_BowOnce_LaterStopDoesNothing()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        r.Wait(65);   // the queue runs out: acts as Stop, so the Bow ends the dance
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        int calls = r.Emote.IsDoingCalls + r.Emote.StopIfDoingCalls + r.Emote.PlayCalls;
        r.Controller.Post(new Cmd.Stop());
        r.Wait(4);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Equal(calls, r.Emote.IsDoingCalls + r.Emote.StopIfDoingCalls + r.Emote.PlayCalls);
    }

    [Fact] // [AC-stop-emote-5][EDGE-stop-emote-1]
    public void Controller_BowNotUnlocked_FallsBackToLocalStop_PlaybackIdle()
    {
        using var r = Dancing(x => x.Emote.UnlockedFor = id => id != Bow);
        StopAndRedraw(r);
        r.Wait(1.25);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Null(r.Snap.Playback.Message);
        Assert.False(r.Snap.StopEmote!.Unlocked);
    }

    [Fact] // [AC-stop-emote-6][EDGE-stop-emote-5]
    public void Controller_PlayDuringStopWait_CancelsBow_OnPlayEmoteRunsInstead()
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Wait(0.5);
        r.Controller.Post(PlayCmd);
        r.Wait(4);
        Assert.Equal(new[] { StepDance, StepDance }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);   // ended locally on resume, then the On Play emote again
        Assert.Contains(Line(Bow, "playback resumed"), Debug(r));
    }

    [Fact] // [EDGE-stop-emote-5]
    public void Controller_StopAndPlaySameFrame_NoBow()
    {
        using var r = Dancing();
        r.Controller.Post(new Cmd.Stop());
        r.Controller.Post(PlayCmd);
        r.Wait(4);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
    }

    [Theory] // [EDGE-stop-emote-5]
    [InlineData(true)]
    [InlineData(false)]
    public void Controller_NextOrPrevDuringStopWait_NoBow(bool next)
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Wait(0.5);
        r.Controller.Post(next ? new Cmd.Next() : new Cmd.Previous());
        r.Wait(4);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);   // nothing re-runs the dance: it is ended locally, as before
        Assert.Contains(Line(Bow, "playback resumed"), Debug(r));
    }

    [Fact] // [EDGE-stop-emote-5]
    public void Controller_StopNextSameFrame_OnPlayOff_PlayDuringWait_DanceEndedLocally()
    {
        using var r = Dancing();
        r.Controller.Post(new Cmd.Stop());
        r.Controller.Post(new Cmd.Next());
        r.Wait(4);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);

        using var r2 = Dancing();
        r2.Controller.Post(new Edit.SetPlayEmoteEnabled(false));
        StopAndRedraw(r2);
        r2.Wait(0.5);
        r2.Controller.Post(PlayCmd);
        r2.Wait(4);
        Assert.Equal(new[] { StepDance }, r2.Emote.Stopped);
        Assert.Equal(new[] { StepDance }, r2.Emote.Played);
    }

    [Fact] // [EDGE-stop-emote-19]
    public void StopEmoteHints_SameAsOnPlayEmote_Warns_OnlyWhileOnPlayIsOn()
    {
        var stepAsStop = View(StepDance);
        var onPlay = new PlayEmoteView(true, 0, FakeEmotePlayer.Catalog.Effective(0), FakeEmotePlayer.Catalog.Choices, true, false, null);
        Assert.Equal(new[] { Messages.StopEmoteSameAsPlay }, SettingsViewModel.StopEmoteHints(stepAsStop, onPlay));
        Assert.Empty(SettingsViewModel.StopEmoteHints(stepAsStop, onPlay with { Enabled = false }));
        Assert.Empty(SettingsViewModel.StopEmoteHints(View(), onPlay));
        Assert.Contains("SettingsViewModel.StopEmoteHints(e, s.PlayEmote)", WindowSource());
    }

    [Fact] // [EDGE-stop-emote-7]
    public void StopEmote_PlayerFailsQuietlyInIsDoing_NoMisleadingReason_NoMoreCalls()
    {
        var s = new Sched();
        var quiet = new QuietFailPlayer();
        var guard = new EmoteGuard(quiet, s.Log);
        var emote = new StopEmote(quiet, FakeEmotePlayer.Catalog, s.Clock, s.Game, s.Log, guard);
        emote.OnStop(StepDance, s.Config);
        Assert.False(emote.Pending);
        Assert.DoesNotContain(s.Debug, l => l.Contains("not dancing at Stop"));
        Assert.Equal(1, quiet.Calls);
    }

    [Theory] // [EDGE-stop-emote-7]
    [InlineData("IsDoing")]
    [InlineData("IsUnlocked")]
    [InlineData("CanPlay")]
    public void StopEmote_PlayerFailsQuietlyAtFireTime_DropsSilently_NoFallback(string member)
    {
        var s = new Sched();
        var quiet = new QuietFailPlayer { FailOn = member, FailAfter = member == "IsDoing" ? 1 : 0 };
        var guard = new EmoteGuard(quiet, s.Log);
        var emote = new StopEmote(quiet, FakeEmotePlayer.Catalog, s.Clock, s.Game, s.Log, guard);
        emote.OnStop(StepDance, s.Config);
        Assert.True(emote.Pending);
        emote.Tick(false, false);
        for (int i = 0; i < 30; i++) { s.Clock.Advance(0.1); emote.Tick(false, false); }
        Assert.False(emote.Pending);
        Assert.DoesNotContain(s.Debug, l => l.Contains("Stop emote"));   // no misleading reason
        Assert.Equal(0, quiet.PlayCalls + quiet.StopCalls);
        int calls = quiet.Calls;
        emote.OnStop(StepDance, s.Config);
        emote.SettingUnticked();
        Assert.Equal(calls, quiet.Calls);
    }

    [Fact] // [EDGE-dance-loops-4]
    public void QuietFail_RestartLoop_TurnsEmotesOff()
    {
        var s = new Sched();
        var quiet = new QuietFailPlayer { FailOn = "RestartLoop" };
        var guard = new EmoteGuard(quiet, s.Log);
        var play = new PlayEmote(quiet, FakeEmotePlayer.Catalog, s.Clock, s.Game, s.Log, guard);
        var stop = new StopEmote(quiet, FakeEmotePlayer.Catalog, s.Clock, s.Game, s.Log, guard);
        play.OnPlayStarted(s.Config);
        for (int i = 0; i < 20; i++) { s.Clock.Advance(0.1); play.Tick(true); }
        play.OnDanceChanged(s.Config);
        for (int i = 0; i < 20; i++) { s.Clock.Advance(0.1); play.Tick(true); }
        Assert.Equal(1, quiet.RestartCalls);
        Assert.False(play.Pending);
        Assert.DoesNotContain(s.Log.Lines, l => l.Text.Contains("loop didn't restart") || l.Text.Contains("loop restarted"));   // a fault, not a refusal
        int calls = quiet.Calls;
        play.OnPlayStarted(s.Config);
        play.OnDanceChanged(s.Config);
        stop.OnStop(play.OnStop(), s.Config);
        for (int i = 0; i < 30; i++) { s.Clock.Advance(0.1); play.Tick(true); stop.Tick(true, false); }
        Assert.Equal(calls, quiet.Calls);
    }

    /// <summary>Like GameEmotePlayer: a failing call returns false and turns itself off, without throwing.</summary>
    private sealed class QuietFailPlayer : IEmotePlayer
    {
        public int Calls, PlayCalls, StopCalls;
        public string FailOn = "IsDoing";
        public int FailAfter;   // successful calls of FailOn before it fails
        public bool Available { get; private set; } = true;
        private bool Answer(string member, bool ok)
        {
            Calls++;
            if (member != FailOn) return ok;
            if (FailAfter-- > 0) return ok;
            Available = false;
            return false;
        }
        public bool IsUnlocked(ushort id) => Answer(nameof(IsUnlocked), true);
        public bool CanPlay(ushort id) => Answer(nameof(CanPlay), true);
        public bool Play(ushort id) { PlayCalls++; return Answer(nameof(Play), true); }
        public bool IsDoing(ushort id) => Answer(nameof(IsDoing), true);
        public bool StopIfDoing(ushort id) { StopCalls++; return Answer(nameof(StopIfDoing), false); }
        public bool HasMovedOn(ushort id) => Answer(nameof(HasMovedOn), false);
        public int RestartCalls;
        public bool RestartLoop(ushort emoteId, ushort loopTimelineId) { RestartCalls++; return Answer(nameof(RestartLoop), true); }
    }

    [Fact] // [AC-stop-emote-6][EDGE-stop-emote-6]
    public void Controller_DisposeDuringStopWait_NoGameCall()
    {
        var r = Dancing();
        StopAndRedraw(r);
        r.Wait(0.5);
        int calls = r.Emote.Calls;
        r.Controller.FlushConfig();
        r.Controller.Dispose();
        r.Dispose();
        Assert.Equal(calls, r.Emote.Calls);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Playback", "PlaybackController.cs"));
        int dispose = src.IndexOf("public void Dispose()", StringComparison.Ordinal);
        Assert.Contains("playEmote.Cancel();", src[dispose..(dispose + 160)]);
        Assert.Contains("stopEmote.Cancel();", src[dispose..(dispose + 160)]);
    }

    private static PlayEmoteView View(int id = 0, bool enabled = true, bool? unlocked = null, EmoteCatalog? catalog = null, bool off = false)
    {
        var c = catalog ?? FakeEmotePlayer.Catalog;
        return new PlayEmoteView(enabled, id, c.EffectiveStop(id), c.Choices, c.Loaded, c.Loaded && id == 0 && c.StopDefaultId == null, unlocked, off);
    }

    [Fact] // [AC-stop-emote-7]
    public void StopEmoteHints_DefaultMissing_Unknown_NotUnlocked_EmotesOff_DisabledNone()
    {
        var noBow = EmoteCatalog.Build(new[] { new EmoteRow(16, "Wave", "/wave") }, new[] { En(16, "/wave") });
        Assert.Equal(new[] { Messages.StopEmoteDefaultMissing }, SettingsViewModel.StopEmoteHints(View(catalog: noBow)));
        Assert.Equal(new[] { Messages.EmoteNotInGame(4242) }, SettingsViewModel.StopEmoteHints(View(4242)));
        Assert.Equal(new[] { Messages.StopEmoteNotUnlocked }, SettingsViewModel.StopEmoteHints(View(unlocked: false)));
        Assert.Equal(new[] { Messages.EmotesOff }, SettingsViewModel.StopEmoteHints(View(unlocked: false, off: true)));
        Assert.Empty(SettingsViewModel.StopEmoteHints(View(unlocked: false, enabled: false)));
        Assert.Equal(new[] { Messages.EmoteListUnreadable }, SettingsViewModel.StopEmoteHints(View(catalog: EmoteCatalog.Empty)));
        Assert.Empty(SettingsViewModel.StopEmoteHints(View(unlocked: true)));
    }

    [Fact] // [AC-stop-emote-7]
    public void Controller_StopEmoteView_UnlockRefreshedForBow()
    {
        using var r = Rig(x => x.Emote.UnlockedFor = id => id != Bow);
        Assert.False(r.Snap.StopEmote!.Unlocked);
        Assert.Contains(Bow, r.Emote.UnlockIds);
        r.Controller.Post(new Edit.SetStopEmoteId(Wave));
        r.Update(2);   // the edit marks it stale; the next frame asks again
        Assert.True(r.Snap.StopEmote!.Unlocked);
        r.Controller.Post(new Edit.SetStopEmoteEnabled(false));
        r.Update();
        r.Emote.UnlockIds.Clear();
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        Assert.DoesNotContain(Wave, r.Emote.UnlockIds);   // not asked while off
    }

    [Fact] // [AC-stop-emote-8]
    public void Readme_TourHelp_DescribeStopEmote()
    {
        var dir = new DirectoryInfo(PlayEmoteTests.SourceRoot()).Parent!.FullName;
        var readme = Regex.Replace(File.ReadAllText(Path.Combine(dir, "README.md")), @"\s+", " ");
        foreach (var s in new[] { "On Stop", "Bow by default", "ends the dance for people synced to you too",
                                  "It's a normal emote, so people near you see it, and its chat text", "Pick a short emote",
                                  "within 2 seconds", "keep dancing after Stop when the On Stop emote is off or can't run",
                                  "cut short", "it replaces any emote you're doing" })
            Assert.Contains(s, readme);
        Assert.Contains("the emotes on Play and Stop", Messages.TourSettingsBody);
        Assert.Equal("Right when you press Stop, if you're still doing the On Play emote, so people synced to you see the dance end. Pick a short emote. If it can't run, the dance ends on your screen only. Expressions are picked under Expression.", Messages.StopEmoteHelp);   // [AC-settings-tabs-5]
    }

    [Fact] // [EDGE-stop-emote-2]
    public void Controller_NoBowInCatalog_StopDoesLocalStopAtOnce()
    {
        var catalog = EmoteCatalog.Build(new[] { new EmoteRow(101, "Step Dance", "/stepdance") }, new[] { En(101, "/stepdance") });
        using var r = Dancing(x => x.Emotes = catalog);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.True(r.Snap.StopEmote!.DefaultMissing);
        Assert.Contains(Messages.StopEmoteDefaultMissing, SettingsViewModel.StopEmoteHints(r.Snap.StopEmote));
    }

    [Fact] // [EDGE-stop-emote-3]
    public void Controller_UnknownStopEmoteId_LocalStopAtOnce_ConfigKept_HintShown()
    {
        using var r = Dancing(x => x.Config.StopEmoteId = 4242);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(3);
        Assert.Single(r.Emote.Played);
        Assert.Equal(4242, r.Config.StopEmoteId);
        Assert.Contains(Messages.EmoteNotInGame(4242), SettingsViewModel.StopEmoteHints(r.Snap.StopEmote!));
    }

    [Fact] // [EDGE-stop-emote-7]
    public void Controller_EmotesOffThenUntickedMidWait_NoGameCall()
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Wait(0.5);
        r.Emote.Available = false;
        int calls = r.Emote.Calls;
        r.Controller.Post(new Edit.SetStopEmoteEnabled(false));
        r.Update();
        Assert.Equal(calls, r.Emote.Calls);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(3);
        Assert.Equal(calls, r.Emote.Calls);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.True(r.Snap.StopEmote!.EmotesOff);
    }

    [Fact] // [EDGE-stop-emote-10]
    public void Controller_CharacterAbsentAtStop_NoIsDoingCall_ReasonNoCharacter()
    {
        using var r = Dancing();
        r.Game.PlayerPresent = false;
        int isDoing = r.Emote.IsDoingCalls;
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(isDoing, r.Emote.IsDoingCalls);
        Assert.Contains("[Pickles] Stop emote 7 skipped: no character.", Debug(r));
        r.Game.PlayerPresent = true;
        r.Wait(4);
        Assert.DoesNotContain(Bow, r.Emote.Played);
    }

    [Fact] // [AC-stop-emote-1][EDGE-stop-emote-10]
    // [EDGE-cue-issues-32]
    public void Controller_HeldStopRedraw_NoBowAfterLoadingScreen()
    {
        using var r = Dancing();
        r.Controller.Post(new Cmd.Stop());
        r.Update();   // scheduled, still switching to silence
        r.Game.PlayerPresent = false;
        int redraws = r.Pen.Redraws;
        r.Wait(3);
        Assert.Equal(redraws, r.Pen.Redraws);   // the redraw is held
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Contains("[Pickles] Stop emote 7 skipped: no character.", Debug(r));
        r.Game.PlayerPresent = true;
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(3);
        Assert.DoesNotContain(Bow, r.Emote.Played);   // back from a loading screen, nobody is dancing
    }

    [Fact] // [EDGE-stop-emote-11]
    public void Controller_SecondStopDuringWait_OneBow()
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Wait(0.5);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        r.Wait(0.75);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);   // timing unchanged by the second Stop
        r.Wait(4);
        Assert.Single(r.Emote.Played, Bow);
    }

    [Fact] // [EDGE-stop-emote-12]
    public void Controller_UntickDuringWait_LocalStopNow_NoBow_ReasonSettingUnticked()
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Wait(0.5);
        r.Controller.Post(new Edit.SetStopEmoteEnabled(false));
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Contains(Line(Bow, "setting unticked"), Debug(r));
        r.Wait(3);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Playback", "PlaybackController.cs"));
        Assert.Single(Regex.Matches(src, @"\.SettingUnticked\(\)"));
        int caseAt = src.IndexOf("case EditCommand.SetStopEmoteEnabled", StringComparison.Ordinal);
        int call = src.IndexOf("stopEmote.SettingUnticked()", StringComparison.Ordinal);
        Assert.True(caseAt > 0 && call > caseAt && call < src.IndexOf("case EditCommand.SetStopEmoteId", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-stop-emote-12]
    public void Controller_ChangeStopIdDuringWait_CapturedIdPlays()
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Wait(0.5);
        r.Controller.Post(new Edit.SetStopEmoteId(Wave));
        r.Wait(1);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
    }

    [Fact] // [EDGE-stop-emote-13]
    public void OldJsonWithoutStopEmoteFields_LoadsOnAndBow()
    {
        var c = JsonConvert.DeserializeObject<Configuration>("{\"Version\":1,\"PlayEmoteEnabled\":false,\"PlayEmoteId\":16}")!;
        Assert.True(c.StopEmoteEnabled);
        Assert.Equal(0, c.StopEmoteId);
    }

    [Theory] // [EDGE-stop-emote-13]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(65535, 65535)]
    [InlineData(65536, 0)]
    [InlineData(int.MaxValue, 0)]
    public void ClampStopEmoteId_Theory(int id, int expected)
    {
        var c = JsonConvert.DeserializeObject<Configuration>($"{{\"StopEmoteId\":{id}}}")!;
        c.Clamp();
        Assert.Equal(expected, c.StopEmoteId);
    }

    [Fact] // [EDGE-stop-emote-14]
    public void Controller_StopBeforeOnPlayEmoteRan_NoBow_NoLocalStop_NoIsDoing()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Update(2);   // redrawn; the On Play emote waits its settle
        r.Controller.Post(new Cmd.Stop());
        r.Wait(4);
        Assert.Empty(r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
        Assert.Equal(0, r.Emote.IsDoingCalls + r.Emote.StopIfDoingCalls);
    }

    [Fact] // [EDGE-stop-emote-15]
    public void Controller_StopFromInterrupted_BowAfterSettle()
    {
        using var r = Dancing();
        r.Game.PlayerPresent = false;
        r.Wait(1);
        Assert.Equal(PlaybackState.Interrupted, r.Snap.Playback.State);
        r.Game.PlayerPresent = true;
        r.Update();
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        r.Wait(0.75);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        r.Wait(1);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
    }

    [Fact] // [EDGE-stop-emote-16]
    public void Controller_AfterBow_PlayWithOnPlayOff_ThenStop_NothingEnded()
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Wait(1.25);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        r.Controller.Post(new Edit.SetPlayEmoteEnabled(false));
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        int calls = r.Emote.IsDoingCalls + r.Emote.StopIfDoingCalls;
        StopAndRedraw(r);
        r.Wait(4);
        Assert.Equal(2, r.Emote.Played.Count);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);   // the first Stop only
        Assert.Equal(calls, r.Emote.IsDoingCalls + r.Emote.StopIfDoingCalls);
    }

    [Fact] // [EDGE-stop-emote-17]
    public void StopEmote_DebugLines_ExactReasonSet()
    {
        var reasons = new[] { StopEmote.NoCharacter, StopEmote.NotDancingAtStop, StopEmote.EndedBeforeRun, StopEmote.Blocked,
                              StopEmote.NotUnlocked, StopEmote.DidNotStart, StopEmote.SameAsDance, StopEmote.Resumed, StopEmote.Unticked,
                              StopEmote.SilenceLost };
        Assert.Equal(new[] { "no character", "not dancing at Stop", "the On Play emote ended before it could run", "couldn't run within 2 s",
                             "not unlocked", "didn't start", "same as the On Play emote", "playback resumed", "setting unticked",
                             "the redraw that ends the song didn't happen" }, reasons);
        var lines = new List<string>();
        foreach (var setup in new Action<Sched>[]
                 {
                     s => s.Player.Unlocked = false, s => s.Player.CanRun = false, s => s.Player.PlayResult = false,
                     s => s.Game.PlayerPresent = false, s => s.Player.StillDoing = false, s => s.Config.StopEmoteId = StepDance, _ => { },
                 })
        {
            var s = new Sched();
            setup(s);
            s.StopAndRedraw();
            s.Run(3);
            lines.AddRange(s.Debug);
        }
        var ended = new Sched();   // dancing at Stop, not at fire time
        ended.StopAndRedraw();
        ended.Player.StillDoing = false;
        ended.Player.MovedOn = true;
        ended.Run(3);
        lines.AddRange(ended.Debug);
        var u = new Sched();
        u.StopAndRedraw();
        u.Emote.SettingUnticked();
        var p = new Sched();
        p.StopAndRedraw();
        p.Emote.Tick(false, playbackResumed: true);
        var lost = new Sched();
        lost.Emote.OnStop(StepDance, lost.Config);
        lost.Emote.Abandon();
        lines.AddRange(u.Debug.Concat(p.Debug).Concat(lost.Debug));
        var pattern = new Regex(@"^\[Pickles\] (Stop emote \d+ skipped: (" + string.Join("|", reasons.Select(Regex.Escape)) + @")|Stop emote \d+ ran; the dance was [a-z ]+|Emote \d+ stopped)\.$");
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Matches(pattern, l));
        Assert.All(lines, l => Assert.DoesNotContain("Bow", l));
        Assert.All(lines, l => Assert.DoesNotContain("/", l));
        foreach (var reason in reasons) Assert.Contains(lines, l => l.EndsWith(": " + reason + ".", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-stop-emote-18]
    public void Controller_RapidStopEmoteEdits_SavesThrottled_SameValueNoSave()
    {
        using var r = Rig();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        int saves = r.Saves;
        for (int i = 0; i < 20; i++)
        {
            r.Controller.Post(new Edit.SetStopEmoteId(i % 2 == 0 ? 5 : 16));
            r.Controller.Post(new Edit.SetStopEmoteEnabled(i % 2 == 0));
            r.Update();
        }
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.InRange(r.Saves - saves, 1, 2);
        saves = r.Saves;
        r.Controller.Post(new Edit.SetStopEmoteId(r.Config.StopEmoteId));
        r.Controller.Post(new Edit.SetStopEmoteEnabled(r.Config.StopEmoteEnabled));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.Equal(saves, r.Saves);
    }

    [Fact] // [EDGE-stop-emote-19]
    public void Controller_StopEmoteSameAsDance_LocalStopAtOnce_NoPlay_ReasonLine()
    {
        using var r = Dancing(x => x.Config.StopEmoteId = StepDance);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(4);
        Assert.Single(r.Emote.Played);
        Assert.Contains("[Pickles] Stop emote 101 skipped: same as the On Play emote.", Debug(r));
    }

    [Fact] // [EDGE-stop-emote-20]
    public void Controller_DancingAtStop_EndedBeforeFire_NoFallback_DistinctReason()
    {
        using var r = Dancing();
        StopAndRedraw(r);
        r.Emote.StillDoing = false;
        r.Emote.MovedOn = true;   // the DJ walked off or did something else
        r.Wait(3);
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Contains("[Pickles] Stop emote 7 skipped: the On Play emote ended before it could run.", Debug(r));
    }

    [Fact] // [AC-cue-issues-29]
    public void Controller_DanceReallyEnds_StopAndQueueEnd_RedrawHalfSecondLater_BowAfter()
    {
        foreach (bool stop in new[] { true, false })
        {
            using var r = Dancing();
            r.Emote.StopEndsDance = true;
            int redraws = r.Pen.Redraws;
            if (stop) { r.Controller.Post(new Cmd.Stop()); r.Update(); }
            else for (int i = 0; i < 2000 && !r.Snap.Playback.Stopping; i++) { r.Clock.Advance(0.25); r.Update(); }
            Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
            redraws = r.Pen.Redraws;
            r.Wait(0.25);
            Assert.Equal(redraws, r.Pen.Redraws);
            r.Wait(0.25);
            Assert.Equal(redraws + 1, r.Pen.Redraws);
            Assert.DoesNotContain(Bow, r.Emote.Played);
            r.Wait(1.25);
            Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        }
    }

    [Theory] // [AC-cue-issues-7]
    [InlineData(true)]
    [InlineData(false)]
    public void Controller_RemovalRefused_NoBow_NoLocalStop(bool onStop)
    {
        using var r = Dancing();
        r.Config.StopEmoteEnabled = onStop;
        r.Pen.FailRestore = 19;
        r.Controller.Post(new Cmd.Stop());
        r.Wait(4);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
        Assert.True(r.Snap.Playback.SongLeftOn);
    }

    [Fact] // [EDGE-cue-issues-2]
    public void Controller_RefusedThenStopAgain_BowRuns()
    {
        using var r = Dancing();
        r.Pen.FailRestore = 19;
        r.Controller.Post(new Cmd.Stop());
        r.Wait(2);
        r.Pen.FailRestore = null;
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
        Assert.False(r.Snap.Playback.SongLeftOn);
    }

    [Fact] // [AC-cue-issues-8]
    public void Controller_PenumbraGoneBeforeSilenceRedraw_NoBow_MessageNotRestart()
    {
        using var r = Dancing();
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        r.Pen.NextStatus = PicklesPlayback.Penumbra.PenumbraStatus.ModsDisabled;
        r.Pen.PendingEvents = PicklesPlayback.Penumbra.PenumbraEvents.EnabledChanged;
        r.Wait(4);
        Assert.Equal((PlaybackState.Idle, Messages.PenumbraNotAvailable), (r.Snap.Playback.State, r.Snap.Playback.Message));
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.Contains("[Pickles] Stop emote 7 skipped: " + StopEmote.SilenceLost + ".", Debug(r));
        Assert.True(r.Snap.Playback.SongLeftOn);
    }

    [Fact] // [EDGE-cue-issues-34]
    public void Controller_SilenceRedrawFails_NoBow()
    {
        using var r = Dancing();
        r.Pen.RedrawOk = false;
        r.Controller.Post(new Cmd.Stop());
        r.Wait(4);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        Assert.True(r.Snap.Playback.SongLeftOn);
    }

    [Fact] // [EDGE-cue-issues-33]
    public void StopEmote_MovedOnAfterRedrawThenStill_Latched_NoBow()
    {
        var s = new Sched();
        s.Player.StopEndsDance = true;
        s.StopAndRedraw();
        s.Player.MovedOn = true;
        s.Run(0.25);
        s.Player.MovedOn = false;
        s.Run(3);
        Assert.Empty(s.Player.Played);
        Assert.Contains("[Pickles] Stop emote 7 skipped: " + StopEmote.EndedBeforeRun + ".", s.Debug);
    }

    [Fact] // [EDGE-cue-issues-39]
    public void Controller_StopAndPlaySameFrame_DanceEndedLocally_RedrawWaits()
    {
        using var r = Dancing();
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Controller.Post(new Cmd.Play());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(0.25);
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Wait(0.25);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.DoesNotContain(Bow, r.Emote.Played);
    }

    [Fact] // [EDGE-cue-issues-51]
    public void Controller_PlayDuringTheWait_LoggedAsResumed_NotLost()
    {
        using var r = Dancing();
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        r.Controller.Post(new Cmd.Play());
        r.Wait(0.25);
        Assert.Contains("[Pickles] Stop emote 7 skipped: " + StopEmote.Resumed + ".", Debug(r));
        Assert.DoesNotContain(Debug(r), l => l.Contains(StopEmote.SilenceLost));
    }
}
