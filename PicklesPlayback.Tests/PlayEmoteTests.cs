using System.Text.RegularExpressions;
using Newtonsoft.Json;
using PicklesPlayback.Emotes;
using PicklesPlayback.Gui;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

public class PlayEmoteTests
{
    private static readonly Cmd PlayCmd = new Cmd.Play();
    private const ushort StepDance = 101;

    // ---------------------------------------------------------------- engine arm

    private static EngineRig Engine3()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        return r;
    }

    /// <summary>Frames until the engine stops switching; returns how many TakePlayStart()s were true.</summary>
    private static int Starts(EngineRig r, int frames = 8, double step = 0.25)
    {
        int n = 0;
        for (int i = 0; i < frames; i++)
        {
            r.Clock.Advance(step);
            r.Frame();
            if (r.Engine.TakePlayStart()) n++;
        }
        return n;
    }

    [Fact] // [AC-playback-plugin-20]
    public void Engine_PlayFromIdle_TakePlayStartTrueOnceOnRedrawFrame()
    {
        var r = Engine3();
        r.Engine.ApplyFrame(new[] { PlayCmd });
        r.Engine.Tick();
        Assert.False(r.Engine.TakePlayStart());   // selected, not redrawn yet
        r.Frame();
        Assert.Equal(1, r.Pen.Redraws);
        Assert.True(r.Engine.TakePlayStart());
        Assert.False(r.Engine.TakePlayStart());
        Assert.Equal(0, Starts(r));
    }

    [Fact] // [AC-playback-plugin-20][EDGE-playback-plugin-117]
    public void Engine_PlayWhileStopping_Arms()
    {
        var r = Engine3();
        r.Frame(PlayCmd);
        r.Frame();
        r.Engine.TakePlayStart();
        r.Delay = TimeSpan.FromSeconds(2);
        r.Wait(60);   // a ends; autoplay to b (with the delay)
        r.Engine.TakePlayStart();
        r.Frame(new Cmd.Stop());
        r.Frame(PlayCmd);
        Assert.Equal(1, Starts(r));
    }

    [Fact] // [AC-playback-plugin-20][EDGE-playback-plugin-118]
    public void Engine_PlayFromInterrupted_Arms()
    {
        var r = Engine3();
        r.Frame(PlayCmd);
        r.Frame();
        r.Engine.TakePlayStart();
        r.Game.PlayerPresent = false;
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        r.Game.PlayerPresent = true;
        r.Frame(PlayCmd);
        Assert.Equal(1, Starts(r));
    }

    [Fact] // [EDGE-playback-plugin-118][EDGE-playback-plugin-124]
    public void Engine_PlayFromInterrupted_NonSongFailure_DoesNotArm()
    {
        var r = Engine3();
        r.Frame(PlayCmd);
        r.Frame();
        r.Engine.TakePlayStart();
        r.Game.PlayerPresent = false;
        r.Frame();
        r.Game.PlayerPresent = true;
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        r.Frame(PlayCmd);
        r.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
        Assert.Equal(0, Starts(r));
    }

    [Fact] // [AC-playback-plugin-21]
    public void Engine_NextPrevAutoplayRowPlayWhilePlaying_NeverArm()
    {
        var r = Engine3();
        r.Frame(PlayCmd);
        r.Frame();
        r.Engine.TakePlayStart();
        r.Frame(new Cmd.Next());
        Assert.Equal(0, Starts(r));
        r.Frame(new Cmd.Previous());
        Assert.Equal(0, Starts(r));
        r.Frame(new Cmd.Play(r.Queue.Entries[2].EntryId));
        Assert.Equal(0, Starts(r));
        r.Frame(PlayCmd);
        Assert.Equal(0, Starts(r));
        r.Wait(65);   // autoplay
        Assert.False(r.Engine.TakePlayStart());
    }

    [Fact] // [AC-playback-plugin-21][EDGE-playback-plugin-117]
    public void Engine_RepeatedPlayWhileSwitching_OneStart()
    {
        var r = Engine3();
        r.Engine.ApplyFrame(new[] { PlayCmd, PlayCmd });
        r.Engine.ApplyFrame(new[] { PlayCmd });
        Assert.Equal(1, Starts(r));
    }

    [Fact] // [AC-playback-plugin-21][EDGE-playback-plugin-117]
    public void Engine_NextThenPlayFromIdle_DoesNotArm_PlayThenNextDoes()
    {
        var r = Engine3();
        r.Frame(new Cmd.Next(), PlayCmd);   // Next made it active first: this Play isn't from stop
        Assert.Equal(0, Starts(r));
        r.Frame(new Cmd.Stop());
        Starts(r);
        r.Frame(PlayCmd, new Cmd.Next());   // same frame
        Assert.Equal(1, Starts(r));
        r.Frame(new Cmd.Stop());
        Starts(r);
        r.Engine.ApplyFrame(new[] { PlayCmd });
        r.Engine.ApplyFrame(new[] { new Cmd.Next() });   // next frame, before the redraw
        Assert.Equal(1, Starts(r));
    }

    [Fact] // [EDGE-playback-plugin-119]
    public void Engine_PlayThenStopBeforeRedraw_NoStart()
    {
        var r = Engine3();
        r.Engine.ApplyFrame(new[] { PlayCmd });
        r.Engine.ApplyFrame(new[] { new Cmd.Stop() });
        Assert.Equal(0, Starts(r));
        r.Frame(PlayCmd, new Cmd.Stop());
        Assert.Equal(0, Starts(r));
    }

    [Fact] // [EDGE-playback-plugin-120]
    public void Engine_RetryAfterFailedFirstEntry_FiresOnceOnRecoveredSong()
    {
        var r = Engine3();
        r.Pen.FailSetOption["a (00:01:00)"] = 5;
        r.Frame(PlayCmd);
        Assert.Equal(1, Starts(r, frames: 20));
        Assert.Equal("b (00:01:00)", r.Selected);
    }

    [Fact] // [EDGE-playback-plugin-120]
    public void Engine_AllEntriesFail_NoStart_PlayLaterArmsAgain()
    {
        var r = Engine3();
        foreach (var o in new[] { "a (00:01:00)", "b (00:01:00)", "c (00:01:00)" }) r.Pen.FailSetOption[o] = 5;
        r.Frame(PlayCmd);
        Assert.Equal(0, Starts(r, frames: 20));
        r.Pen.FailSetOption.Clear();
        r.Add("a (00:01:00)");   // failed entries stay failed; a fresh one plays
        r.Frame(PlayCmd);
        Assert.Equal(1, Starts(r));
    }

    [Fact] // [EDGE-playback-plugin-120]
    public void Engine_ExplicitPlayOnBrokenRowFromIdle_DoesNotArm()
    {
        var r = Engine3();
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Frame(new Cmd.Play(r.Queue.Entries[1].EntryId));
        Assert.Equal(0, Starts(r, frames: 20));
    }

    [Fact] // [AC-playback-plugin-21][EDGE-playback-plugin-118][EDGE-playback-plugin-120]
    public void Engine_PlayFromIdle_RetryHitsGeneralErrorWhileIdle_LaterNextDoesNotFire()
    {
        var r = Engine3();
        r.Pen.FailSetOption["a (00:01:00)"] = 5;
        r.Engine.ApplyFrame(new[] { PlayCmd });   // a fails: retry pending, armed
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        Assert.Equal(0, Starts(r, frames: 4));
        r.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
        r.Pen.FailSetOption.Clear();
        r.Frame(new Cmd.Next());
        Assert.Equal(0, Starts(r));
    }

    [Fact] // [EDGE-playback-plugin-124]
    public void Engine_PlayWithPenumbraUnavailable_DoesNotArm()
    {
        var r = Engine3();
        r.Pen.Status = PenumbraStatus.Missing;
        r.Frame(PlayCmd);
        r.Pen.Status = PenumbraStatus.Available;
        Assert.Equal(0, Starts(r));
    }

    // ---------------------------------------------------------------- scheduler

    private sealed class Sched
    {
        public readonly FakeEmotePlayer Player = new();
        public readonly FakeClock Clock = new();
        public readonly FakeGameState Game = new();
        public readonly FakeLog Log = new();
        public readonly Configuration Config = new();
        public readonly PlayEmote Emote;

        public Sched(EmoteCatalog? catalog = null) => Emote = new PlayEmote(Player, catalog ?? FakeEmotePlayer.Catalog, Clock, Game, Log);

        public void Run(double seconds, bool playing = true, double step = 0.1)
        {
            for (double t = 0; t < seconds - 1e-9; t += step)
            {
                Clock.Advance(step);
                Emote.Tick(playing);
            }
        }

        public IEnumerable<string> Lines(string level) => Log.Lines.Where(l => l.Level == level).Select(l => l.Text);
    }

    [Fact] // [AC-playback-plugin-20]
    public void PlayEmote_RunsAtSettle_NotBefore_Once()
    {
        var s = new Sched();
        s.Emote.OnPlayStarted(s.Config);
        s.Run(0.9);
        Assert.Equal(0, s.Player.Calls);
        s.Run(0.2);
        Assert.Equal(new[] { StepDance }, s.Player.Played);
        s.Run(10);
        Assert.Single(s.Player.Played);
        Assert.False(s.Emote.Pending);
    }

    [Fact] // [AC-playback-plugin-23][EDGE-playback-plugin-121]
    public void PlayEmote_NotUnlocked_DropsAtOnce_NoCanPlayNoPlay_OneDebug()
    {
        var s = new Sched();
        s.Player.Unlocked = false;
        s.Emote.OnPlayStarted(s.Config);
        s.Run(6);
        Assert.Equal(1, s.Player.UnlockCalls);
        Assert.Equal(0, s.Player.CanPlayCalls + s.Player.PlayCalls);
        Assert.Equal(new[] { "[Pickles] Emote 101 skipped: not unlocked." }, s.Lines("Debug"));
    }

    [Fact] // [AC-playback-plugin-23][EDGE-playback-plugin-122]
    public void PlayEmote_TransientBlock_RunsWhenCleared_BeforeGiveUp()
    {
        var s = new Sched();
        s.Player.CanRun = false;
        s.Emote.OnPlayStarted(s.Config);
        s.Run(3);
        Assert.Empty(s.Player.Played);
        s.Player.CanRun = true;
        s.Run(0.2);
        Assert.Single(s.Player.Played);
    }

    [Fact] // [AC-playback-plugin-23][EDGE-playback-plugin-122]
    public void PlayEmote_StillBlockedAtGiveUp_DropsWithExactlyOneDebug()
    {
        var s = new Sched();
        s.Player.CanRun = false;
        s.Emote.OnPlayStarted(s.Config);
        s.Run(8);
        Assert.Empty(s.Player.Played);
        Assert.Equal(new[] { "[Pickles] Emote 101 skipped: couldn't run within 5 s." }, s.Lines("Debug"));
        int calls = s.Player.Calls;
        s.Run(3);
        Assert.Equal(calls, s.Player.Calls);
    }

    [Fact] // [EDGE-playback-plugin-122]
    public void PlayEmote_PlayReturnsFalse_CalledOnce_NoRetry()
    {
        var s = new Sched();
        s.Player.PlayResult = false;
        s.Emote.OnPlayStarted(s.Config);
        s.Run(6);
        Assert.Equal(1, s.Player.PlayCalls);
        Assert.Equal(new[] { "[Pickles] Emote 101 didn't start." }, s.Lines("Debug"));
    }

    [Fact] // [EDGE-playback-plugin-123]
    public void PlayEmote_PlayerAbsentAtDue_NoGameCall_ThenDrop()
    {
        var s = new Sched();
        s.Game.PlayerPresent = false;
        s.Emote.OnPlayStarted(s.Config);
        s.Run(6);
        Assert.Equal(0, s.Player.Calls);
        Assert.False(s.Emote.Pending);
        Assert.Single(s.Lines("Debug"));
    }

    [Fact] // [EDGE-playback-plugin-119]
    public void PlayEmote_SongNotPlaying_Cancels_AndCancelClearsPending()
    {
        var s = new Sched();
        s.Emote.OnPlayStarted(s.Config);
        s.Run(0.5, playing: false);
        Assert.False(s.Emote.Pending);
        s.Run(2);
        Assert.Equal(0, s.Player.Calls);
        s.Emote.OnPlayStarted(s.Config);
        s.Emote.Cancel();
        s.Run(2);
        Assert.Equal(0, s.Player.Calls);
    }

    [Fact] // [EDGE-playback-plugin-128]
    public void PlayEmote_UnlockUnknownWhileAbsentOrDisabled_NoUnlockCall()
    {
        var s = new Sched();
        s.Emote.Refresh(true, playerPresent: false, s.Config);
        Assert.Null(s.Emote.View(s.Config).Unlocked);
        s.Config.PlayEmoteEnabled = false;
        s.Emote.Refresh(true, playerPresent: true, s.Config);
        Assert.Equal(0, s.Player.UnlockCalls);
        s.Config.PlayEmoteEnabled = true;
        s.Emote.Refresh(false, playerPresent: true, s.Config);   // stale at start
        Assert.True(s.Emote.View(s.Config).Unlocked);
        s.Emote.Refresh(false, playerPresent: true, s.Config);   // not due, not stale
        Assert.Equal(1, s.Player.UnlockCalls);
    }

    [Fact] // [EDGE-playback-plugin-42][EDGE-playback-plugin-67]
    public void PlayEmote_DebugLines_ContainOnlyEmoteId()
    {
        var lines = new List<string>();
        foreach (Action<FakeEmotePlayer> setup in new Action<FakeEmotePlayer>[] { p => p.Unlocked = false, p => p.CanRun = false, p => p.PlayResult = false })
        {
            var s = new Sched();
            setup(s.Player);
            s.Emote.OnPlayStarted(s.Config);
            s.Run(7);
            lines.AddRange(s.Lines("Debug"));
        }
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l =>
        {
            Assert.Matches(@"^\[Pickles\] Emote \d+ (skipped: not unlocked|skipped: couldn't run within 5 s|didn't start)\.$", l);
            Assert.DoesNotContain("Step", l);
            Assert.DoesNotContain("/", l);
        });
    }

    [Theory] // [EDGE-playback-plugin-141]
    [InlineData("IsUnlocked")]
    [InlineData("CanPlay")]
    [InlineData("Play")]
    public void PlayEmote_PlayerThrows_DropsDisablesNoFurtherCalls_LogLimited(string member)
    {
        var s = new Sched();
        s.Emote.OnPlayStarted(s.Config);
        s.Player.ThrowOn = member;   // scheduled first, so the throw comes from Tick
        s.Run(2);
        Assert.True(s.Emote.Disabled);
        Assert.False(s.Emote.Pending);
        int calls = s.Player.Calls;
        for (int i = 0; i < 3; i++)
        {
            s.Emote.OnPlayStarted(s.Config);
            s.Emote.Refresh(true, true, s.Config);
            s.Run(60, step: 1);
        }
        Assert.Equal(calls, s.Player.Calls);
        var warn = Assert.Single(s.Lines("Warning"));
        Assert.Equal("[Pickles] Emotes are off until the plugin reloads: InvalidOperationException", warn);
        Assert.True(s.Emote.View(s.Config).EmotesOff);
    }

    [Fact] // [EDGE-playback-plugin-141]
    public void PlayEmote_RefreshThrowsOnIsUnlocked_Disables()
    {
        var s = new Sched();
        s.Player.ThrowOn = "IsUnlocked";
        s.Emote.Refresh(true, true, s.Config);
        Assert.True(s.Emote.Disabled);
    }

    [Fact] // [EDGE-playback-plugin-141][AC-playback-plugin-23]
    public void PlayEmote_Unavailable_TreatedAsDisabled_NoCalls_ViewShowsEmotesOff()
    {
        var s = new Sched();
        s.Player.Available = false;
        s.Emote.OnPlayStarted(s.Config);
        s.Emote.Refresh(true, true, s.Config);
        s.Run(6);
        Assert.Equal(0, s.Player.Calls);
        Assert.Empty(s.Lines("Debug"));
        var v = s.Emote.View(s.Config);
        Assert.Null(v.Unlocked);
        Assert.True(v.EmotesOff);
        Assert.Equal(new[] { Messages.EmotesOff }, SettingsViewModel.EmoteHints(v));
    }

    // ---------------------------------------------------------------- catalogue

    private static (uint, IReadOnlyList<string>) En(uint id, params string[] commands) => (id, commands);

    [Fact] // [AC-playback-plugin-22]
    public void Catalog_DefaultFromEnglishStepdanceCommand()
    {
        var c = FakeEmotePlayer.Catalog;
        Assert.Equal((ushort)101, c.DefaultId);
        Assert.Equal("Step Dance (/stepdance)", c.Effective(0)!.Label);
        Assert.True(c.Loaded);
    }

    [Fact] // [AC-playback-plugin-22][EDGE-playback-plugin-127]
    public void Catalog_NonEnglishClient_DefaultViaEnglish_ListShowsLocalNames()
    {
        var c = EmoteCatalog.Build(new[] { new EmoteRow(101, "Stepptanz", "/steptanz"), new EmoteRow(5, "Tanzen", "/tanzen") },
                                   new[] { En(101, "/stepdance"), En(5, "/dance") });
        Assert.Equal("Stepptanz", c.Effective(0)!.Name);
        Assert.Equal(new[] { "Stepptanz", "Tanzen" }, c.Choices.Select(x => x.Name));
    }

    [Fact] // [AC-playback-plugin-22][EDGE-playback-plugin-127]
    public void Catalog_ExcludesRowsWithoutNameOrCommand_AndIdsAboveUshort()
    {
        var c = EmoteCatalog.Build(new[]
        {
            new EmoteRow(0, "Zero", "/zero"), new EmoteRow(2, "", "/blank"), new EmoteRow(3, "NoCmd", " "),
            new EmoteRow(70000, "Huge", "/huge"), new EmoteRow(4, "Ok", "/ok"),
        }, Array.Empty<(uint, IReadOnlyList<string>)>());
        Assert.Equal(new[] { "Ok" }, c.Choices.Select(x => x.Name));
    }

    [Fact] // [AC-playback-plugin-22][EDGE-playback-plugin-127]
    public void Catalog_NoStepdance_DefaultNull_ExplicitStillFound()
    {
        var c = EmoteCatalog.Build(new[] { new EmoteRow(5, "Dance", "/dance") }, new[] { En(5, "/dance") });
        Assert.Null(c.DefaultId);
        Assert.Null(c.Effective(0));
        Assert.Equal("Dance", c.Effective(5)!.Name);
    }

    [Fact] // [AC-playback-plugin-22][EDGE-playback-plugin-127]
    public void Catalog_DuplicateMatches_LowestIdDefault_SortedByNameThenId_AliasMatches()
    {
        var c = EmoteCatalog.Build(new[] { new EmoteRow(9, "B", "/b"), new EmoteRow(7, "A", "/a2"), new EmoteRow(8, "A", "/a1") },
                                   new[] { En(9, "/stepdance"), En(8, "/x", "", "/STEPDANCE ") });
        Assert.Equal((ushort)8, c.DefaultId);
        Assert.Equal(new ushort[] { 7, 8, 9 }, c.Choices.Select(x => x.Id));
    }

    [Fact] // [AC-playback-plugin-22][EDGE-playback-plugin-127]
    public void Catalog_Empty_NotLoaded_NoChoices()
    {
        Assert.False(EmoteCatalog.Empty.Loaded);
        Assert.Empty(EmoteCatalog.Empty.Choices);
        Assert.Null(EmoteCatalog.Empty.Effective(0));
    }

    [Fact] // [EDGE-playback-plugin-127]
    public void Catalog_EnglishMissing_LocalListKept_DefaultMissing()
    {
        var c = EmoteCatalog.Build(new[] { new EmoteRow(1, "Dance", "/dance") }, Array.Empty<(uint, IReadOnlyList<string>)>());
        Assert.True(c.Loaded);
        Assert.Single(c.Choices);
        Assert.Null(c.DefaultId);
        Assert.Null(c.Effective(0));
        Assert.NotNull(c.Effective(1));
    }

    [Fact] // [EDGE-playback-plugin-125]
    public void Catalog_EffectiveUnknownId_Null() => Assert.Null(FakeEmotePlayer.Catalog.Effective(4242));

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

    [Fact] // [AC-playback-plugin-20][AC-playback-plugin-22]
    public void Controller_PlayFromIdle_DefaultStepDance_OneSecondAfterRedraw()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Update(2);   // select, then redraw
        Assert.Equal(1, r.Pen.Redraws);
        r.Wait(0.75);
        Assert.Empty(r.Emote.Played);
        r.Wait(0.5);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        r.Wait(10);
        Assert.Single(r.Emote.Played);
    }

    [Fact] // [AC-playback-plugin-20]
    public void Controller_SlashPlayAndRowPlay_FromIdle_Fire()
    {
        using var r = Rig();
        r.Controller.Post(new Cmd.Play(r.Snap.Queue[1].EntryId));   // a row's Play / double-click
        r.Wait(2);
        Assert.Single(r.Emote.Played);
        r.Emote.BusyAtStop = true;   // the emote waits for after the redraw
        r.Controller.Post(new Cmd.Stop());
        r.Wait(1);
        r.Controller.Post(CommandParser.Parse("play").Command!);   // /pickles play
        r.Wait(2);
        Assert.Equal(2, r.Emote.Played.Count);
        Assert.DoesNotContain((ushort)7, r.Emote.Played);   // Play cancelled the Stop emote's wait [AC-stop-emote-6]
    }

    [Fact] // [AC-playback-plugin-20][EDGE-playback-plugin-118]
    public void Controller_PlayAfterZoneChange_FiresAgain()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        r.Game.PlayerPresent = false;
        r.Wait(1);
        Assert.Equal(PlaybackState.Interrupted, r.Snap.Playback.State);
        r.Game.PlayerPresent = true;
        r.Wait(1);
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        Assert.Equal(2, r.Emote.Played.Count);
    }

    [Fact] // [AC-playback-plugin-21]
    public void Controller_NextPrevAutoplay_NoExtraEmote()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        r.Controller.Post(new Cmd.Next());
        r.Wait(2);
        r.Controller.Post(new Cmd.Previous());
        r.Wait(2);
        r.Wait(70);   // autoplay
        Assert.Single(r.Emote.Played);
    }

    [Fact] // [AC-playback-plugin-22]
    public void Controller_SetPlayEmoteId_UpdatesConfigSnapshotAndUses()
    {
        using var r = Rig();
        r.Controller.Post(new Edit.SetPlayEmoteId(16));
        r.Update();
        Assert.Equal(16, r.Config.PlayEmoteId);
        Assert.Equal("Wave", r.Snap.PlayEmote!.Effective!.Name);
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        Assert.Equal(new ushort[] { 16 }, r.Emote.Played);
    }

    [Fact] // [AC-playback-plugin-22]
    public void Controller_SetPlayEmoteEnabledFalse_PlayDoesNoEmote_NoGameCalls()
    {
        using var r = Rig(x => x.Config.StopEmoteEnabled = false);   // its unlock refresh would call the game too
        r.Controller.Post(new Edit.SetPlayEmoteEnabled(false));
        r.Update();
        int calls = r.Emote.Calls;
        r.Controller.Post(PlayCmd);
        r.Wait(7);
        Assert.False(r.Config.PlayEmoteEnabled);
        Assert.Equal(calls, r.Emote.Calls);
    }

    [Fact] // [AC-playback-plugin-22]
    public void Controller_ToggleAndPickSameFrame_BothApply()
    {
        using var r = Rig();
        r.Controller.Post(new Edit.SetPlayEmoteEnabled(false));
        r.Controller.Post(new Edit.SetPlayEmoteId(5));
        r.Update();
        Assert.False(r.Config.PlayEmoteEnabled);
        Assert.Equal(5, r.Config.PlayEmoteId);
    }

    [Fact] // [EDGE-playback-plugin-119]
    public void Controller_DisableOrStopDuringSettle_Cancels()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Controller.Post(new Edit.SetPlayEmoteEnabled(false));
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
        r.Controller.Post(new Edit.SetPlayEmoteEnabled(true));
        r.Controller.Post(new Cmd.Stop());
        r.Wait(1);
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
    }

    [Fact] // [EDGE-playback-plugin-124]
    public void Controller_PenumbraUnavailable_PlayDropped_NoEmote()
    {
        using var r = Rig();
        r.Pen.NextStatus = PenumbraStatus.Missing;
        r.Wait(6);
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Wait(6);
        Assert.Empty(r.Emote.Played);
    }

    [Fact] // [EDGE-playback-plugin-123]
    public void Controller_CharacterAbsentAtPlay_EmoteOnlyAfterHeldRedraw()
    {
        using var r = Rig();
        r.Game.PlayerPresent = false;
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Equal(0, r.Pen.Redraws);
        Assert.Empty(r.Emote.Played);
        r.Game.PlayerPresent = true;
        r.Update();
        r.Wait(1.5);
        Assert.Single(r.Emote.Played);
    }

    [Fact] // [EDGE-playback-plugin-125]
    public void Controller_UnknownConfiguredId_NoEmote_SnapshotFlagsUnknown_ConfigKept()
    {
        var config = new Configuration { PlayEmoteId = 4242, StopEmoteEnabled = false };
        using var r = new ControllerRig(config);
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(PlayCmd);
        r.Wait(7);
        Assert.Equal(0, r.Emote.UnlockCalls + r.Emote.CanPlayCalls);
        Assert.Empty(r.Emote.Played);
        Assert.Equal(4242, r.Config.PlayEmoteId);
        Assert.Null(r.Snap.PlayEmote!.Effective);
        Assert.Contains(Messages.EmoteNotInGame(4242), SettingsViewModel.EmoteHints(r.Snap.PlayEmote));
    }

    [Fact] // [AC-playback-plugin-23][EDGE-playback-plugin-121]
    public void Controller_NotUnlocked_SnapshotUnlockedFalse_SongStillPlays_NoMessage()
    {
        using var r = Rig(x => x.Emote.Unlocked = false);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.False(r.Snap.PlayEmote!.Unlocked);
        Assert.Null(r.Snap.Playback.Message);
        Assert.Null(r.Snap.EditMessage);
        Assert.Empty(r.Emote.Played);
    }

    [Fact] // [EDGE-playback-plugin-127]
    public void Controller_EmptyCatalog_PlaybackWorks_NoEmote_ListNotLoaded()
    {
        using var r = Rig(x => x.Emotes = EmoteCatalog.Empty);
        r.Controller.Post(PlayCmd);
        r.Wait(7);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.Equal(0, r.Emote.Calls);
        Assert.False(r.Snap.PlayEmote!.ListLoaded);
    }

    [Fact] // [EDGE-playback-plugin-126][EDGE-playback-plugin-74][AC-playback-plugin-13]
    public void Controller_RapidEmoteEdits_SavesThrottled_SameValueNoSave()
    {
        using var r = Rig();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        int saves = r.Saves;
        for (int i = 0; i < 20; i++)
        {
            r.Controller.Post(new Edit.SetPlayEmoteId(i % 2 == 0 ? 5 : 16));
            r.Controller.Post(new Edit.SetPlayEmoteEnabled(i % 2 == 0));
            r.Update();
        }
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.InRange(r.Saves - saves, 1, 2);
        saves = r.Saves;
        r.Controller.Post(new Edit.SetPlayEmoteId(r.Config.PlayEmoteId));
        r.Controller.Post(new Edit.SetPlayEmoteEnabled(r.Config.PlayEmoteEnabled));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.Equal(saves, r.Saves);
    }

    [Fact] // [EDGE-playback-plugin-34]
    public void Controller_PendingEmote_NoGameCallAtFlushOrDispose()
    {
        var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Wait(0.5);
        int calls = r.Emote.Calls;
        r.Controller.FlushConfig();
        r.Dispose();
        Assert.Empty(r.Emote.Played);
        Assert.Equal(calls, r.Emote.Calls);
    }

    [Theory] // [EDGE-playback-plugin-141][AC-playback-plugin-23][AC-playback-plugin-13]
    [InlineData("IsUnlocked")]
    [InlineData("Play")]
    public void Controller_ThrowingEmotePlayer_PlaybackAdvances_EditsApply_SaveThrottled_LogBounded(string member)
    {
        using var r = Rig(x => x.Emote.ThrowOn = member);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        r.Controller.Post(new Edit.AddToQueue(new[] { r.Key("c (00:01:00)") }));
        r.Wait(61);
        Assert.Equal("b (00:01:00)", r.Pen.Selected("Muzik", "Love"));
        Assert.Equal(4, r.Snap.Queue.Count);
        Assert.True(r.Saves > 0);
        Assert.True(r.Snap.PlayEmote!.EmotesOff);
        Assert.InRange(r.Log.Lines.Count(l => l.Level == "Warning" && l.Text.Contains("Emotes")), 1, 2);
        Assert.DoesNotContain(r.Log.Lines, l => l.Level == "Error");
    }

    [Fact] // [AC-playback-plugin-29][AC-stop-emote-3]
    public void Controller_Stop_EndsTheEmoteWeStarted_Once()
    {
        using var r = Rig(x => x.Config.StopEmoteEnabled = false);   // the local stop only, as before the Stop emote
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        Assert.Single(r.Emote.Played);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Single(r.Emote.Stopped);   // nothing left to stop
    }

    [Fact] // [AC-playback-plugin-29]
    public void Controller_StopBeforeEmoteRan_CancelsIt_NothingToEnd()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
    }

    [Fact] // [AC-playback-plugin-29]
    public void Controller_NextOrEmoteChangedByDj_NotEnded()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        r.Controller.Post(new Cmd.Next());
        r.Wait(2);
        Assert.Empty(r.Emote.Stopped);   // only Stop ends it
        r.Emote.StillDoing = false;      // the DJ moved or did another emote
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Empty(r.Emote.Stopped);
        r.Wait(4);
        Assert.DoesNotContain((ushort)7, r.Emote.Played);   // no Stop emote either
        Assert.Contains(r.Log.Lines, l => l.Text == "[Pickles] Stop emote 7 skipped: not dancing at Stop.");
    }

    [Fact] // [AC-playback-plugin-29][EDGE-playback-plugin-141]
    public void Controller_StopThrows_Disables_PlaybackStillStops()
    {
        using var r = Rig(x => { x.Emote.ThrowOn = "StopIfDoing"; x.Config.StopEmoteEnabled = false; });
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(1);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.True(r.Snap.PlayEmote!.EmotesOff);
    }

    [Fact] // [AC-playback-plugin-29]
    public void Controller_QueueRanOutThenStop_DoesNotEndDjsOwnEmote()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        Assert.Single(r.Emote.Played);
        r.Wait(65);   // the queue runs out: silence, then idle
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        r.Controller.Post(new Cmd.Stop());   // the DJ now does /stepdance themselves, then presses Stop
        r.Update();
        Assert.Single(r.Emote.Stopped);   // our own dance, at the queue's end; not the DJ's
    }

    [Fact] // [EDGE-playback-plugin-34]
    public void Controller_Dispose_CancelsPendingEmote()
    {
        var src = File.ReadAllText(Path.Combine(SourceRoot(), "Playback", "PlaybackController.cs"));
        int dispose = src.IndexOf("public void Dispose()", StringComparison.Ordinal);
        Assert.True(dispose > 0);
        Assert.Contains("playEmote.Cancel();", src[dispose..(dispose + 120)]);
    }

    [Fact] // [AC-playback-plugin-29]
    public void PlayEmote_PlayReturnedFalse_StopEndsNothing()
    {
        var s = new Sched();
        s.Player.PlayResult = false;
        s.Emote.OnPlayStarted(s.Config);
        s.Run(2);
        Assert.Null(s.Emote.OnStop());   // nothing for the Stop emote to end
        Assert.Empty(s.Player.Stopped);
    }

    // ---------------------------------------------------------------- config

    [Fact] // [AC-playback-plugin-22]
    public void Defaults_PlayEmoteOn_IdZero()
    {
        var c = new Configuration();
        Assert.True(c.PlayEmoteEnabled);
        Assert.Equal(0, c.PlayEmoteId);
    }

    [Fact] // [AC-playback-plugin-22][AC-playback-plugin-10]
    public void RoundTrip_PreservesPlayEmoteFields()
    {
        var json = JsonConvert.SerializeObject(new Configuration { PlayEmoteEnabled = false, PlayEmoteId = 16 });
        var back = JsonConvert.DeserializeObject<Configuration>(json)!;
        Assert.False(back.PlayEmoteEnabled);
        Assert.Equal(16, back.PlayEmoteId);
    }

    [Fact] // [EDGE-playback-plugin-126]
    public void OldJsonWithoutPlayEmoteFields_LoadsOnAndDefault()
    {
        var back = JsonConvert.DeserializeObject<Configuration>("{\"Version\":1,\"SwitchDelaySeconds\":3.0}")!;
        Assert.True(back.PlayEmoteEnabled);
        Assert.Equal(0, back.PlayEmoteId);
    }

    [Theory] // [EDGE-playback-plugin-125]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(65535, 65535)]
    [InlineData(65536, 0)]
    [InlineData(int.MaxValue, 0)]
    public void ClampEmoteId_Theory(int id, int expected)
    {
        Assert.Equal(expected, Configuration.ClampEmoteId(id));
        var c = JsonConvert.DeserializeObject<Configuration>("{\"PlayEmoteId\":" + id + "}")!;
        c.Clamp();
        Assert.Equal(expected, c.PlayEmoteId);
    }

    // ---------------------------------------------------------------- settings

    private static PlayEmoteView View(int id = 0, bool enabled = true, bool? unlocked = null, EmoteCatalog? catalog = null, bool off = false)
    {
        var c = catalog ?? FakeEmotePlayer.Catalog;
        return new PlayEmoteView(enabled, id, c.Effective(id), c.Choices, c.Loaded, c.Loaded && id == 0 && c.DefaultId == null, unlocked, off);
    }

    private static ControllerSnapshot SnapWith(PlayEmoteView v) => ControllerSnapshot.Initial with { PlayEmote = v };

    [Fact] // [AC-playback-plugin-22]
    public void ToggleEmote_PostsSetPlayEmoteEnabled_PickEmote_PostsSetPlayEmoteId()
    {
        var edits = new List<EditCommand>();
        var vm = new SettingsViewModel(edits.Add);
        vm.ToggleEmote(SnapWith(View()));
        vm.EmoteFilter = "wa";
        vm.PickEmote(16);
        Assert.Equal(new EditCommand[] { new Edit.SetPlayEmoteEnabled(false), new Edit.SetPlayEmoteId(16) }, edits);
        Assert.Equal("", vm.EmoteFilter);
    }

    [Fact] // [AC-playback-plugin-22][EDGE-playback-plugin-128]
    public void FilterEmotes_MatchesNameOrCommandCaseInsensitive_NoMatchEmpty()
    {
        var all = FakeEmotePlayer.Catalog.Choices;
        Assert.Equal(new[] { "Dance", "Step Dance" }, SettingsViewModel.FilterEmotes(all, "DANCE").Select(c => c.Name));
        Assert.Equal(new[] { "Wave" }, SettingsViewModel.FilterEmotes(all, "/wa").Select(c => c.Name));
        Assert.Equal(4, SettingsViewModel.FilterEmotes(all, "  ").Count);
        Assert.Empty(SettingsViewModel.FilterEmotes(all, "zzz"));
    }

    [Fact] // [AC-playback-plugin-22][EDGE-playback-plugin-125]
    public void EmotePreview_Default_UnknownId_AndHint()
    {
        Assert.Equal("Step Dance (/stepdance)", SettingsViewModel.EmotePreview(View()));
        Assert.Equal("Unknown emote #4242", SettingsViewModel.EmotePreview(View(4242)));
        Assert.Equal(new[] { "Emote #4242 isn't in this game version. Pick another." }, SettingsViewModel.EmoteHints(View(4242)));
        var noDefault = EmoteCatalog.Build(new[] { new EmoteRow(5, "Dance", "/dance") }, Array.Empty<(uint, IReadOnlyList<string>)>());
        Assert.Equal("Choose an emote", SettingsViewModel.EmotePreview(View(catalog: noDefault)));
    }

    [Fact] // [EDGE-playback-plugin-127]
    public void EmoteHints_DefaultMissing_ListNotLoaded()
    {
        var noDefault = EmoteCatalog.Build(new[] { new EmoteRow(5, "Dance", "/dance") }, Array.Empty<(uint, IReadOnlyList<string>)>());
        Assert.Equal(new[] { Messages.EmoteDefaultMissing }, SettingsViewModel.EmoteHints(View(catalog: noDefault)));
        Assert.Equal(new[] { Messages.EmoteListUnreadable }, SettingsViewModel.EmoteHints(View(catalog: EmoteCatalog.Empty)));
    }

    [Fact] // [AC-playback-plugin-23][EDGE-playback-plugin-121][EDGE-playback-plugin-128]
    public void EmoteHints_NotUnlockedWarn_NullUnlockedNoWarn_DisabledNone()
    {
        Assert.Equal(new[] { "Not unlocked on this character, so it's skipped." }, SettingsViewModel.EmoteHints(View(unlocked: false)));
        Assert.Empty(SettingsViewModel.EmoteHints(View(unlocked: null)));
        Assert.Empty(SettingsViewModel.EmoteHints(View(unlocked: true)));
        Assert.Empty(SettingsViewModel.EmoteHints(View(unlocked: false, enabled: false)));
    }

    [Fact] // [EDGE-playback-plugin-141][AC-playback-plugin-23]
    public void EmoteHints_EmotesOff_OnlyThatWarning()
    {
        Assert.Equal(new[] { "Emotes are off until the plugin reloads (a game error)." }, SettingsViewModel.EmoteHints(View(unlocked: false, off: true)));
    }

    [Fact] // [AC-playback-plugin-5][AC-playback-plugin-22]
    public void SettingsHelp_ExactAndUsed()
    {
        Assert.Equal("Only between songs during autoplay; Play, Next, Prev and Stop switch at once.", Messages.DelayHelp);
        Assert.Contains("it replaces any emote you're doing", Messages.EmoteHelp);
        Assert.EndsWith("Expressions are picked under Expression.", Messages.EmoteHelp);   // QA: On Play points to the Expression picker
        var src = File.ReadAllText(Path.Combine(SourceRoot(), "Gui", "SettingsWindow.cs"));
        Assert.Contains("Messages.DelayHelp", src);
        Assert.Contains("Messages.EmoteHelp", src);
    }

    [Fact] // [AC-playback-plugin-12]
    public void SongMods_SelectedFirst_ThenMostSongs_ThenName()
    {
        var mods = new[]
        {
            new SongModChoice("d1", "Small", 2, false, false), new SongModChoice("d2", "Big", 60, false, false),
            new SongModChoice("d3", "Mine", 4, true, false), new SongModChoice("d4", "Also", 20, true, false),
            new SongModChoice("d5", "Alpha", 2, false, false),
        };
        Assert.Equal(new[] { "Also", "Mine", "Big", "Alpha", "Small" }, SettingsViewModel.OrderSongMods(mods).Select(m => m.Name));
    }

    [Fact] // [AC-playback-plugin-12]
    public void Settings_SectionsUseHeadingLines_SongModsOrdered()
    {
        var src = File.ReadAllText(Path.Combine(SourceRoot(), "Gui", "SettingsWindow.cs"));
        foreach (var t in new[] { "HeadSongSwitch", "HeadOnPlay", "HeadSongMods" }) Assert.Contains($"Shiny.SectionHeading(p, Strings.Settings.{t})", src);   // English: EnglishPins
        Assert.Contains("SettingsViewModel.OrderSongMods(s.SongMods)", src);
    }

    // ---------------------------------------------------------------- dance change: loop restart

    private static void Played(Sched s)
    {
        s.Emote.OnPlayStarted(s.Config);
        s.Run(2);
        Assert.Equal(new[] { StepDance }, s.Player.Played);
    }

    [Fact] // [AC-dance-loops-1][EDGE-dance-loops-10]
    public void PlayEmote_DanceChange_RestartsLoopAtSettle_Once()
    {
        var s = new Sched();
        Played(s);
        int unlocks = s.Player.UnlockCalls, cans = s.Player.CanPlayCalls;
        s.Emote.OnDanceChanged(s.Config);
        s.Run(0.9);
        Assert.Equal(0, s.Player.RestartCalls);
        Assert.True(s.Emote.Pending);
        s.Run(0.2);
        Assert.Equal(new[] { (StepDance, (ushort)1101) }, s.Player.Restarted);
        Assert.False(s.Emote.Pending);
        s.Run(10);
        Assert.Equal(1, s.Player.RestartCalls);
        Assert.Equal(1, s.Player.PlayCalls);   // never the full emote again
        Assert.Equal((unlocks, cans), (s.Player.UnlockCalls, s.Player.CanPlayCalls));
    }

    [Theory] // [AC-dance-loops-4][EDGE-dance-loops-1]
    [InlineData(0u)]
    [InlineData(70000u)]
    public void PlayEmote_DanceChange_NoLoopTimeline_NothingRuns(uint loop)
    {
        var catalog = EmoteCatalog.Build(new[] { new EmoteRow(StepDance, "Step Dance", "/stepdance", LoopTimelineId: loop) },
                                         new (uint, IReadOnlyList<string>)[] { (StepDance, new[] { "/stepdance" }) });
        var s = new Sched(catalog);
        Played(s);
        s.Emote.OnDanceChanged(s.Config);
        s.Run(3);
        Assert.Equal(0, s.Player.RestartCalls);
        Assert.Equal(1, s.Player.PlayCalls);
        Assert.Contains(s.Lines("Debug"), l => l.Contains("no loop animation"));
        Assert.False(s.Emote.Pending);
        Assert.Equal(StepDance, s.Emote.OnStop());
    }

    [Fact] // [AC-dance-loops-4][EDGE-dance-loops-13]
    public void EmoteCatalog_LoopTimeline_ListedRowsInRangeOnly()
    {
        var c = EmoteCatalog.Build(new[]
        {
            new EmoteRow(1, "A", "/a", LoopTimelineId: 1101), new EmoteRow(2, "B", "/b", LoopTimelineId: 0),
            new EmoteRow(3, "C", "/c", LoopTimelineId: 70000), new EmoteRow(4, "D", "", LoopTimelineId: 1104),
        }, Array.Empty<(uint, IReadOnlyList<string>)>());
        Assert.Equal((ushort)1101, c.LoopTimeline(1));
        Assert.Null(c.LoopTimeline(2));
        Assert.Null(c.LoopTimeline(3));
        Assert.Null(c.LoopTimeline(4));   // not listed: no command
        Assert.Null(c.LoopTimeline(99));
        Assert.Null(EmoteCatalog.Empty.LoopTimeline(1));
    }

    [Fact] // [AC-dance-loops-7][EDGE-dance-loops-3]
    public void PlayEmote_RestartThrows_EmotesOff_OneWarning()
    {
        var s = new Sched();
        Played(s);
        s.Player.ThrowOn = "RestartLoop";
        s.Emote.OnDanceChanged(s.Config);
        s.Run(2);
        Assert.True(s.Emote.Disabled);
        Assert.False(s.Emote.Pending);
        Assert.Single(s.Lines("Warning"));
        Assert.Empty(OutcomeLines(s));
        int calls = s.Player.Calls;
        s.Emote.OnPlayStarted(s.Config);
        s.Emote.OnDanceChanged(s.Config);
        s.Run(3);
        Assert.Equal(calls, s.Player.Calls);
    }

    [Theory] // [AC-song-start-log-11]
    [InlineData("ok", "loop restarted at +1.0 s")]
    [InlineData("refused", "loop restart refused at +1.0 s: not in an emote loop")]
    [InlineData("setting", "loop restart not attempted: it is turned off")]
    [InlineData("notours", "loop restart not attempted: Cue-cumber didn't start this emote")]
    [InlineData("left", "loop restart not attempted: the character isn't in that emote any more")]
    [InlineData("throws", "loop restart not attempted: emotes are off")]
    [InlineData("nobody", "loop restart not attempted: couldn't run within 5 s")]
    [InlineData("cancel", "loop restart cancelled")]
    [InlineData("noloop", "loop restart not attempted: the emote has no loop animation")]
    [InlineData("off", "loop restart not attempted: emotes are off")]
    [InlineData("unplayed", "On Play emote ran at +1.0 s")]   // the full emote is still to run: it covers the new dance
    public void LoopRestart_EveryOutcomeHasItsReason(string what, string text)
    {
        var s = new Sched(what != "noloop" ? null : EmoteCatalog.Build(new[] { new EmoteRow(StepDance, "Step Dance", "/stepdance") },
                                                                       new (uint, IReadOnlyList<string>)[] { (StepDance, new[] { "/stepdance" }) }));
        if (what == "unplayed") s.Emote.OnPlayStarted(s.Config);
        else if (what != "notours") Played(s);
        if (what == "off") TurnOff(s);
        switch (what)
        {
            case "refused": (s.Player.RestartResult, s.Player.RestartRefusal) = (false, "not in an emote loop"); break;
            case "setting": s.Config.CueRerunEmote = false; break;
            case "left": s.Player.StillDoing = false; break;
            case "throws": s.Player.ThrowOn = "RestartLoop"; break;
            case "nobody": s.Game.PlayerPresent = false; break;
        }
        s.Emote.OnDanceChanged(s.Config);
        if (what == "cancel") s.Emote.Cancel(); else s.Run(6);
        Assert.Equal((false, text), (s.Emote.Latest.Pending, s.Emote.Latest.Text));
        Assert.Equal(what is "ok" or "unplayed", s.Emote.Latest.RanAt != null);
    }

    [Theory] // [AC-song-start-log-11]
    [InlineData("ok", "On Play emote ran at +1.0 s")]
    [InlineData("setting", "On Play emote not run: it is turned off")]
    [InlineData("locked", "On Play emote not run: not unlocked")]
    [InlineData("busy", "On Play emote not run: couldn't run within 5 s")]
    [InlineData("refused", "On Play emote not run: the game didn't start it")]
    [InlineData("throws", "On Play emote not run: emotes are off")]
    [InlineData("cancel", "On Play emote cancelled")]
    [InlineData("nochoice", "On Play emote not run: no emote is chosen")]
    [InlineData("off", "On Play emote not run: emotes are off")]
    public void OnPlayEmote_EveryOutcomeHasItsReason(string what, string text)
    {
        var s = new Sched(what == "nochoice" ? EmoteCatalog.Empty : null);
        switch (what)
        {
            case "off": TurnOff(s); break;
            case "setting": s.Config.PlayEmoteEnabled = false; break;
            case "locked": s.Player.Unlocked = false; break;
            case "busy": s.Player.CanRun = false; break;
            case "refused": s.Player.PlayResult = false; break;
            case "throws": s.Player.Throw = true; break;
        }
        s.Emote.OnPlayStarted(s.Config);
        if (what == "cancel") s.Emote.Cancel(); else s.Run(6);
        Assert.Equal((false, text), (s.Emote.Latest.Pending, s.Emote.Latest.Text));
    }

    private static void TurnOff(Sched s)
    {
        s.Player.Throw = true;
        s.Emote.OnPlayStarted(s.Config);
        s.Run(2);
        Assert.True(s.Emote.Disabled);
    }

    private static readonly string[] Outcomes = { "loop restarted", "loop didn't restart", "no loop animation" };

    private static List<string> OutcomeLines(Sched s) => s.Lines("Debug").Where(l => Outcomes.Any(l.Contains)).ToList();

    [Fact] // [AC-dance-loops-8]
    public void PlayEmote_Restart_LogsExactlyOneOutcomeLine()
    {
        var s = new Sched();
        Played(s);
        s.Emote.OnDanceChanged(s.Config);
        s.Run(2);
        Assert.Equal(new[] { "[Pickles] Emote 101: loop restarted (timeline 1101)." }, OutcomeLines(s));
        var r = new Sched();
        Played(r);
        r.Player.RestartResult = false;
        r.Emote.OnDanceChanged(r.Config);
        r.Run(2);
        Assert.Equal(new[] { "[Pickles] Emote 101 loop didn't restart (not in its loop, blocked or not drawn)." }, OutcomeLines(r));
        var n = new Sched(EmoteCatalog.Build(new[] { new EmoteRow(StepDance, "Step Dance", "/stepdance") },
                                             new (uint, IReadOnlyList<string>)[] { (StepDance, new[] { "/stepdance" }) }));
        Played(n);
        n.Emote.OnDanceChanged(n.Config);
        n.Run(2);
        Assert.Equal(new[] { "[Pickles] Emote 101 skipped: no loop animation." }, OutcomeLines(n));
    }

    [Fact] // [EDGE-dance-loops-5]
    public void PlayEmote_DanceChange_PlayerAbsent_GivesUpAt5s()
    {
        var s = new Sched();
        Played(s);
        s.Game.PlayerPresent = false;
        s.Emote.OnDanceChanged(s.Config);
        s.Run(4.8);
        Assert.True(s.Emote.Pending);
        s.Run(0.4);
        Assert.False(s.Emote.Pending);
        Assert.Equal(0, s.Player.RestartCalls);
        Assert.Contains(s.Lines("Debug"), l => l.Contains("couldn't run within 5 s"));
    }

    [Fact] // [EDGE-dance-loops-6]
    public void PlayEmote_DanceChange_NotPlaying_Dropped()
    {
        var s = new Sched();
        Played(s);
        s.Emote.OnDanceChanged(s.Config);
        s.Run(0.3, playing: false);
        Assert.False(s.Emote.Pending);
        s.Run(3);
        Assert.Equal(0, s.Player.RestartCalls);
    }

    [Fact] // [EDGE-dance-loops-8]
    public void PlayEmote_RestartPending_StopThenPlayFromStop_FullPlay()
    {
        var s = new Sched();
        Played(s);
        s.Emote.OnDanceChanged(s.Config);
        s.Run(0.3);
        Assert.Equal(StepDance, s.Emote.OnStop());
        s.Emote.OnPlayStarted(s.Config);
        s.Run(2);
        Assert.Equal(new[] { StepDance, StepDance }, s.Player.Played);
        Assert.Equal(0, s.Player.RestartCalls);
    }

    [Fact] // [EDGE-dance-loops-9]
    public void PlayEmote_TwoDanceChangesWhilePending_OneRestart_SettlesAfterTheSecond()
    {
        var s = new Sched();
        Played(s);
        s.Emote.OnDanceChanged(s.Config);
        s.Run(0.5);
        s.Emote.OnDanceChanged(s.Config);
        s.Run(0.9);
        Assert.Equal(0, s.Player.RestartCalls);   // not 1 s after the first: the second redraw needs its own settle
        s.Run(3);
        Assert.Equal(1, s.Player.RestartCalls);
    }

    [Fact] // [AC-silent-start-restart-5]
    public void RestartSilentLoop_LeavesPlayedIdPendingAndLatest()
    {
        var s = new Sched();   // the DJ started it by hand
        var latest = s.Emote.Latest;
        Assert.Null(s.Emote.RestartSilentLoop(StepDance));
        Assert.Equal(new[] { (StepDance, (ushort)1101) }, s.Player.Restarted);
        Assert.Equal((false, latest), (s.Emote.Pending, s.Emote.Latest));
        Assert.Empty(s.Player.Played);
        Assert.Null(s.Emote.OnStop());

        s = new Sched();       // Cue-cumber started it: Stop still ends it
        Played(s);
        latest = s.Emote.Latest;
        Assert.Null(s.Emote.RestartSilentLoop(StepDance));
        Assert.Equal(latest, s.Emote.Latest);
        Assert.Equal(StepDance, s.Emote.OnStop());
    }

    [Theory] // [EDGE-silent-start-restart-10][EDGE-silent-start-restart-11]
    [InlineData("off", "emotes are off", 0)]
    [InlineData("throws", "emotes are off", 1)]
    [InlineData("pending", "an emote is still to run", 0)]
    [InlineData("noloop", "the emote has no loop animation", 0)]
    [InlineData("refused", "the character is busy", 1)]
    [InlineData("unknown", "?", 1)]
    public void RestartSilentLoop_EveryRefusalHasItsReason(string what, string why, int calls)
    {
        var s = new Sched();
        switch (what)
        {
            case "off": TurnOff(s); break;
            case "throws": s.Player.ThrowOn = "RestartLoop"; break;
            case "pending": s.Emote.OnPlayStarted(s.Config); break;
            case "refused": (s.Player.RestartResult, s.Player.RestartRefusal) = (false, "the character is busy"); break;
            case "unknown": s.Player.RestartResult = false; break;
        }
        Assert.Equal(why, s.Emote.RestartSilentLoop(what == "noloop" ? (ushort)999 : StepDance));
        Assert.Equal(calls, s.Player.RestartCalls);
        Assert.Empty(s.Player.Restarted);
    }

    [Fact] // [AC-dance-loops-1]
    public void EmoteSheet_LoopIsActionTimelineZero()
    {
        var text = File.ReadAllText(Path.Combine(SourceRoot(), "Emotes", "EmoteSheet.cs"));
        Assert.Contains("e.ActionTimeline[0].RowId", text);
    }

    [Fact] // [AC-dance-loops-1][EDGE-dance-loops-11][EDGE-dance-loops-14]
    public void GameEmotePlayer_RestartLoop_LocalTimelineOnly()
    {
        var text = File.ReadAllText(Path.Combine(SourceRoot(), "Emotes", "GameEmotePlayer.cs"));
        int start = text.IndexOf("public bool RestartLoop(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = text.IndexOf("return Fail(e); }", start, StringComparison.Ordinal);
        var body = text[start..(end + "return Fail(e); }".Length)];
        foreach (var need in new[] { "clientState.IsGPosing", "!clientState.IsLoggedIn", "Blocked()", "chara->DrawObject == null",
                                     "Looping(chara, emoteId)", "TimelineSequencer.PlayTimeline(", "catch (Exception e) { return Fail(e); }" })
            Assert.Contains(need, body);
        int call = body.IndexOf("TimelineSequencer.PlayTimeline(", StringComparison.Ordinal);
        Assert.True(body.IndexOf("chara->DrawObject == null", StringComparison.Ordinal) < call);
        Assert.True(body.IndexOf("Looping(chara, emoteId)", StringComparison.Ordinal) < call);
        Assert.DoesNotContain("ExecuteEmote", body);
        Assert.DoesNotContain("EmoteManager", body);
    }

    // ---------------------------------------------------------------- source scans

    internal static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "PicklesPlayback", "Emotes"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "PicklesPlayback");
    }

    private static IEnumerable<(string Rel, string Text)> Sources() =>
        Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Select(f => (Path.GetRelativePath(SourceRoot(), f).Replace('\\', '/'), File.ReadAllText(f)));

    [Fact] // [AC-playback-plugin-23]
    public void Project_NeverSendsChat_OnlyGameEmotePlayerCallsGame()
    {
        foreach (var (rel, text) in Sources())
        {
            foreach (var banned in new[] { "SendMessage", "ProcessChatBox", "ProcessCommand", "ExecuteCommand" })
                Assert.False(text.Contains(banned), $"{rel} mentions {banned}");
            if (rel != "Plugin.cs")
            {
                Assert.False(text.Contains("IChatGui"), rel);
                Assert.False(Regex.IsMatch(text, @"\bChat\."), rel);
            }
            else Assert.All(Regex.Matches(text, @"\bChat\.\w+\(").Select(m => m.Value), m => Assert.Equal("Chat.Print(", m));
            if (rel != "Emotes/EmoteCatalog.cs")   // [AC-stop-emote-1]
            {
                Assert.False(text.Contains("\"/stepdance\""), rel);
                Assert.False(text.Contains("\"/bow\""), rel);
                Assert.False(text.Contains("\"/smile\""), rel);   // [AC-expression-emote-2]
            }
            if (rel != "Emotes/GameEmotePlayer.cs")
                foreach (var native in new[] { "ExecuteEmote(", "EmoteManager", "UIState", "TimelineSequencer" })   // [AC-dance-loops-1]
                    Assert.False((rel == "Interop/GameSongStartProbe.cs" ? text.Replace("TimelineSequencer.TimelineIds[0]", "").Replace("TimelineSequencer.SchedulerTimelines[0].Value != null", "") : text).Contains(native), $"{rel} mentions {native}");   // the probe only reads the id
            if (rel.StartsWith("Gui/"))
                Assert.False(Regex.IsMatch(text, @"\b(IEmotePlayer|GameEmotePlayer|NullEmotePlayer)\b|new (PlayEmote|ExpressionEmote)\("), $"{rel} reaches the emote player");
        }
    }

    [Fact] // [AC-playback-plugin-23][EDGE-playback-plugin-141]
    public void GameEmotePlayer_BlocksOnConditionFlags_AndGuardsCalls()
    {
        var text = File.ReadAllText(Path.Combine(SourceRoot(), "Emotes", "GameEmotePlayer.cs"));
        foreach (var flag in new[] { "InCombat", "Mounted", "RidingPillion", "Mounting", "BetweenAreas", "BetweenAreas51", "OccupiedInCutSceneEvent",
                                     "WatchingCutscene", "WatchingCutscene78", "Unconscious", "Casting", "Jumping", "InFlight", "Performing",
                                     "LoggingOut", "Transformed" })
            Assert.Contains($"condition[ConditionFlag.{flag}]", text);
        Assert.Contains("clientState.IsGPosing", text);
        Assert.Contains("clientState.IsLoggedIn", text);
        Assert.Contains("e.GetType().Name", text);   // the warning names the exception type only
        Assert.Contains("public bool Available => !unavailable;", text);
        Assert.Equal(7, Regex.Matches(text, @"catch \(Exception e\) \{ return Fail\(e\); \}").Count);   // [EDGE-dance-loops-11]
        Assert.Equal(7, Regex.Matches(text, @"if \(unavailable").Count);
        Assert.Contains("chara->EmoteController.EmoteId == id", text);   // only our own emote is ended or reported
    }
}
