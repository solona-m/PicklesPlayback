using System.Globalization;
using PicklesPlayback.Emotes;
using PicklesPlayback.Interop;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>The song start line (docs/design/song-start-log.md).</summary>
public class SongStartCheckTests
{
    private const string Loop = "sound/bpmloop.scd", File = "C:/mods/M/a.scd";
    private const string Played = "sound/bpmsolona.scd";   // the rig's songs
    private const ushort Dance = 101, Other = 6;   // Other: a second dance with a loop

    private sealed class Probe : ISongStartProbe
    {
        public SongStartScene View = new(true, 6, false, 12);
        public SongStartDance? Body = new("EmoteLoop", true, Dance, 1101, 1, true, true);
        public SongStartAudio Audio = new(false, 60, 100, 80, true, true, false);
        public bool Staged, Throws;
        public List<LocalSound>? Sounds = [];
        public int Scenes, Reads;
        public SongStartScene Scene() { Scenes++; return View; }
        public SongStartSample Read()
        {
            Reads++;
            if (Throws) throw new InvalidOperationException(@"native C:\Users\someone\x");
            return new SongStartSample(Body, Audio, Staged, Sounds?.ToList());
        }
    }

    private static LocalSound Sound(string? file = File, int id = -5, bool loading = false, int slot = 1, nint res = 10) => new(slot, res, file, loading, id, -1);

    private sealed class Rig
    {
        public readonly Probe P = new();
        public readonly FakeClock Clock = new();
        public readonly FakeLog Log = new();
        public readonly SongStartCheck Check;
        public Song Song = new(new SongKey("M", "Love", "a (00:01:00)"), "M", SongNameParser.Parse("a (00:01:00)"), [Loop], SongFlag.None,
                               new Dictionary<string, string> { [Loop] = "a.scd" });
        public Func<string, string?> Resolve = _ => File;
        public string? Mod = "Dances";
        public EmoteRun Emote = new(TimeSpan.MinValue, false, null, "");
        public int Told;
        public Action? OnTell;
        /// <summary>Each loop restart asked for, and when (since the last Begin).</summary>
        public readonly List<(ushort Emote, double At)> Restarts = [];
        public Func<string?> Refuse = () => null;
        public bool Expression;
        private TimeSpan began;
        public SongSwitchFacts Facts = new(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(310), false, false, false);

        public Rig() => Check = new SongStartCheck(P, Clock, Log, p => Resolve(p), () => Mod, () => Emote, id => id switch { Dance => 1101, Other => 1106, _ => null },
                                                   () => { Told++; OnTell?.Invoke(); },
                                                   id => { Restarts.Add((id, Math.Round((Clock.Now - began).TotalSeconds, 2))); return Refuse(); }, () => Expression);

        public void Begin()
        {
            began = Clock.Now;
            Restarts.Clear();
            Check.Begin(Check.BeforeRedraw()!, Song, new ChangeCause(ChangeReason.SongEnded), Facts);
        }

        public void Run(double seconds)
        {
            for (int i = 0; i < Math.Round(seconds * 10); i++) { Clock.Advance(0.1); Check.Tick(Song); }
        }

        /// <summary>A start whose song plays, so this dance has played one.</summary>
        public Rig Prove()
        {
            Begin();
            P.Sounds = [Sound()];
            Run(2);
            P.Sounds = [];
            Log.Lines.Clear();
            return this;
        }

        public (string Level, string Text) Line => Assert.Single(Log.Lines);
        public void Info(string has)
        {
            Assert.Equal("Info", Line.Level);
            Assert.Contains(has, Line.Text);
            Assert.Equal(0, Told);
        }
        public void Warned(string has = "NO SONG SOUND on this client 10.0 s after the redraw")
        {
            Assert.Equal("Warning", Line.Level);
            Assert.Contains(has, Line.Text);
        }
    }

    [Fact] // [AC-song-start-log-1][AC-song-start-log-7][AC-song-start-log-11]
    public void SoundStarts_OneInfoLine_ExactText()
    {
        var r = new Rig();
        r.Facts = r.Facts with { CueWritten = true, DanceChanged = true };
        r.Begin();
        r.Emote = new EmoteRun(r.Clock.Now, true, null, "");
        r.P.Body = r.P.Body! with { Body = 0 };
        r.Run(0.2);
        r.P.Body = r.P.Body with { Body = 2 };
        r.Run(0.6);
        r.P.Sounds = [Sound()];
        r.Run(0.2);
        r.Emote = new EmoteRun(r.Emote.For, false, r.Clock.Now, "loop restarted at +1.0 s");
        r.Run(60);
        Assert.Equal("[Pickles] Song start: \"a (00:01:00)\": the song's sound plays (0.9 s on). Switch: song ended (autoplay), delay 2.0 s, dance changed, "
                     + "Penumbra writes 310 ms. Redraw 0.30 s, body visible at 0.30 s; loop restarted at +1.0 s. Dance: emote 101 looping before, emote 101 looping now, "
                     + "base animation 1101 (the emote's loop: yes, timeline: yes), body visible. File: \"a.scd\" for sound/bpmloop.scd (the song's own: yes). "
                     + "View: in view, camera 6.0, 12 players nearby. Music: on 60, master 100, own character 80. Headphone mode: no. Game in front: yes.", r.Line.Text);
        r.Info("plays");
        Assert.Equal(1, r.P.Scenes);
        int reads = r.P.Reads;
        r.Run(1);
        Assert.Equal(reads, r.P.Reads);   // nothing is read once the line is out
    }

    [Fact] // [AC-song-start-log-1]
    public void Redraw_OneFrameLong_SameAddress_Seen()
    {
        var r = new Rig();
        var body = r.P.Body!;
        r.Begin();
        for (int i = 0; i < 180; i++)
        {
            r.P.Body = i == 9 ? body with { Body = 0 } : body;
            if (i == 40) r.P.Sounds = [Sound()];
            r.Clock.Advance(1 / 60.0);
            r.Check.Tick(r.Song);
        }
        Assert.Contains("Redraw 0.18 s, body visible at 0.18 s;", r.Line.Text);
        Assert.InRange(r.P.Reads, 20, 45);   // every frame only until then
    }

    [Theory] // [AC-song-start-log-2][EDGE-song-start-log-24]
    [InlineData(false)]
    [InlineData(true)]
    public void KnownDance_Silent_WarnsJustAfterTenSeconds(bool changed)
    {
        var r = new Rig().Prove();
        r.Facts = r.Facts with { DanceChanged = changed };
        r.Begin();
        r.Emote = new EmoteRun(r.Clock.Now, false, r.Clock.Now, "loop restarted at +1.0 s");
        r.Run(10);
        Assert.Empty(r.Log.Lines);
        r.Run(0.1);
        r.Warned();
        Assert.EndsWith("Chat line: shown.", r.Line.Text);
        r.Run(60);
        r.Warned("(seen: never)");
        Assert.Equal(1, r.Told);
    }

    [Fact] // [AC-song-start-log-2][EDGE-song-start-log-11]
    public void EmoteOrModThatHasNotPlayedASong_NotJudged()
    {
        var r = new Rig().Prove();
        r.P.Body = r.P.Body! with { Emote = 5 };
        r.Begin();
        r.Run(11);
        r.Info("not judged: this dance hasn't played a song yet this session");
        r.Log.Lines.Clear();
        r.P.Body = r.P.Body with { Emote = Dance };
        r.Mod = null;
        r.Begin();
        r.Run(11);
        r.Info("not judged: this dance hasn't played a song yet this session");
    }

    [Fact] // [AC-song-start-log-3]
    public void WrongBpmPath_WarnsOnFirstSong_NamesBoth_NotForTheIntro()
    {
        var r = new Rig();
        r.Begin();
        r.P.Sounds = [Sound("sound/bpmstart.scd", 0, slot: 2)];
        r.Run(11);
        r.Info("not judged: this dance hasn't played a song yet");
        r.Log.Lines.Clear();
        r.Begin();
        r.P.Sounds = [Sound("sound/bpmstart.scd", 0, slot: 2), Sound("sound/bpmother.scd", 0, slot: 3, res: 33)];
        r.Run(11);
        r.Warned("The dance asks for sound/bpmother.scd, but the song is sound/bpmloop.scd.");
    }

    [Fact] // [AC-song-start-log-4][AC-song-start-log-5]
    public void SecondWarningWithinHour_LoggedNotChatted_ThenAgainAfterHour()
    {
        var r = new Rig().Prove();
        foreach (var (wait, told, says) in new[] { (0, 1, "Chat line: shown."), (0, 1, "Chat line: not shown (one an hour)."), (3600, 2, "Chat line: shown.") })
        {
            r.Clock.Advance(wait);
            r.Log.Lines.Clear();
            r.Begin();
            r.Run(11);
            r.Warned(says);
            Assert.Equal(told, r.Told);
        }
    }

    public static TheoryData<string, string> Reasons()
    {
        var d = new TheoryData<string, string>();
        foreach (var (what, why) in new[]
        {
            ("unreadable", "the game's sounds couldn't be read"), ("staged", "group pose or a cutscene"), ("muted", "the game's music, master or own character volume was off"),
            ("music0", "the game's music, master or own character volume was off"), ("master0", "the game's music, master or own character volume was off"),
            ("own0", "the game's music, master or own character volume was off"),
            ("background", "the game was in the background with its sound off"), ("loading", "the sound is still loading"),
            ("idle", "not dancing"), ("gone", "not dancing"), ("nobody", "not dancing"),
        }) d.Add(what, why);
        return d;
    }

    [Theory] // [AC-song-start-log-6][EDGE-song-start-log-5][EDGE-song-start-log-20]
    [MemberData(nameof(Reasons))]
    public void NotJudged_InfoWithReasonAndSoundState_NoChat(string what, string why)
    {
        foreach (bool there in new[] { false, true })
        {
            var r = new Rig().Prove();
            r.Begin();
            r.P.Sounds = there ? [Sound(id: 0)] : [];
            var (audio, body) = (r.P.Audio, r.P.Body!);
            switch (what)
            {
                case "unreadable": r.P.Sounds = null; break;
                case "staged": r.P.Staged = true; break;
                case "muted": r.P.Audio = audio with { Muted = true }; break;
                case "music0": r.P.Audio = audio with { Music = 0 }; break;
                case "master0": r.P.Audio = audio with { Master = 0 }; break;
                case "own0": r.P.Audio = audio with { OwnCharacter = 0 }; break;
                case "background": r.P.Audio = audio with { InFront = false, PlaysInBackground = false }; break;
                case "loading": r.P.Sounds = [Sound(id: 0, loading: true)]; break;
                case "idle": r.P.Body = body with { Mode = "Normal", Looping = false }; break;
                case "gone": r.P.Body = body with { Body = 0 }; break;
                case "nobody": r.P.Body = null; break;
            }
            r.Run(1);
            // A moment is enough for these; the sound can't be judged after it.
            if (what is "staged" or "muted" or "music0" or "master0" or "own0" or "background") { r.P.Staged = false; r.P.Audio = audio; }
            r.Run(10);
            string state = what == "unreadable" ? "unreadable" : what == "loading" ? "loading" : there ? "there but not playing" : "none";
            r.Info($"not judged: {why}. Song sound: {state} (seen: never).");
        }
    }

    [Fact] // [AC-song-start-log-8]
    public void Line_HasNoPathOrName()
    {
        var r = new Rig { Resolve = _ => @"C:\Users\someone\mods\M\a.scd" };
        r.Begin();
        r.P.Sounds = [Sound("C:/Users/someone/mods/M/other.scd")];
        r.Run(11);
        r.Info("another song file plays (other.scd)");
        Assert.DoesNotContain("someone", r.Line.Text);
        Assert.Contains("File: \"a.scd\" for sound/bpmloop.scd", r.Line.Text);
    }

    [Theory] // [EDGE-song-start-log-1]
    [InlineData(false)]
    [InlineData(true)]
    public void EndedEarly_OneInfoLine_NoSecond(bool heard)
    {
        var r = new Rig();
        r.Begin();
        if (heard) { r.Facts = r.Facts with { DanceChanged = true }; r.P.Sounds = [Sound()]; }
        r.Run(0.5);
        r.Check.End("Next button");
        r.Check.End("Next button");
        r.Run(20);
        r.Info($"check ended after 0.5 s (Next button), {(heard ? "song sound seen 0.1 s on" : "no song sound yet")}.");

        r.Log.Lines.Clear();
        r.Begin();
        r.Check.Tick(null);   // the song is gone and nobody said why
        r.Info("check ended after 0.0 s, no song sound yet.");
    }

    [Fact] // [EDGE-song-start-log-4]
    public void DanceEndedOrTooNew_NotJudged_SaysWhen()
    {
        var r = new Rig().Prove();
        var dancing = r.P.Body!;
        r.Begin();
        r.Run(3);
        r.P.Body = dancing with { Mode = "Normal", Looping = false };
        r.Run(8);
        r.Info("not judged: not dancing");
        Assert.Contains("dance ended at +3.1 s", r.Line.Text);
        r.Log.Lines.Clear();
        r.Begin();
        r.Run(6);
        r.P.Body = dancing;
        r.Run(5);
        r.Info("not judged: the dance only just began");
        Assert.DoesNotContain("dance ended", r.Line.Text);
    }

    [Theory] // [EDGE-song-start-log-4]
    [InlineData(Dance)]
    [InlineData(0)]     // the game may clear the emote as it stops
    [InlineData(16)]    // a wave ends the dance
    public void DanceBegunAfterTheRedraw_ThenEnded_SaysWhen(int after)
    {
        var r = new Rig().Prove();
        var dancing = r.P.Body!;
        r.P.Body = dancing with { Mode = "Normal", Looping = false, Emote = 0 };
        r.Begin();
        r.Run(1);
        r.P.Body = dancing;
        r.Run(3);
        r.P.Body = dancing with { Mode = "Normal", Looping = false, Emote = (ushort)after };
        r.Run(8);
        r.Info("not judged: not dancing");
        Assert.Contains("dance ended at +4.1 s", r.Line.Text);
    }

    [Fact] // [EDGE-song-start-log-4]
    public void FreezeWhileDancing_IsNotDancing()
    {
        var r = new Rig().Prove();
        var dancing = r.P.Body!;
        r.P.Body = dancing with { Mode = "Normal", Looping = false };
        r.Begin();
        r.Run(8);
        r.P.Body = dancing;
        r.Run(1);
        r.Clock.Advance(6);
        r.Run(3);
        r.Info("not judged: the dance only just began");
    }

    [Theory] // [AC-song-start-log-2][EDGE-song-start-log-4]
    [InlineData(Dance, 5, "this dance hasn't played a song yet this session")]   // away from the one that has: a long time ago
    [InlineData(5, Dance, "the dance only just began")]                          // to the one that has, too late to judge
    public void EmoteChangedBeforeVerdict_UsesTheEmoteNow(int from, int to, string why)
    {
        var r = new Rig().Prove();
        r.P.Body = r.P.Body! with { Emote = (ushort)from };
        r.Begin();
        r.Run(to == Dance ? 9 : 2);
        r.P.Body = r.P.Body with { Emote = (ushort)to };   // loop to loop, never seen between
        r.Run(10);
        r.Info("not judged: " + why);
    }

    [Fact] // [AC-song-start-log-2]
    public void LongFreeze_DoesNotUseUpTheTenSeconds()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.Run(1);
        r.Clock.Advance(12);   // the game hangs
        r.Run(0.5);
        Assert.Empty(r.Log.Lines);
        r.P.Sounds = [Sound()];
        r.Run(2);
        r.Info("the song's sound plays");
        r.Log.Lines.Clear();
        r.P.Sounds = [];
        r.Begin();
        r.Run(1);
        r.Clock.Advance(4.9);
        r.Run(9.5);
        r.Warned("NO SONG SOUND on this client 15.0 s after the redraw");
    }

    [Fact] // [AC-song-start-log-1][AC-song-start-log-7]
    public void MutedButPlaying_SaysBoth()
    {
        var r = new Rig();
        r.P.Audio = r.P.Audio with { Muted = true };
        r.Begin();
        r.P.Sounds = [Sound()];
        r.Run(2);
        r.Info("the song's sound plays");
        Assert.Contains("Music: muted 60", r.Line.Text);
    }

    [Fact] // [EDGE-song-start-log-6]
    public void HeadphoneButMusicOn_StillJudged()
    {
        var r = new Rig().Prove();
        r.P.Audio = r.P.Audio with { Headphone = true };
        r.Begin();
        r.Run(11);
        r.Warned("Headphone mode: yes.");
    }

    [Fact] // [EDGE-song-start-log-7]
    public void SoundLostAtLoopRestart_SpansInWarning()
    {
        var r = new Rig().Prove();
        r.Facts = r.Facts with { DanceChanged = true };
        r.Begin();
        r.Emote = new EmoteRun(r.Clock.Now, true, null, "");
        r.Run(0.5);
        r.P.Sounds = [Sound()];
        r.Run(0.5);
        r.Emote = new EmoteRun(r.Emote.For, false, r.Clock.Now, "loop restarted at +1.0 s");
        r.P.Sounds = [];
        r.Run(10);
        r.Warned("(seen: 0.6-1.1 s)");
    }

    [Fact] // [EDGE-song-start-log-8]
    public void OldSound_IgnoredUntilGone()
    {
        var r = new Rig().Prove();
        r.P.Sounds = [Sound()];
        r.Begin();
        r.Run(0.3);
        r.P.Sounds = [];
        r.Run(0.3);
        r.P.Sounds = [Sound()];   // a replay of the same song: the same slot and file again
        r.Run(2);
        r.Info("the song's sound plays (0.7 s on)");
        Assert.Contains("old song still sounding", r.Line.Text);
        r.Log.Lines.Clear();
        r.Begin();
        r.Run(11);
        r.Info("not judged: the sound from before the redraw is still there");
    }

    [Theory] // [EDGE-song-start-log-9]
    [InlineData(Loop)]
    [InlineData("SOUND/BPMLOOP.SCD")]
    [InlineData(@"C:\mods\M\a.scd")]
    [InlineData("|1_2|C:/mods/M/a.scd")]
    [InlineData("D:/elsewhere/a.scd")]
    public void Match_GamePath_FullPath_Prefixed(string file)
    {
        var r = new Rig();
        r.Begin();
        r.P.Sounds = [Sound("sound/zingle.scd", slot: 9), Sound(file)];
        r.Run(2);
        r.Info("the song's sound plays (0.1 s on)");
    }

    [Fact] // [EDGE-song-start-log-10]
    public void OtherSongPlaying_InfoOnly()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.P.Sounds = [Sound("sound/bpmother.scd")];
        r.Run(11);
        r.Info("not judged: another song file plays (bpmother.scd)");
    }

    [Fact] // [EDGE-song-start-log-13]
    public void ProbeOrChatThrows_LoggedOnce()
    {
        var r = new Rig().Prove();
        r.OnTell = () => throw new InvalidOperationException("chat");
        r.Begin();
        r.Run(11);
        r.Warned("Chat line: failed (InvalidOperationException).");
        r.Log.Lines.Clear();
        r.Begin();
        r.P.Throws = true;
        r.Run(1);
        r.P.Throws = false;
        Assert.Null(r.Check.BeforeRedraw());
        Assert.Equal(("Info", "[Pickles] Song start: the check is off until the plugin reloads (InvalidOperationException)."), r.Line);
    }

    [Fact] // [EDGE-song-start-log-14]
    public void UnknownValues_QuestionMarks_NeverCountAsMuted()
    {
        var r = new Rig { Resolve = _ => null }.Prove();
        r.P.View = new SongStartScene(null, null, null, null);
        r.P.Audio = new SongStartAudio(null, null, null, null, null, null, false);
        r.Begin();
        r.Run(11);
        r.Warned("File: ? for sound/bpmloop.scd. View: ?, camera ?, ? players nearby. Music: ? ?, master ?, own character ?. Headphone mode: no. Game in front: ?.");
    }

    [Fact] // [EDGE-song-start-log-16]
    public void SeveralPaths_AnyCounts_PreferredShown()
    {
        var r = new Rig();
        r.Song = r.Song with { GamePaths = ["sound/bpma.scd", Loop], SongFiles = null };
        r.Resolve = p => p;   // no mod gives a file
        r.Begin();
        r.P.Sounds = [Sound("sound/bpma.scd")];
        r.Run(2);
        r.Info("File: none from a mod for sound/bpmloop.scd.");
        r.Log.Lines.Clear();
        r.P.Sounds = [];
        r.Run(1);
        r.Song = r.Song with { GamePaths = ["sound/bpmb.scd", "sound/bpma.scd"] };
        r.Begin();
        r.P.Sounds = [Sound("sound/bpma.scd")];
        r.Run(2);
        r.Info("for sound/bpmb.scd.");
    }

    [Fact] // [EDGE-song-start-log-19]
    public void WaitsForLoopRestartResult_OnlyWhilePending()
    {
        var r = new Rig();
        r.Facts = r.Facts with { DanceChanged = true };
        r.Begin();
        r.Emote = new EmoteRun(r.Clock.Now, true, null, "");
        r.P.Sounds = [Sound()];
        r.Run(4);
        Assert.Empty(r.Log.Lines);
        r.Emote = r.Emote with { Pending = false, Text = "loop restart refused at +4.0 s: not in an emote loop" };
        r.Run(0.1);
        r.Info("loop restart refused at +4.0 s: not in an emote loop");
    }

    [Theory] // [EDGE-song-start-log-24]
    [InlineData("song", "Info", "the song's sound plays")]
    [InlineData("still", "Info", "not judged: the game's sounds couldn't be read")]
    [InlineData("none", "Warning", "NO SONG SOUND")]
    public void UnreadableNameAtVerdict_SecondReadDecides(string then, string level, string says)
    {
        var r = new Rig().Prove();
        r.Begin();
        r.P.Sounds = [Sound(null)];
        r.Run(10);
        Assert.Empty(r.Log.Lines);
        r.P.Sounds = then switch { "song" => [Sound()], "still" => [Sound(null)], _ => [] };
        r.Run(0.1);
        Assert.Equal(level, r.Line.Level);
        Assert.Contains(says, r.Line.Text);
    }

    // ------------------------------------------------------------------ through the controller

    private static List<(string Level, string Text)> Starts(FakeLog log) => log.Lines.Where(l => l.Text.Contains("] Song start:")).ToList();

    private static (CueRig R, Probe P) Real(Action<CueRig>? before = null, Action<ControllerRig>? setup = null)
    {
        var p = new Probe();
        var r = new CueRig(setup: s => { s.SongStarts = p; s.Config.SwitchDelaySeconds = 3; setup?.Invoke(s); });
        before?.Invoke(r);
        return (r, p);
    }

    [Theory] // [AC-song-start-log-2]
    [InlineData("autoplay")]
    [InlineData("next")]
    [InlineData("previous")]
    [InlineData("row")]
    public void EverySwitch_Silent_Warns(string how)
    {
        var (r, p) = Real();
        using var _ = r;
        r.Play(0);
        p.Sounds = [Sound(Played)];
        r.R.Wait(8);
        Assert.Equal("Info", Assert.Single(Starts(r.R.Log)).Level);
        p.Sounds = [];
        if (how == "autoplay") { for (int i = 0; i < 400 && r.Pen.Redraws < 2; i++) r.R.Wait(0.25); }
        else if (how == "row") r.Play(2);
        else r.Do(how == "next" ? new Cmd.Next() : new Cmd.Previous());
        r.R.Wait(9.5);
        Assert.Single(Starts(r.R.Log));
        r.R.Wait(1);
        var line = Starts(r.R.Log)[1];
        Assert.Equal("Warning", line.Level);
        if (how != "autoplay") Assert.Contains(", delay 0.0 s, no cue change, Penumbra writes 0 ms", line.Text);   // only autoplay waits
        Assert.Contains(how switch { "autoplay" => "Switch: song ended (autoplay), delay 3.0 s, no cue change", "row" => "Play on a queue row", "next" => "Next button", _ => "Previous button" }, line.Text);
        Assert.Equal(1, r.R.SilentTold);
    }

    [Theory] // [EDGE-song-start-log-1]
    [InlineData("next", "Next button")]
    [InlineData("replay", "Play on a queue row")]
    [InlineData("seek", "progress bar seek")]
    [InlineData("apply", "Apply now button")]
    [InlineData("stop", "Stop button")]
    [InlineData("gone", "character or Penumbra gone")]
    public void EndedEarly_SaysWhat(string how, string cause)
    {
        var (r, p) = Real(setup: s => s.Seeks = new FakeSeekFiles());
        using var _ = r;
        r.Play(0);
        r.R.Wait(3);
        switch (how)
        {
            case "next": r.Do(new Cmd.Next()); break;
            case "replay": r.Play(0); break;
            case "seek": r.Do(new Cmd.Seek(r.Id(0), TimeSpan.FromSeconds(30))); break;
            case "apply": r.Cue(0, Set("Pickles", "Flamethrower", "Red")); r.C.Post(new Edit.ApplyCueNow(r.Id(0))); r.R.Update(2); break;
            case "stop": r.Do(new Cmd.Stop()); break;
            case "gone": r.R.Game.PlayerPresent = false; r.R.Update(); break;
        }
        var line = Starts(r.R.Log)[0];
        Assert.Equal("Info", line.Level);
        Assert.Contains($"check ended after 3.0 s ({cause}), no song sound yet.", line.Text);
        Assert.Equal(0, r.R.SilentTold);
    }

    [Fact] // [EDGE-song-start-log-1]
    public void EndedEarly_Idle()
    {
        var (r, _) = Real(setup: s =>
        {
            s.Mods.V4("Short", "Short Mod", ModFixtures.Group("Love", ModFixtures.Off(), ModFixtures.SongOption("s (00:00:05)", "s.scd")));
            s.Pen.List!["Short"] = "Short Mod";
            s.Pen.Mods["Short"] = On(("Love", new[] { "Off" }));
            s.Config.SongModDirectories.Add("Short");
        });
        using var __ = r;
        r.C.Post(new Edit.AddToQueue([new SongKey("Short", "Love", "s (00:00:05)")]));
        r.R.Update();
        r.Play(3);
        r.R.WindowOpen = false;   // no autoplay: the song's end is the end
        r.R.Wait(8);
        Assert.Contains("(playback stopped), no song sound yet.", Assert.Single(Starts(r.R.Log)).Text);
    }

    [Theory] // [AC-song-start-log-11]
    [InlineData("Dances", "PA: Run It Down", "dance changed")]
    [InlineData("Flamethrower", "Red", "dances & VFX written, same dance")]
    [InlineData(null, null, "no cue change")]
    public void SwitchFacts_AreTheMeasuredOnes(string? group, string? option, string says)
    {
        var (r, p) = Real(x => { if (group != null) x.Cue(1, Set("Pickles", group, option!)); });
        using var _ = r;
        r.Play(0);
        r.R.Wait(1);
        r.Pen.OnSetOptions = () => r.R.Clock.Advance(0.42);   // Penumbra takes its time
        for (int i = 0; i < 400 && r.Pen.Redraws < 2; i++) r.R.Wait(0.25);
        p.Sounds = [Sound(Played, slot: 4)];
        r.R.Wait(4);
        Assert.Contains($"Switch: song ended (autoplay), delay 3.0 s, {says}, Penumbra writes {(group == null ? 0 : 420)} ms", Starts(r.R.Log)[^1].Text);
    }

    [Fact] // [EDGE-song-start-log-2]
    public void RefusedRedraw_NoLine()
    {
        var (r, _) = Real();
        using var __ = r;
        r.Pen.RedrawOk = false;
        r.Play(0);
        r.R.Wait(12);
        Assert.Empty(Starts(r.R.Log));
    }

    [Fact] // [EDGE-song-start-log-3]
    public void PlayFromStop_LateEmote_NoWarning()
    {
        var (r, p) = Real();
        using var _ = r;
        var dancing = p.Body!;
        p.Body = dancing with { Mode = "Normal", Looping = false };
        r.R.Emote.CanRun = false;
        r.Play(0);
        r.R.Wait(4.5);
        r.R.Emote.CanRun = true;
        r.R.Wait(0.5);
        p.Body = dancing;
        r.R.Wait(0.75);
        p.Sounds = [Sound(Played)];
        r.R.Wait(3);
        var line = Assert.Single(Starts(r.R.Log));
        Assert.Equal("Info", line.Level);
        Assert.Contains("the song's sound plays", line.Text);
        Assert.Contains("On Play emote ran at +4.8 s", line.Text);
    }

    [Fact] // [EDGE-song-start-log-23]
    public void PlayFromStop_OnPlayEmoteOff_NormalLineSoon()
    {
        var (r, p) = Real(setup: s => s.Config.PlayEmoteEnabled = false);
        using var _ = r;
        r.Play(0);
        p.Sounds = [Sound(Played)];
        r.R.Wait(2.5);
        Assert.Contains("On Play emote not run: it is turned off", Assert.Single(Starts(r.R.Log)).Text);
    }

    [Fact] // [EDGE-song-start-log-21][AC-song-start-log-11]
    public void SameDanceAfterRestart_NotNeeded()
    {
        var (r, p) = Real(x => { foreach (int i in new[] { 1, 2 }) x.Cue(i, Set("Pickles", "Dances", "PA: Run It Down")); });
        using var _ = r;
        foreach (int i in new[] { 0, 1, 2 })
        {
            p.Sounds = [];
            r.Play(i);
            p.Sounds = [Sound(Played, slot: i + 1, res: i + 10)];
            r.R.Wait(6);
        }
        var lines = Starts(r.R.Log);
        Assert.Equal(3, lines.Count);
        Assert.Contains("dance changed", lines[1].Text);
        Assert.Contains("loop restarted at +1.0 s", lines[1].Text);
        Assert.DoesNotContain("dance changed", lines[2].Text);
        Assert.Contains("loop restart not needed (same dance)", lines[2].Text);
    }

    [Fact] // [AC-song-start-log-8][EDGE-song-start-log-13]
    public void WithWithoutOrBrokenCheck_SamePenumbraCalls()
    {
        List<string> Play(Func<Probe?> make)
        {
            using var r = new CueRig(setup: s => s.SongStarts = make());
            r.Cue(1, Set("Pickles", "Flamethrower", "Red"));
            r.Play(0);
            r.R.Wait(12);
            r.Do(new Cmd.Next());
            r.R.Wait(12);
            r.Do(new Cmd.Stop());
            return r.Since(0).Where(c => !c.StartsWith("Resolve ", StringComparison.Ordinal)).ToList();   // asks only
        }
        var plain = Play(() => null);
        Assert.Equal(plain, Play(() => new Probe()));
        Assert.Equal(plain, Play(() => new Probe { Throws = true }));
    }

    [Theory] // [EDGE-song-start-log-22]
    [InlineData("interrupted", "Mixed")]
    [InlineData("stop", null)]
    [InlineData("off", null)]
    [InlineData("refused", "Mixed")]
    [InlineData("collection", null)]
    [InlineData("idle", "Mixed")]
    [InlineData("othermodrefused", null)]
    public void DanceMod_FollowsWhatIsOn(string what, string? expected)
    {
        using var r = new CueRig(mixed: true);
        var cues = (CueApplier)typeof(PlaybackController).GetField("cues", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(r.C)!;
        r.Cue(0, Set("Mixed", "Dance Animations", "Spin"), Set("Pickles", "Flamethrower", "Red"));
        r.Cue(1, Set("Mixed", "Dance Animations"));
        Assert.Null(cues.DanceMod);
        r.Play(0);
        Assert.Equal("Mixed", cues.DanceMod);
        switch (what)
        {
            case "interrupted": r.R.Game.PlayerPresent = false; r.R.Update(); break;
            case "stop": r.Do(new Cmd.Stop()); break;
            case "off": r.Play(1); break;
            case "idle": r.R.WindowOpen = false; r.R.Wait(62); Assert.Equal(PlaybackState.Idle, r.C.Engine.State); break;
            case "othermodrefused":
                r.Pen.FailRestore = 5;
                r.Pen.RemovalOverride["Pickles"] = PicklesPlayback.Penumbra.TempRemoval.Failed;
                r.Pen.FailSetOptions["Pickles"] = 5;
                r.Do(new Cmd.Stop());
                break;
            case "refused": r.Pen.FailRestore = 5; r.Pen.FailSetOptions["Mixed"] = 5; r.Do(new Cmd.Stop()); break;
            case "collection":
                r.Pen.Lookup = PicklesPlayback.Penumbra.CollectionLookup.Found(Guid.NewGuid());
                r.R.Clock.Advance(PlaybackController.RefreshInterval.TotalSeconds);
                r.R.Update(2);
                r.Play(1);
                break;
        }
        Assert.Equal(expected, cues.DanceMod);
    }

    // ------------------------------------------------------------------ a silent start: the dance's loop restarts

    private static void Is(Rig r, params (ushort, double)[] restarts) => Assert.Equal(restarts, r.Restarts);

    [Fact] // [AC-silent-start-restart-1]
    public void KnownDance_Silent_RestartsLoopAfter2500ms()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.Run(2.5);   // silent since the first read, at 0.1 s
        Is(r);
        r.Run(0.1);
        Is(r, (Dance, 2.6));
    }

    [Fact] // [AC-silent-start-restart-2]
    public void StillSilent_SecondRestart_ThenNoMore()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.Run(20);
        Is(r, (Dance, 2.6), (Dance, 5.1));
    }

    [Theory] // [AC-silent-start-restart-3][EDGE-silent-start-restart-1][EDGE-silent-start-restart-2]
    [InlineData("1.4")]
    [InlineData("2.4")]
    [InlineData("loading")]
    [InlineData("id0")]
    [InlineData("other")]
    public void SlowLoadingOrPresentSound_NeverRestarted(string what)
    {
        var r = new Rig().Prove();
        r.Begin();
        r.Run(what == "1.4" ? 1.3 : what == "2.4" ? 2.3 : 0.5);
        r.P.Sounds = [what switch { "loading" => Sound(id: 0, loading: true), "id0" => Sound(id: 0), "other" => Sound("sound/bpmother.scd"), _ => Sound() }];
        r.Run(12);
        Is(r);
        Assert.DoesNotContain("silent, so", r.Line.Text);
    }

    [Fact] // [EDGE-silent-start-restart-3]
    public void HeardThenLost_NotRestarted()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.Run(0.5);
        r.P.Sounds = [Sound()];
        r.Run(0.5);
        r.P.Sounds = [];
        r.Run(10);
        Is(r);
        r.Warned("(seen: 0.6-1.1 s)");
    }

    [Theory] // [EDGE-silent-start-restart-20]
    [InlineData(0, 1)]
    [InlineData(-5, 0)]
    public void IdleIntroSound_DoesNotBlock(int id, int restarts)
    {
        var r = new Rig().Prove();
        r.Begin();
        r.P.Sounds = [Sound("sound/bpmstart.scd", id)];
        r.Run(3);
        Assert.Equal(restarts, r.Restarts.Count);
    }

    [Theory] // [AC-silent-start-restart-4]
    [InlineData("staged")]
    [InlineData("muted")]
    [InlineData("music0")]
    [InlineData("master0")]
    [InlineData("own0")]
    [InlineData("background")]
    [InlineData("idle")]
    [InlineData("gone")]
    public void ExplainedSilence_NotRestarted_UntilItEnds(string what)
    {
        var r = new Rig().Prove();
        r.Begin();
        var (audio, body) = (r.P.Audio, r.P.Body!);
        switch (what)
        {
            case "staged": r.P.Staged = true; break;
            case "muted": r.P.Audio = audio with { Muted = true }; break;
            case "music0": r.P.Audio = audio with { Music = 0 }; break;
            case "master0": r.P.Audio = audio with { Master = 0 }; break;
            case "own0": r.P.Audio = audio with { OwnCharacter = 0 }; break;
            case "background": r.P.Audio = audio with { InFront = false, PlaysInBackground = false }; break;
            case "idle": r.P.Body = body with { Looping = false }; break;
            case "gone": r.P.Body = body with { Body = 0 }; break;
        }
        r.Run(3);
        Is(r);
        (r.P.Staged, r.P.Audio, r.P.Body) = (false, audio, body);
        r.Run(2.5);
        Is(r);
        r.Run(0.1);
        Is(r, (Dance, 5.6));
    }

    [Fact] // [AC-silent-start-restart-4]
    public void UnprovenDance_NotRestarted()
    {
        var r = new Rig();
        r.Begin();
        r.Run(11);
        Is(r);
        r.Info("not judged: this dance hasn't played a song yet this session");
    }

    [Theory] // [EDGE-silent-start-restart-18]
    [InlineData(true, "the game's music, master or own character volume was off")]
    [InlineData(false, "the game was in the background with its sound off")]
    public void BriefTabOutOrMute_RestartedAfterwards_EndsNotJudgedWithRestartsListed(bool mute, string why)
    {
        var r = new Rig().Prove();
        var audio = r.P.Audio;
        r.Begin();
        r.Run(1);
        r.P.Audio = mute ? audio with { Muted = true } : audio with { InFront = false, PlaysInBackground = false };
        r.Run(0.5);
        r.P.Audio = audio;
        r.Run(10);
        Is(r, (Dance, 4.1), (Dance, 6.6));
        r.Info("not judged: " + why);
        Assert.Contains("silent, so loop restarted at +4.1 s", r.Line.Text);
        Assert.Contains("still no song sound", r.Line.Text);
    }

    [Theory] // [EDGE-silent-start-restart-4]
    [InlineData(-5)]
    [InlineData(0)]
    public void OldSongEntry_WaitStartsWhenGone(int id)
    {
        var r = new Rig().Prove();
        r.P.Sounds = [Sound(id: id)];
        r.Begin();
        r.Run(1);
        r.P.Sounds = [];
        r.Run(2.5);
        Is(r);
        r.Run(0.1);
        Is(r, (Dance, 3.6));
    }

    [Theory] // [EDGE-silent-start-restart-4][EDGE-silent-start-restart-9]
    [InlineData("old", "a song's sound is there but not playing")]
    [InlineData("intro", "the dance isn't in its loop")]
    [InlineData("unreadable", "the game's sounds couldn't be read")]
    [InlineData("oldgone", "the wait for it wasn't over")]
    [InlineData("oldgonesooner", "too little time was left")]
    [InlineData("expression", "the expression was still to run")]
    public void SilentWithoutARestart_SaysWhatHeldIt(string what, string why)
    {
        var r = new Rig().Prove();
        if (what.StartsWith("old")) r.P.Sounds = [Sound(id: 0)];
        else if (what == "unreadable") r.P.Sounds = [Sound(null)];
        else if (what == "intro") r.P.Body = r.P.Body! with { BaseTimeline = 1100 };
        else r.Expression = true;
        r.Begin();
        r.Run(what == "oldgonesooner" ? 5.5 : 8);
        if (what.StartsWith("oldgone")) r.P.Sounds = [];
        r.Run(5);
        Is(r);
        r.Warned($"Its loop wasn't restarted: {why}.");
    }

    [Fact] // [EDGE-silent-start-restart-5]
    public void UnreadableName_DelaysByOneRead()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.Run(2.5);
        r.P.Sounds = [Sound(null)];
        r.Run(0.1);
        r.P.Sounds = [];
        Is(r);
        r.Run(0.1);
        Is(r, (Dance, 2.7));
    }

    [Theory] // [EDGE-silent-start-restart-6]
    [InlineData("same", true)]
    [InlineData("changed", false)]     // another dance file: not known to play a song
    [InlineData("idle", false)]
    [InlineData("silent", false)]
    [InlineData("intro", false)]
    [InlineData("otheremote", false)]  // the emote from before the redraw is the known one, not the one after it
    public void FirstStart_ProvenOnlyBySoundBeforeRedraw(string what, bool known)
    {
        var r = new Rig { Mod = null };   // no cued dance yet: a cue's would be a dance change
        var body = r.P.Body!;
        r.Facts = r.Facts with { DanceChanged = what == "changed" };
        if (what != "silent") r.P.Sounds = [Sound(what == "intro" ? "sound/bpmstart.scd" : File)];
        if (what == "idle") r.P.Body = body with { Looping = false };
        r.Begin();
        r.P.Sounds = [];
        r.P.Body = what == "otheremote" ? body with { Emote = Other, BaseTimeline = 1106 } : body;
        r.Run(11);
        Assert.Equal(known ? 2 : 0, r.Restarts.Count);
        if (known) r.Warned(); else r.Info("not judged: this dance hasn't played a song yet this session");
    }

    [Fact] // [EDGE-silent-start-restart-19]
    public void SecondSilentStart_AfterSoundBeforeRedraw_AlsoRestarted()
    {
        var r = new Rig { Mod = null };
        r.P.Sounds = [Sound()];
        r.Begin();
        r.P.Sounds = [];
        r.Run(11);
        r.Log.Lines.Clear();
        r.Begin();   // nothing sounds before this one
        r.Run(11);
        Is(r, (Dance, 2.6), (Dance, 5.1));
        r.Warned();
    }

    [Fact] // [EDGE-silent-start-restart-6]
    public void DanceChangedByAReplacedSwitch_NotProven()
    {
        var p = new Probe();
        using var r = new CueRig(mixed: true, setup: s => { s.SongStarts = p; s.Config.SwitchDelaySeconds = 3; });
        r.Cue(1, Set("Mixed", "Dance Animations", "Spin"));
        r.Play(0);
        p.Sounds = [Sound(Played)];
        for (int i = 0; i < 400 && r.C.Engine.State != PlaybackState.Switching; i++) r.R.Wait(0.25);
        Assert.Equal(1, r.Pen.Redraws);   // song 1's dance is written, and its redraw waits
        r.Play(2);                        // keeps that dance: no change of its own, and the old dance still sounds
        p.Sounds = [];
        r.R.Wait(11);
        string line = Starts(r.R.Log)[^1].Text;
        Assert.Contains("not judged: this dance hasn't played a song yet this session", line);
        Assert.DoesNotContain("dance changed", line);
        Assert.Empty(r.R.Emote.Restarted);
    }

    [Fact] // [EDGE-silent-start-restart-7]
    public void PendingOrRecentEmote_RestartWaits()
    {
        var r = new Rig().Prove();
        r.Facts = r.Facts with { DanceChanged = true };
        r.Begin();
        r.Emote = new EmoteRun(r.Clock.Now, true, null, "");
        r.Run(1);
        r.Emote = new EmoteRun(r.Emote.For, false, r.Clock.Now, "loop restarted at +1.0 s");
        r.Run(2.5);
        Is(r);
        r.Run(0.1);
        Is(r, (Dance, 3.6));

        r = new Rig().Prove();
        r.Facts = r.Facts with { DanceChanged = true };
        r.Begin();
        var began = r.Clock.Now;
        r.Run(0.1);   // the wait starts, and the emote runs later in that frame
        r.Emote = new EmoteRun(began, false, r.Clock.Now, "loop restarted at +0.1 s");
        r.Run(2.5);
        Is(r);
        r.Run(0.1);
        Is(r, (Dance, 2.7));
    }

    [Theory] // [EDGE-silent-start-restart-8]
    [InlineData(4.9, 1)]
    [InlineData(5.0, 0)]   // its restart would come less than 2.5 s before the verdict
    public void LateDance_NotRestartedNearTheVerdict(double begins, int restarts)
    {
        var r = new Rig().Prove();
        var dancing = r.P.Body!;
        r.P.Body = dancing with { Looping = false };
        r.Begin();
        r.Run(begins);
        r.P.Body = dancing;
        r.Run(12);
        Assert.Equal(restarts, r.Restarts.Count);
    }

    [Fact] // [EDGE-silent-start-restart-8][EDGE-silent-start-restart-16]
    public void ChangedDance_WaitStartsAgain()
    {
        var r = new Rig().Prove();
        var (one, other) = (r.P.Body!, r.P.Body! with { Emote = Other, BaseTimeline = 1106 });
        r.P.Body = other;
        r.Prove();
        r.P.Body = one;
        r.Begin();
        r.Run(2);
        r.P.Body = other;
        r.Run(2.5);
        Is(r);
        r.Run(0.1);
        Is(r, (Other, 4.6));
    }

    [Theory] // [EDGE-silent-start-restart-9]
    [InlineData(Dance, 1100)]   // its intro still plays
    [InlineData(5, 1105)]       // no loop animation known
    public void IntroOrNoLoopAnimation_NotRestarted(int emote, int timeline)
    {
        var r = new Rig();
        r.P.Body = r.P.Body! with { Emote = (ushort)emote, BaseTimeline = (ushort)timeline };
        r.Prove();
        r.Begin();
        r.Run(11);
        Is(r);
        r.Warned();
    }

    [Fact] // [EDGE-silent-start-restart-12]
    public void Freeze_DoesNotCountTowardTheWait()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.Run(1);
        r.Clock.Advance(3);   // the game hangs
        r.Run(1.6);
        Is(r);
        r.Run(0.1);
        Is(r, (Dance, 5.7));
    }

    [Fact] // [EDGE-silent-start-restart-15]
    public void ExpressionPending_RestartWaits()
    {
        var r = new Rig { Expression = true }.Prove();
        r.Begin();
        r.Run(3);
        Is(r);
        r.Expression = false;
        r.Run(0.1);
        Is(r, (Dance, 3.1));
    }

    [Fact] // [AC-silent-start-restart-6][EDGE-silent-start-restart-17]
    public void SoundBackAfterRestart_ExactLine()
    {
        var r = new Rig().Prove();
        r.Begin();
        r.P.Body = r.P.Body! with { Visible = false, Timeline = false };
        r.Run(3);
        r.P.Body = r.P.Body with { Visible = true };
        r.Run(2.1);
        r.P.Body = r.P.Body with { Timeline = true };
        r.Run(0.3);
        r.P.Sounds = [Sound()];
        r.Run(2);
        r.Info("the song's sound plays (5.5 s on)");
        Assert.Contains("; loop restart not needed (same dance); silent, so loop restarted at +2.6 s (body hidden, timeline no, then no), "
                        + "loop restarted at +5.1 s (body visible, timeline no, then yes): song sound 0.4 s later. Dance: ", r.Line.Text);
    }

    [Fact] // [AC-silent-start-restart-6][EDGE-silent-start-restart-10]
    public void Delay_FromLastAcceptedRestart()
    {
        var r = new Rig().Prove();
        r.Refuse = () => r.Restarts.Count == 1 ? null : "the character is busy";
        r.Begin();
        r.Run(5.3);
        r.P.Sounds = [Sound()];
        r.Run(2);
        Assert.Contains("loop restart refused at +5.1 s (body visible, timeline yes, then yes): the character is busy: song sound 2.8 s later.", r.Line.Text);

        r = new Rig().Prove();
        r.Refuse = () => "the character is busy";
        r.Begin();
        r.Run(3);
        r.P.Sounds = [Sound()];
        r.Run(2);
        Assert.Contains("the character is busy: song sound seen. Dance: ", r.Line.Text);
    }

    [Fact] // [AC-silent-start-restart-6][EDGE-silent-start-restart-21]
    public void AcceptedButNoTimeline_SaysThenNo_SecondAttemptFollows()
    {
        var r = new Rig().Prove();
        r.P.Body = r.P.Body! with { Timeline = false };
        r.Begin();
        r.Run(11);
        Assert.Equal(2, r.Restarts.Count);
        Assert.Contains("loop restarted at +2.6 s (body visible, timeline no, then no), loop restarted at +5.1 s (body visible, timeline no, then no): still no song sound.", r.Line.Text);
    }

    [Fact] // [EDGE-silent-start-restart-22]
    public void UnreadableTimeline_QuestionMark()
    {
        var r = new Rig().Prove();
        r.P.Body = r.P.Body! with { Timeline = null };
        r.Begin();
        r.Run(11);
        r.Warned("(body visible, timeline ?, then ?)");
        Assert.Contains("timeline: ?)", r.Line.Text);

        r = new Rig().Prove();
        r.Begin();
        r.Run(2.6);
        r.Check.End("Next button");
        r.Info("loop restarted at +2.6 s (body visible, timeline yes, then ?): still no song sound.");
    }

    [Fact] // [AC-silent-start-restart-7][EDGE-silent-start-restart-10]
    public void RestartsDidNotHelp_WarnsAtTenSeconds_ListsBoth()
    {
        var r = new Rig().Prove();
        r.Refuse = () => r.Restarts.Count == 1 ? "the character is busy" : null;
        r.Begin();
        r.Run(10);
        Assert.Empty(r.Log.Lines);
        r.Run(5);
        r.Warned();
        Assert.Contains("silent, so loop restart refused at +2.6 s (body visible, timeline yes, then yes): the character is busy, "
                        + "loop restarted at +5.1 s (body visible, timeline yes, then yes): still no song sound.", r.Line.Text);
        Assert.Equal(1, r.Told);
    }

    [Theory] // [AC-silent-start-restart-9]
    [InlineData(0, "Redraw 0.18 s, body visible at 0.18 s;", 12)]
    [InlineData(6, "Redraw 0.18 s, body visible at 0.28 s;", 18)]
    [InlineData(-1, "Redraw 0.18 s, body not seen visible;", 60)]
    public void RedrawAndFirstVisible_TwoDecimals(int hidden, string says, int everyFrame)
    {
        var r = new Rig();
        var body = r.P.Body!;
        r.Begin();
        int early = 0;
        for (int i = 0; i < 180; i++)
        {
            r.P.Body = i == 9 ? body with { Body = 0 } : body with { Visible = i < 9 || (hidden >= 0 && i >= 10 + hidden) };
            if (i == 100) r.P.Sounds = [Sound()];
            r.Clock.Advance(1 / 60.0);
            r.Check.Tick(r.Song);
            if (i == 59) early = r.P.Reads;
        }
        Assert.Contains(says, r.Line.Text);
        Assert.InRange(early, everyFrame - 2, everyFrame + 10);
        Assert.InRange(r.P.Reads - early, 5, 20);   // ten a second after the first
    }

    [Fact] // [AC-silent-start-restart-9]
    public void SilentWithoutAttempt_StillShowsTimeline()
    {
        var r = new Rig();
        r.P.Body = r.P.Body! with { Timeline = false };
        r.Begin();
        r.Run(11);
        r.Info("base animation 1101 (the emote's loop: yes, timeline: no)");
        Assert.Contains("Redraw ? s; ", r.Line.Text);   // the redraw itself wasn't seen: nothing about the body after it
        Is(r);
    }

    [Fact] // [AC-silent-start-restart-9]
    public void ProbeSource_TimelineIsAPlainRead()
    {
        string text = System.IO.File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Interop", "GameSongStartProbe.cs"));
        Assert.Contains("TimelineSequencer.SchedulerTimelines[0].Value != null", text);
        Assert.DoesNotContain("GetSchedulerTimeline", text);
    }

    /// <summary>Song 0 plays and is heard, so the dance is known; then a silent Next.</summary>
    private static (CueRig R, Probe P) SilentNext(Action<ControllerRig>? setup = null)
    {
        var (r, p) = Real(setup: setup);
        r.Play(0);
        p.Sounds = [Sound(Played)];
        r.R.Wait(8);
        p.Sounds = [];
        r.Do(new Cmd.Next());
        return (r, p);
    }

    [Fact] // [AC-silent-start-restart-5]
    public void HandStartedDance_Restarted_StopDoesNotEndIt()
    {
        var (r, _) = SilentNext(s => s.Config.PlayEmoteEnabled = false);
        using var __ = r;
        r.R.Wait(11);
        Assert.Equal(new[] { (Dance, (ushort)1101), (Dance, (ushort)1101) }, r.R.Emote.Restarted);
        r.Do(new Cmd.Stop());
        r.R.Wait(3);
        Assert.Empty(r.R.Emote.Stopped);
    }

    [Fact] // [AC-silent-start-restart-8]
    public void Restart_NoRedrawNoPenumbraWriteNoEmote_SameSongEnd()
    {
        (int Restarts, List<string> Calls, int Redraws, List<ushort> Played, int NextSwitch) Go(bool heard)
        {
            var (r, p) = SilentNext();
            using var _ = r;
            if (heard) p.Sounds = [Sound(Played, slot: 4)];
            int before = r.Pen.Redraws, waits = 0;
            for (; waits < 1200 && r.Pen.Redraws == before; waits++) r.R.Wait(0.25);
            return (r.R.Emote.Restarted.Count, r.Since(0).Where(c => !c.StartsWith("Resolve ", StringComparison.Ordinal)).ToList(), r.Pen.Redraws, r.R.Emote.Played.ToList(), waits);
        }
        var (heard, silent) = (Go(true), Go(false));
        Assert.Equal((0, 2), (heard.Restarts, silent.Restarts));
        Assert.Equal(heard.Calls, silent.Calls);
        Assert.Equal(heard.Played, silent.Played);
        Assert.Equal((heard.Redraws, heard.NextSwitch), (silent.Redraws, silent.NextSwitch));
        Assert.InRange(silent.NextSwitch, 1, 1199);
    }

    [Theory] // [EDGE-silent-start-restart-13]
    [InlineData("next")]
    [InlineData("stop")]
    [InlineData("seek")]
    [InlineData("apply")]
    [InlineData("gone")]
    public void EndedBetweenAttempts_NoMoreRestarts_LineKeepsThem(string how)
    {
        var (r, _) = SilentNext(s => s.Seeks = new FakeSeekFiles());
        using var __ = r;
        r.R.Wait(3.5);
        Assert.Single(r.R.Emote.Restarted);
        switch (how)
        {
            case "next": r.Do(new Cmd.Next()); break;
            case "seek": r.Do(new Cmd.Seek(r.Id(1), TimeSpan.FromSeconds(30))); break;
            case "apply": r.Cue(1, Set("Pickles", "Flamethrower", "Red")); r.C.Post(new Edit.ApplyCueNow(r.Id(1))); r.R.Update(2); break;
            case "stop": r.Do(new Cmd.Stop()); break;
            case "gone": r.R.Game.PlayerPresent = false; r.R.Update(); break;
        }
        r.R.Wait(2.25);   // past the second attempt's time, short of a new start's first
        Assert.Single(r.R.Emote.Restarted);
        string line = Starts(r.R.Log)[1].Text;
        Assert.Contains("check ended after 3.5 s", line);
        Assert.Contains("silent, so loop restarted at +", line);
    }

    [Fact] // [EDGE-silent-start-restart-14]
    public void RerunSettingOff_StillRestarts()
    {
        var (r, _) = SilentNext(s => s.Config.CueRerunEmote = false);
        using var __ = r;
        r.R.Wait(11);
        Assert.Equal(2, r.R.Emote.Restarted.Count);
    }

    [Fact] // [EDGE-silent-start-restart-11]
    public void RestartThrows_EmotesOff_PlaybackGoesOn()
    {
        var (r, _) = SilentNext();
        using var __ = r;
        r.R.Emote.ThrowOn = "RestartLoop";
        r.R.Wait(11);
        Assert.Equal(1, r.R.Emote.RestartCalls);
        Assert.Single(r.R.Log.Lines, l => l.Level == "Warning" && !l.Text.Contains("] Song start:"));
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        Assert.Contains("loop restart refused at +", Starts(r.R.Log)[1].Text);
        Assert.Contains("emotes are off", Starts(r.R.Log)[1].Text);
    }

    [Fact] // [AC-silent-start-restart-10]
    public void Docs_DescribeTheRestart()
    {
        string root = Path.Combine(PlayEmoteTests.SourceRoot(), "..");
        string Doc(params string[] path) => string.Join(' ', System.IO.File.ReadAllText(Path.Combine([root, .. path])).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string readme = Doc("README.md"), start = Doc("docs", "design", "song-start-log.md"), swap = Doc("docs", "design", "song-swap.md");
        Assert.Contains("restarts your dance's loop on your own screen, up to twice", readme);
        Assert.Contains("a few seconds behind", readme);
        Assert.Contains("## The loop restart", start);
        Assert.Contains("PlayerSync", start);
        Assert.DoesNotContain("never redraws, retries or changes anything", start);
        Assert.DoesNotContain("nothing Cue-cumber schedules near the deadline", swap);
    }

    // ------------------------------------------------------------------ source and docs

    [Fact] // [AC-song-start-log-8]
    public void ProbeSource_ReadsOnly()
    {
        string src = PlayEmoteTests.SourceRoot();
        string text = System.IO.File.ReadAllText(Path.Combine(src, "Interop", "GameSongStartProbe.cs")) + System.IO.File.ReadAllText(Path.Combine(src, "Interop", "SoundPool.cs"));
        foreach (var never in new[] { "config.Set", "Hook", ".Name.", ".Name)", "IsPlaying(", "SafeMemory.Write", "EnterCriticalSection" }) Assert.DoesNotContain(never, text);
    }

    [Fact] // [AC-song-start-log-9]
    public void Docs_SayMusicMuteSilencesTheSong()
    {
        string root = Path.Combine(PlayEmoteTests.SourceRoot(), "..");
        Assert.Contains("silences a song you're performing on your own PC too", System.IO.File.ReadAllText(Path.Combine(root, "README.md")));
        Assert.Contains("also silences the performed queue song", System.IO.File.ReadAllText(Path.Combine(root, "docs", "design", "headphone-mode.md")));
    }
}
