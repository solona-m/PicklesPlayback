using PicklesPlayback.Emotes;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>The silent song check (docs/design/song-swap.md): after a switch's song-start redraw, with the song swap's
/// hooks Ready, a Warning when the dance's song sound isn't playing on this client by the deadline. Logging only.</summary>
public class SilentSongWarningTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)";
    private const string Prefix = "[Pickles] Song sound check:";
    private static readonly Cmd NextCmd = new Cmd.Next();
    private static readonly Cmd PrevCmd = new Cmd.Previous();
    private static readonly Cmd StopCmd = new Cmd.Stop();

    internal static string NeverStarted(string song, int n, bool live, string trigger) =>
        $"{Prefix} \"{song}\" after its redraw: the dance's song sound never started on this client within {n} s " +
        $"(before the redraw the dance's song sound was live: {(live ? "yes" : "no")}). Trigger: {trigger}.";

    internal static string NotPlaying(string song, int n, bool live, string trigger) =>
        $"{Prefix} \"{song}\" after its redraw: the dance's song sound started but isn't playing on this client after {n} s " +
        $"(before the redraw the dance's song sound was live: {(live ? "yes" : "no")}). Trigger: {trigger}.";

    /// <summary>A swap-capable rig. <see cref="Allowed"/> false (the title scroller on) makes every switch redraw while the
    /// hooks stay Ready, which is what most of these tests want.</summary>
    private sealed class Rig
    {
        public readonly EngineRig R;
        public readonly FakeSongEmitter E;
        public readonly Guid[] Ids;
        public bool Allowed;

        public Rig(bool allowed = false, FakeSeekFiles? seeks = null)
        {
            Allowed = allowed;
            E = new FakeSongEmitter();
            var songs = new[] { SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b"), SwapSongs.Opt(C, "c") };
            R = new EngineRig(seeks, E, () => Allowed, songs);
            R.Pen.Resolver = Resolve;
            Ids = R.AddAll(A, B, C);
        }

        public Func<string, string?>? Override;

        private string? Resolve(string gamePath)
        {
            if (Override != null) return Override(gamePath);
            if (gamePath != SwapSongs.GamePath) return gamePath;
            if (R.Pen.SeekMods.TryGetValue(FakePenumbra.Collection, out var cut) && cut.TryGetValue(gamePath, out var f)) return f;
            return R.Selected is { } s && s != "Off" ? SwapSongs.Full(s[..1]) : gamePath;
        }

        /// <summary>a playing after its Play-from-stop redraw, its own check satisfied (the dance's sound recorded).</summary>
        public Rig Playing()
        {
            R.Frame(new Cmd.Play(Ids[0]));
            R.Frame();
            Assert.Equal(PlaybackState.Playing, R.Engine.State);
            E.Record();
            E.Calls.Clear();
            return this;
        }

        /// <summary>A command, then the frame that redraws for it.</summary>
        public void Switch(Cmd cmd)
        {
            R.Frame(cmd);
            R.Frame();
        }

        public List<(string Level, string Text)> Sound => R.Log.Lines.Where(l => l.Text.StartsWith(Prefix)).ToList();
        public int Redraws => R.Pen.Redraws;
    }

    // ------------------------------------------------------------------ the two verdicts

    [Theory] // [AC-silent-song-warning-1]
    [InlineData("next")]
    [InlineData("prev")]
    [InlineData("row")]
    [InlineData("autoplay")]
    public void Redraw_NoNewEmitter_WarnsNeverStarted(string how)
    {
        var x = new Rig().Playing();
        string song = B, trigger = "Next button";
        int redraws = x.Redraws;
        switch (how)
        {
            case "next":
                x.Switch(NextCmd);
                break;
            case "prev":
                x.Switch(NextCmd);
                x.E.Record();
                x.R.Wait(3);   // b's check satisfied
                redraws = x.Redraws;
                x.Switch(PrevCmd);
                song = A;
                trigger = "Previous button";
                break;
            case "row":
                x.Switch(new Cmd.Play(x.Ids[2]));
                song = C;
                trigger = "Play on a queue row";
                break;
            default:
                x.R.Wait(60);   // a ends; the autoplay delay
                x.R.Wait(2);
                trigger = "song ended (autoplay)";
                break;
        }
        Assert.Equal(redraws + 1, x.Redraws);
        x.R.Wait(2.75);
        Assert.Empty(x.Sound);
        x.R.Wait(0.25);
        var line = Assert.Single(x.Sound);
        Assert.Equal("Warning", line.Level);
        Assert.Equal(NeverStarted(song, 3, live: true, trigger), line.Text);
    }

    [Fact] // [AC-silent-song-warning-1][EDGE-silent-song-warning-18]
    public void BeforeHint_YesNo()
    {
        var yes = new Rig().Playing();
        yes.Switch(NextCmd);   // Covers = GamePath before the redraw
        yes.E.Covers = null;
        yes.R.Wait(3);
        Assert.Equal(NeverStarted(B, 3, live: true, "Next button"), Assert.Single(yes.Sound).Text);

        var no = new Rig().Playing();
        no.E.Covers = null;   // not dancing: nothing live before the redraw; the check still arms
        no.Switch(NextCmd);
        no.R.Wait(3);
        Assert.Equal(NeverStarted(B, 3, live: false, "Next button"), Assert.Single(no.Sound).Text);
    }

    [Fact] // [AC-silent-song-warning-2]
    public void Redraw_NewEmitterNoLiveClip_WarnsStartedNotPlaying()
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.E.Record();
        x.E.Covers = null;
        x.R.Wait(3);
        var line = Assert.Single(x.Sound);
        Assert.Equal("Warning", line.Level);
        Assert.Equal(NotPlaying(B, 3, live: true, "Next button"), line.Text);
    }

    [Theory] // [AC-silent-song-warning-3]
    [InlineData(true)]
    [InlineData(false)]
    public void Redraw_NewEmitterPlaying_NoLine(bool atOnce)
    {
        var x = new Rig().Playing();
        if (atOnce) x.R.Pen.OnRedraw = () => x.E.Record();
        x.Switch(NextCmd);
        if (!atOnce)
        {
            x.R.Wait(1.5);
            x.E.Record();
        }
        x.R.Wait(10);
        Assert.Empty(x.Sound);
    }

    [Theory] // [AC-silent-song-warning-3]
    [InlineData(true)]
    [InlineData(false)]
    public void Covers_CalledOnceAtDeadline_OnlyWhenRecorded(bool record)
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.E.Calls.Clear();   // the pre-redraw read is not counted: only calls after the redraw frame
        if (record) x.E.Record();
        x.R.Wait(10);
        Assert.Equal(record ? 1 : 0, x.E.Calls.Count(c => c == "Covered"));
    }

    // ------------------------------------------------------------------ windows

    [Theory] // [AC-silent-song-warning-4]
    [InlineData("idle", false)]
    [InlineData("interrupted", false)]
    [InlineData("idle", true)]
    public void PlayFromStop_EightSecondWindow(string from, bool recordAt6)
    {
        var x = new Rig();
        if (from == "interrupted")
        {
            x.Playing();
            x.R.Game.PlayerPresent = false;
            x.R.Frame();
            Assert.Equal(PlaybackState.Interrupted, x.R.Engine.State);
            x.R.Game.PlayerPresent = true;
        }
        x.Switch(new Cmd.Play());
        Assert.Equal(PlaybackState.Playing, x.R.Engine.State);
        if (recordAt6)
        {
            x.R.Wait(6);
            x.E.Record();
            x.R.Wait(10);
            Assert.Empty(x.Sound);
            return;
        }
        x.R.Wait(7.75);
        Assert.Empty(x.Sound);
        x.R.Wait(0.25);
        var line = Assert.Single(x.Sound).Text;
        Assert.Contains("within 8 s", line);
        Assert.EndsWith("Trigger: Play button.", line);
    }

    [Fact] // [AC-silent-song-warning-4]
    public void FromStopWindow_CoversOnPlayEmote()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), PlaybackEngine.SongSoundWindow);
        Assert.True(PlaybackEngine.SongSoundWindowFromStop >= PlayEmote.GiveUp + PlaybackEngine.SongSoundWindow);
    }

    [Fact] // [AC-silent-song-warning-4]
    public void NextFromIdle_UsesThreeSecondWindow()
    {
        var x = new Rig();
        x.Switch(NextCmd);
        Assert.Equal(PlaybackState.Playing, x.R.Engine.State);
        x.R.Wait(3);
        Assert.Contains("within 3 s", Assert.Single(x.Sound).Text);
    }

    // ------------------------------------------------------------------ the gate

    [Theory] // [AC-silent-song-warning-5]
    [InlineData("off")]
    [InlineData("unavailable")]
    [InlineData("no-swapper")]
    public void HooksNotReady_NoLineAnyLevel(string how)
    {
        FakeLog log;
        if (how == "no-swapper")
        {
            var r = new EngineRig(SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b"));
            r.AddAll(A, B);
            r.Frame(new Cmd.Play());
            r.Frame();
            r.Frame(NextCmd);
            r.Frame();
            r.Wait(10);
            log = r.Log;
        }
        else
        {
            var x = new Rig();
            x.E.Status = how == "off" ? SongEmitterStatus.Off : SongEmitterStatus.Unavailable;
            x.R.Frame(new Cmd.Play());
            x.R.Frame();
            x.Switch(NextCmd);
            x.R.Wait(10);
            Assert.DoesNotContain("Covered", x.E.Calls);
            log = x.R.Log;
        }
        Assert.DoesNotContain(log.Lines, l => l.Text.StartsWith(Prefix));
    }

    [Fact] // [AC-silent-song-warning-5]
    public void ScrollerOn_HooksReady_StillWarns()
    {
        var x = new Rig(allowed: false).Playing();
        x.Switch(NextCmd);
        x.R.Wait(3);
        Assert.Single(x.Sound);
    }

    // ------------------------------------------------------------------ logging only

    [Theory] // [AC-silent-song-warning-6]
    [InlineData(false)]
    [InlineData(true)]   // the swap allowed: both runs must make the same swap decisions after the Warning
    public void OnlyTheWarningDiffers(bool allowed)
    {
        List<string> Run(bool sound, out List<string> logs, out List<string> writes, out List<string> calls)
        {
            var x = new Rig(allowed);
            if (sound) x.R.Pen.OnRedraw = () => { x.E.Record(); x.E.Covers = SwapSongs.GamePath; };
            var frames = new List<string>();
            void Step(params Cmd[] cmds)
            {
                x.R.Frame(cmds);
                if (!sound && !allowed && x.R.Pen.Redraws > 0) x.E.Covers = null;   // allowed: Covers stays, nothing recorded
                var s = x.R.Engine.Snapshot();
                frames.Add($"{x.R.Engine.State}|{s.State}|{s.Elapsed}|{s.RedrawIn}|{s.Swapping}|{s.Message}|{string.Join(",", s.Warnings)}|" +
                           $"{x.R.Engine.TakeSongStart()}|{x.R.Engine.TakePlayStart()}|{x.R.Selected}");
            }
            void WaitSteps(double seconds)
            {
                for (int i = 0; i < seconds / 0.25; i++)
                {
                    x.R.Clock.Advance(0.25);
                    Step();
                }
            }
            Step(new Cmd.Play());
            Step();
            WaitSteps(10);
            Step(NextCmd);
            Step();
            WaitSteps(10);
            Step(NextCmd);
            Step();
            WaitSteps(10);
            logs = x.R.Log.Lines.Where(l => !l.Text.StartsWith(Prefix)).Select(l => l.Level + " " + l.Text).ToList();
            writes = x.E.Calls.Where(c => c != "Covered").ToList();   // Hold, Resume, Forget: all but the check's reads
            calls = x.R.Pen.Calls.ToList();
            Assert.Equal(sound ? 0 : allowed ? 1 : 3, x.Sound.Count);   // allowed: both Nexts swap, only Play's redraw is checked
            if (allowed) Assert.Equal(new[] { "Hold", "Resume", "Hold", "Resume" }, x.E.Writes);
            return frames;
        }

        var a = Run(true, out var logA, out var writesA, out var callsA);
        var b = Run(false, out var logB, out var writesB, out var callsB);
        Assert.Equal(a, b);
        Assert.Equal(callsA, callsB);
        Assert.Equal(writesA, writesB);
        Assert.Equal(logA, logB);
    }

    [Theory] // [AC-silent-song-warning-7]
    [InlineData("stop")]
    [InlineData("seek")]
    [InlineData("swap")]
    public void NonSongStartRedraws_NoLine(string how)
    {
        var x = new Rig(allowed: how == "swap", seeks: how == "seek" ? new FakeSeekFiles() : null).Playing();
        switch (how)
        {
            case "stop":
                x.Switch(StopCmd);
                Assert.Equal(PlaybackState.Idle, x.R.Engine.State);
                break;
            case "seek":
                x.Switch(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
                Assert.Equal(2, x.Redraws);
                break;
            default:
                int redraws = x.Redraws;
                x.R.Frame(NextCmd);
                for (int i = 0; i < 12; i++) x.R.Frame();
                Assert.Equal(redraws, x.Redraws);   // swapped, no redraw
                Assert.StartsWith("b", x.R.Selected);
                break;
        }
        x.E.Covers = null;
        x.R.Wait(10);
        Assert.Empty(x.Sound);
    }

    [Fact] // [AC-silent-song-warning-1][AC-silent-song-warning-2]
    public void ChangeLog_SongSoundMissing_Texts()
    {
        var log = new FakeLog();
        var cl = new PenumbraChangeLog(log);
        var song = new Song(new SongKey("M", "P", A), "M name", SongNameParser.Parse(A), new[] { SwapSongs.GamePath }, SongFlag.None);
        cl.SongSoundMissing(new ChangeCause(ChangeReason.Next), song, started: false, liveBefore: true, TimeSpan.FromSeconds(3));
        cl.SongSoundMissing(new ChangeCause(ChangeReason.Play), song, started: true, liveBefore: false, TimeSpan.FromSeconds(8));
        cl.SongSoundMissing(null, song, started: false, liveBefore: false, TimeSpan.FromSeconds(3));
        Assert.Equal(new[]
        {
            ("Warning", NeverStarted(A, 3, true, "Next button")),
            ("Warning", NotPlaying(A, 8, false, "Play button")),
            ("Warning", NeverStarted(A, 3, false, "?")),
        }, log.Lines);
        Assert.DoesNotContain(log.Lines, l => l.Text.StartsWith("[Pickles] Penumbra"));
    }

    // ------------------------------------------------------------------ edge cases

    [Fact] // [EDGE-silent-song-warning-1]
    public void RefusedRedraw_DoesNotArm()
    {
        var x = new Rig().Playing();
        bool invoked = false;
        x.R.Pen.OnRedraw = () => invoked = true;
        x.R.Pen.RedrawOk = false;
        x.Switch(NextCmd);
        x.R.Wait(10);
        Assert.Empty(x.Sound);
        Assert.False(invoked);
        Assert.Contains(x.R.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("redraw (song start") && l.Text.EndsWith("Result: failed."));
    }

    [Fact] // [EDGE-silent-song-warning-2]
    public void SecondSwitchInsideWindow_OnlySecondChecked()
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.R.Wait(1);
        x.Switch(NextCmd);
        x.R.Wait(2.75);
        Assert.Empty(x.Sound);
        x.R.Wait(0.25);
        Assert.Contains($"\"{C}\"", Assert.Single(x.Sound).Text);
        x.R.Wait(10);
        Assert.DoesNotContain(x.Sound, l => l.Text.Contains($"\"{B}\""));
    }

    [Theory] // [EDGE-silent-song-warning-3]
    [InlineData("stop")]
    [InlineData("queue-end")]
    public void StopInsideWindow_NoLine(string how)
    {
        var x = new Rig().Playing();
        x.Switch(new Cmd.Play(x.Ids[2]));   // c, the last entry
        x.R.Wait(1);
        x.Switch(how == "stop" ? StopCmd : NextCmd);
        x.R.Wait(10);
        Assert.Empty(x.Sound);
        Assert.Equal(PlaybackState.Idle, x.R.Engine.State);
    }

    [Theory] // [EDGE-silent-song-warning-4]
    [InlineData("applied", false)]
    [InlineData("cut-fails", true)]   // nothing changed: the song is still watched
    [InlineData("redirect-refused", false)]
    [InlineData("ignored", true)]
    [InlineData("collection-lookup-fails", true)]
    public void SeekInsideWindow(string how, bool logs)
    {
        var seeks = new FakeSeekFiles();
        var x = new Rig(seeks: seeks).Playing();
        x.Switch(NextCmd);
        x.R.Wait(1);
        Guid id = x.Ids[1];
        switch (how)
        {
            case "cut-fails": seeks.Fail = SeekFailure.ReadFailed; break;
            case "redirect-refused": x.R.Pen.FailSeekAdd = 8; break;
            case "ignored": id = x.Ids[2]; break;
            case "collection-lookup-fails": x.R.Pen.Lookup = CollectionLookup.Failed; break;
        }
        x.Switch(new Cmd.Seek(id, TimeSpan.FromSeconds(30)));
        x.R.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
        x.E.Covers = null;
        x.R.Wait(10);
        if (logs) Assert.Single(x.Sound);
        else Assert.Empty(x.Sound);
    }

    [Theory] // [EDGE-silent-song-warning-6]
    [InlineData("penumbra")]
    [InlineData("character")]
    public void InterruptInsideWindow_NoLine(string how)
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.R.Wait(1);
        if (how == "penumbra") x.R.Pen.Status = PenumbraStatus.Missing;
        else x.R.Game.PlayerPresent = false;
        x.R.Frame();
        Assert.Equal(PlaybackState.Interrupted, x.R.Engine.State);
        x.R.Wait(10);
        Assert.Empty(x.Sound);
    }

    [Theory] // [EDGE-silent-song-warning-7]
    [InlineData(SongEmitterStatus.Off)]
    [InlineData(SongEmitterStatus.Unavailable)]
    public void HooksLeaveReadyMidWindow_NoLine(SongEmitterStatus status)
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.R.Wait(1);
        x.E.Status = status;
        x.R.Wait(10);
        x.E.Status = SongEmitterStatus.Ready;   // back again: the dropped check stays dropped
        x.R.Wait(10);
        Assert.DoesNotContain(x.R.Log.Lines, l => l.Text.StartsWith(Prefix));
    }

    [Fact] // [EDGE-silent-song-warning-8]
    public void OneLinePerRedraw()
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.R.Wait(30);
        Assert.Single(x.Sound);
    }

    [Theory] // [EDGE-silent-song-warning-9]
    [InlineData(2.75)]
    [InlineData(3.0)]
    public void LateButPlayingAtDeadline_NoLine(double at)
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.R.Wait(at - 0.25);
        x.R.Clock.Advance(0.25);
        x.E.Record();   // on the deadline tick itself, before the engine's tick
        x.R.Frame();
        x.R.Wait(10);
        Assert.Empty(x.Sound);
    }

    [Fact] // [EDGE-silent-song-warning-10]
    public void OldEmitterStillLive_NoNewOne_NeverStarted()
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.E.Calls.Clear();   // only the calls after the redraw frame
        x.R.Wait(3);   // Covers = GamePath throughout, nothing recorded
        Assert.Equal(NeverStarted(B, 3, live: true, "Next button"), Assert.Single(x.Sound).Text);
        Assert.DoesNotContain("Covered", x.E.Calls);
    }

    [Fact] // [EDGE-silent-song-warning-11]
    public void SwapFallbackRedraw_Arms()
    {
        var x = new Rig(allowed: true).Playing();
        x.Override = _ => SwapSongs.Full("a");   // Penumbra never resolves b's file: the swap falls back
        int redraws = x.Redraws;
        x.R.Frame(NextCmd);
        double waited = 0;
        while (x.Redraws == redraws && waited < 5)
        {
            x.R.Clock.Advance(0.25);
            x.R.Frame();
            waited += 0.25;
        }
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Contains(x.R.Log.Lines, l => l.Text.Contains("fell back to a redraw"));
        x.R.Wait(2.75);
        Assert.Empty(x.Sound);
        x.R.Wait(0.25);
        Assert.EndsWith("Trigger: Next button.", Assert.Single(x.Sound).Text);
    }

    [Fact] // [EDGE-silent-song-warning-12]
    public void SwapStart_NeverArms()
    {
        var x = new Rig(allowed: true).Playing();
        int redraws = x.Redraws;
        x.R.Frame(NextCmd);
        for (int i = 0; i < 12; i++) x.R.Frame();
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        x.E.Covers = null;
        x.R.Wait(10);
        Assert.Empty(x.Sound);
    }

    [Fact] // [EDGE-silent-song-warning-13]
    public void RetryRedraw_Arms_TriggerNamesRetry()
    {
        var x = new Rig().Playing();
        x.R.Pen.FailSetOption[B] = 5;
        x.R.Frame(NextCmd);   // b fails: the retry picks c after the delay
        x.R.Wait(2.25);
        Assert.StartsWith("c", x.R.Selected);
        Assert.Equal(PlaybackState.Playing, x.R.Engine.State);
        x.R.Wait(3);
        var line = Assert.Single(x.Sound).Text;
        Assert.Contains($"\"{C}\"", line);
        Assert.EndsWith("Trigger: retry after a failed song (chain started by: Next button).", line);
    }

    [Fact] // [AC-silent-song-warning-4][EDGE-silent-song-warning-13]
    public void RetryAfterFailedPlayFromStop_UsesEightSecondWindow()
    {
        var x = new Rig();
        x.R.Pen.FailSetOption[A] = 5;
        x.R.Frame(new Cmd.Play());   // a fails: the retry picks b after the delay, still a Play from stop
        x.R.Wait(2.25);
        Assert.StartsWith("b", x.R.Selected);
        Assert.Equal(PlaybackState.Playing, x.R.Engine.State);
        x.R.Wait(7.5);
        Assert.Empty(x.Sound);
        x.R.Wait(0.5);
        var line = Assert.Single(x.Sound).Text;
        Assert.Contains("within 8 s", line);
        Assert.EndsWith("Trigger: retry after a failed song (chain started by: Play button).", line);
    }

    [Fact] // [EDGE-silent-song-warning-14]
    public void EmitterForOtherPath_DoesntCount()
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.E.Record("sound/bpmother.scd");
        x.R.Wait(3);
        Assert.Contains("never started", Assert.Single(x.Sound).Text);
    }

    [Fact] // [EDGE-silent-song-warning-15]
    public void RedrawHeldForCharacter_WindowFromActualRedraw()
    {
        var x = new Rig().Playing();
        x.R.Wait(60);   // a ends: autoplay waits the delay
        x.R.Game.PlayerPresent = false;
        x.R.Wait(2);   // the redraw is due but held
        int redraws = x.Redraws;
        x.R.Wait(3);
        Assert.Equal(redraws, x.Redraws);
        x.R.Game.PlayerPresent = true;
        x.R.Frame();
        Assert.Equal(redraws + 1, x.Redraws);
        x.R.Wait(2.75);
        Assert.Empty(x.Sound);
        x.R.Wait(0.25);
        Assert.Single(x.Sound);
    }

    [Fact] // [EDGE-silent-song-warning-16]
    public void EmitterRecordedDuringRedrawCall_Counts()
    {
        var x = new Rig().Playing();
        x.R.Pen.OnRedraw = () => { x.E.Record(); x.E.Covers = SwapSongs.GamePath; };
        x.Switch(NextCmd);
        x.R.Wait(10);
        Assert.Empty(x.Sound);
    }

    [Fact] // [EDGE-silent-song-warning-17]
    public void PlayingEarlyButNotAtDeadline_WarnsNotPlaying()
    {
        var x = new Rig().Playing();
        x.Switch(NextCmd);
        x.R.Wait(0.5);
        x.E.Record();   // recorded and covered early
        x.R.Wait(1.5);
        x.E.Covers = null;   // gone before the deadline
        x.R.Wait(1);
        Assert.Equal(NotPlaying(B, 3, live: true, "Next button"), Assert.Single(x.Sound).Text);
    }

    [Fact] // [EDGE-silent-song-warning-17]
    public void RegistryEmitter_StillLoadingAtDeadline_NoLine()
    {
        var emitter = new RegistrySongEmitter(0x10);
        var songs = new[] { SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b") };
        var r = new EngineRig(null, emitter, () => false, songs);
        r.AddAll(A, B);
        r.Frame(new Cmd.Play());
        r.Frame();
        r.Frame(NextCmd);
        r.Pen.OnRedraw = () =>
        {
            emitter.Registry.OnDestroy(0x10);   // the redraw replaces the dance's emitter
            emitter.Memory.Clips[0x20] = 0x1020;   // a fresh one, its clip active (loading or playing)
            emitter.Registry.OnCue(0x20, SwapSongs.GamePath, 1);
        };
        r.Frame();
        r.Wait(10);
        Assert.DoesNotContain(r.Log.Lines, l => l.Text.StartsWith(Prefix));
    }
}
