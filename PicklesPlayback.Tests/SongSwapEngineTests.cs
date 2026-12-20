using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>The song swap in the engine (docs/design/song-swap.md): a song-only switch or a seek swaps the dance's sound
/// instead of redrawing; everything else, and every miss, redraws as before.</summary>
public class SongSwapEngineTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)";
    private static readonly Cmd NextCmd = new Cmd.Next();
    private static readonly Cmd PrevCmd = new Cmd.Previous();
    private static readonly Cmd StopCmd = new Cmd.Stop();

    private sealed class Rig
    {
        public readonly EngineRig R;
        public readonly FakeSongEmitter E;
        public readonly Guid[] Ids;
        public bool Allowed = true;

        public Rig(FakeSongEmitter? emitter = null, FakeSeekFiles? seeks = null, params OptionInfo[] songs)
        {
            E = emitter ?? new FakeSongEmitter();
            if (songs.Length == 0) songs = new[] { SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b"), SwapSongs.Opt(C, "c") };
            R = new EngineRig(seeks, E, () => Allowed, songs);
            R.Pen.Resolver = Resolve;
            Ids = R.AddAll(songs.Select(s => s.Name).ToArray());
        }

        /// <summary>Penumbra's answer for the song path: the seek's cut while one is mapped, else the selected option's file.</summary>
        public Func<string, string?>? Override;

        private string? Resolve(string gamePath)
        {
            if (Override != null) return Override(gamePath);
            if (gamePath != SwapSongs.GamePath) return gamePath;
            if (R.Pen.SeekMods.TryGetValue(FakePenumbra.Collection, out var cut) && cut.TryGetValue(gamePath, out var f)) return f;
            return R.Selected is { } s && s != "Off" ? SwapSongs.Full(s[..1]) : gamePath;
        }

        /// <summary>a playing, after its Play-from-stop redraw.</summary>
        public Rig Playing()
        {
            R.Frame(new Cmd.Play(Ids[0]));
            R.Frame();
            Assert.Equal(PlaybackState.Playing, R.Engine.State);
            Assert.Equal(1, R.Pen.Redraws);
            R.Engine.TakeSongStart();
            R.Engine.TakePlayStart();
            R.Engine.TakeDanceChange();
            E.Calls.Clear();
            return this;
        }

        /// <summary>Frames until no swap runs or is watched (at most <paramref name="max"/>).</summary>
        public int Through(int max = 12)
        {
            int n = 0;
            do { R.Frame(); n++; }
            while (n < max && R.Swapper!.Active | R.Swapper.Watching);
            return n;
        }

        public void Frames(int n)
        {
            for (int i = 0; i < n; i++) R.Frame();
        }

        public int Redraws => R.Pen.Redraws;
        public PlaybackSnapshot Snap => R.Engine.Snapshot();
        public List<string> Log => R.Log.Lines.Select(l => l.Text).Where(l => l.Contains("song swap")).ToList();
    }

    // ------------------------------------------------------------------ swaps

    [Theory] // [AC-song-swap-1][EDGE-song-swap-21]
    [InlineData("next")]
    [InlineData("prev")]
    [InlineData("row")]
    [InlineData("same")]
    public void Next_WhilePlaying_SoundOnly_SwapsWithoutRedraw(string how)
    {
        var x = new Rig().Playing();
        if (how == "prev")
        {
            x.R.Frame(NextCmd);
            x.Through();
            x.E.Calls.Clear();
            x.R.Engine.TakeSongStart();
        }
        int redraws = x.Redraws;
        Cmd cmd = how switch
        {
            "next" => NextCmd,
            "prev" => PrevCmd,
            "row" => new Cmd.Play(x.Ids[2]),
            _ => new Cmd.Play(x.Ids[0]),
        };
        x.R.Frame(cmd);
        x.R.Frame();   // the switch's turn: the file resolves, the sound is held
        Assert.Contains("Hold", x.E.Calls);
        Assert.False(x.R.Engine.TakeSongStart());
        x.Through();
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(PlaybackState.Playing, x.R.Engine.State);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.True(x.R.Engine.TakeSongStart());
        Assert.False(x.R.Engine.TakeSongStart());
        string expect = how switch { "next" => "b", "prev" => "a", "row" => "c", _ => "a" };
        Assert.StartsWith(expect, x.R.Selected);
    }

    [Fact] // [AC-song-swap-1][EDGE-song-swap-40]
    public void Snapshot_SwappingDuringWaitAndHold()
    {
        var x = new Rig().Playing();
        x.R.Wait(60);   // a ends: the autoplay delay runs
        Assert.Equal(PlaybackState.Switching, x.Snap.State);
        Assert.False(x.Snap.Swapping);
        var vm = new NowPlayingViewModel(x.Snap);
        Assert.StartsWith(Strings.NowPlaying.SwitchingRedrawFmt[..9], vm.StateText);

        x.Override = _ => SwapSongs.Full("a");   // Penumbra still on a's file: the swap waits, a still plays
        x.R.Wait(2);
        Assert.True(x.Snap.Swapping);
        Assert.DoesNotContain("Hold", x.E.Calls);
        vm = new NowPlayingViewModel(x.Snap);
        Assert.Equal(Strings.NowPlaying.Swapping, vm.StateText);
        x.Override = null;
        x.R.Frame();
        Assert.Contains("Hold", x.E.Calls);
        Assert.True(x.Snap.Swapping);
        x.Through();
        Assert.False(x.Snap.Swapping);
    }

    [Fact] // [AC-song-swap-2]
    public void Autoplay_HoldsWhenDelayEnds_TimedFromStart()
    {
        var x = new Rig().Playing();
        int m = x.R.Pen.Calls.Count;
        x.R.Wait(60);
        Assert.Contains(x.R.Pen.Calls.Skip(m), c => c.StartsWith("Set M/P="));   // written on the end frame
        x.R.Wait(1.75);
        Assert.DoesNotContain("Hold", x.E.Calls);
        x.R.Wait(0.25);
        Assert.Contains("Hold", x.E.Calls);
        int frames = x.Through();
        Assert.Equal(1, x.Redraws);
        Assert.Equal(PlaybackState.Playing, x.Snap.State);
        Assert.Equal(TimeSpan.Zero, x.Snap.Elapsed);
        Assert.True(frames > 1);
        x.R.Clock.Advance(59.9);
        x.R.Frame();
        Assert.StartsWith("b", x.R.Selected);   // b's end is a minute after its swap started
        x.R.Clock.Advance(0.1);
        x.R.Frame();
        Assert.StartsWith("c", x.R.Selected);
    }

    [Fact] // [AC-song-swap-3]
    public void Seek_Swaps_TimedFromCutStart()
    {
        var s = new FakeSeekFiles();
        var x = new Rig(seeks: s).Playing();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.R.Frame();
        Assert.Contains("Hold", x.E.Calls);
        Assert.Contains("Resolve " + SwapSongs.GamePath, x.R.Pen.Calls);
        x.Through();
        Assert.Equal(1, x.Redraws);
        Assert.True(x.R.Engine.TakeSeekRedraw());
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);
    }

    [Fact] // [AC-song-swap-3][EDGE-song-swap-26]
    public void SeekUnderOneSecond_SwapsFromZero()
    {
        var s = new FakeSeekFiles();
        var x = new Rig(seeks: s).Playing();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.Through();
        x.E.Calls.Clear();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(0.5)));
        x.Through();
        Assert.Equal(1, x.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);   // checked against a's own file
        Assert.Equal(TimeSpan.Zero, x.Snap.Elapsed);
    }

    [Fact] // [AC-song-swap-3][EDGE-song-swap-46]
    public void SeekSwapUnsettled_ElapsedIsSeekTarget()
    {
        var s = new FakeSeekFiles();
        var x = new Rig(seeks: s).Playing();
        x.R.Wait(5);
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.R.Frame();
        Assert.True(x.R.Swapper!.Active);
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);
        var vm = new NowPlayingViewModel(x.Snap);
        Assert.Equal(29.9 / 60, vm.Progress, 3);
        x.R.Clock.Advance(0.5);
        x.R.Frame();
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);

        // A fallback redraw: still timed from the cut's start.
        var y = new Rig(new FakeSongEmitter { StartOnResume = false }, new FakeSeekFiles()).Playing();
        y.R.Frame(new Cmd.Seek(y.Ids[0], TimeSpan.FromSeconds(30)));
        for (int i = 0; i < 40 && y.Redraws < 2; i++) y.R.Wait(0.1);
        Assert.Equal(2, y.Redraws);
        Assert.Equal(TimeSpan.FromSeconds(29.9), y.Snap.Elapsed);
    }

    [Fact] // [EDGE-song-swap-33][EDGE-song-swap-41]
    public void SecondSeekDuringSeekSwap_SwapsToNewCut()
    {
        var s = new FakeSeekFiles();
        var reg = new RegistrySongEmitter(0x10);
        var r = new EngineRig(s, reg, null, SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b"));
        r.Pen.Resolver = p => r.Pen.SeekMods.TryGetValue(FakePenumbra.Collection, out var m) && m.TryGetValue(p, out var f) ? f
                              : r.Selected is { } sel && sel != "Off" ? SwapSongs.Full(sel[..1]) : p;
        var ids = r.AddAll(A, B);
        r.Frame(new Cmd.Play(ids[0]));
        r.Frame();
        r.Frame(new Cmd.Seek(ids[0], TimeSpan.FromSeconds(20)));
        r.Frame();   // held
        int writes = reg.Memory.Writes.Count;
        Assert.True(reg.Registry.Holding);
        r.Frame(new Cmd.Seek(ids[0], TimeSpan.FromSeconds(40)));
        r.Frame();   // the second swap holds again: nothing new written to the held entry
        Assert.Equal(writes, reg.Memory.Writes.Count);
        Assert.Equal(SwapSongs.GamePath, reg.Registry.CoveredPath(new[] { SwapSongs.GamePath }));
        for (int i = 0; i < 8; i++) r.Frame();
        Assert.False(r.Swapper!.Active);
        Assert.Equal(1, r.Pen.Redraws);
        Assert.Equal(TimeSpan.FromSeconds(39.9), r.Engine.Snapshot().Elapsed);
        Assert.Contains("KeepOnly 2", s.Ops);
    }

    [Fact] // [EDGE-song-swap-4][EDGE-song-swap-41]
    public void CommandDuringHold_RestartsSwap()
    {
        var reg = new RegistrySongEmitter(0x10);
        var r = new EngineRig(null, reg, null, SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b"), SwapSongs.Opt(C, "c"));
        r.Pen.Resolver = p => r.Selected is { } sel && sel != "Off" ? SwapSongs.Full(sel[..1]) : p;
        var ids = r.AddAll(A, B, C);
        r.Frame(new Cmd.Play(ids[0]));
        r.Frame();
        r.Frame(NextCmd);
        r.Frame();   // b held
        Assert.True(reg.Registry.Holding);
        int writes = reg.Memory.Writes.Count;
        r.Frame(NextCmd);   // c, during the settle
        r.Frame();
        Assert.Equal(writes, reg.Memory.Writes.Count);   // the repeated Hold wrote nothing
        for (int i = 0; i < 8; i++) r.Frame();
        Assert.Equal(1, r.Pen.Redraws);
        Assert.StartsWith("c", r.Selected);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        Assert.False(reg.Registry.Holding);
    }

    // ------------------------------------------------------------------ redraws as today

    [Theory] // [AC-song-swap-4][EDGE-song-swap-5][EDGE-song-swap-18]
    [InlineData("dance")]
    [InlineData("enable")]
    [InlineData("fromIdle")]
    [InlineData("fromInterrupted")]
    [InlineData("stop")]
    [InlineData("queueEnd")]
    [InlineData("ineligibleThenEligible")]
    public void NotSongOnly_Redraws(string what)
    {
        var songs = new[] { SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b", what == "dance" ? FileKinds.Song | FileKinds.Dance : FileKinds.Song), SwapSongs.Opt(C, "c") };
        var x = new Rig(songs: songs);
        if (what == "fromIdle")
        {
            x.R.Frame(new Cmd.Play(x.Ids[0]));
            x.R.Frame();
            Assert.Equal(1, x.Redraws);
            Assert.DoesNotContain("Hold", x.E.Calls);
            return;
        }
        x.Playing();
        int before = x.Redraws;
        switch (what)
        {
            case "dance":
                x.R.Frame(NextCmd);
                x.R.Frame();
                break;
            case "enable":
                x.R.Pen.Mods["M"] = new ModState(false, x.R.Pen.Mods["M"]!.Selected);
                x.R.Frame(NextCmd);
                x.R.Frame();
                break;
            case "fromInterrupted":
                x.R.Pen.Status = PenumbraStatus.Missing;
                x.R.Frame();
                Assert.Equal(PlaybackState.Interrupted, x.R.Engine.State);
                x.R.Pen.Status = PenumbraStatus.Available;
                x.R.Frame(new Cmd.Play(x.Ids[1]));
                x.R.Frame();
                break;
            case "stop":
                x.R.Frame(StopCmd);
                x.R.Frame();
                break;
            case "queueEnd":
                x.R.Frame(new Cmd.Play(x.Ids[2]));
                x.Through();
                x.E.Calls.Clear();
                before = x.Redraws;
                x.R.Wait(60);
                x.R.Wait(2.5);
                Assert.Equal(PlaybackState.Idle, x.R.Engine.State);
                break;
            case "ineligibleThenEligible":
                // b changes a dance: its switch is pending; c (sound-only) replaces it before the redraw.
                var y = new Rig(songs: new[] { SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b", FileKinds.Song | FileKinds.Dance), SwapSongs.Opt(C, "c") }).Playing();
                y.R.Wait(60);   // a ends: b is written, the delay runs
                y.R.Frame(new Cmd.Play(y.Ids[2]));
                y.R.Frame();
                Assert.Equal(2, y.Redraws);
                Assert.DoesNotContain("Hold", y.E.Calls);
                return;
        }
        Assert.Equal(before + 1, x.Redraws);
        Assert.DoesNotContain("Hold", x.E.Calls);
    }

    [Fact] // [AC-song-swap-4][EDGE-song-swap-14]
    public void TitleScrollerOn_Redraws()
    {
        var x = new Rig();
        x.Allowed = false;   // the controller's rule: the setting on and the scroller off
        x.Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
        Assert.Empty(x.E.Writes);
    }

    [Fact] // [AC-silent-song-warning-5]
    public void ScrollerOn_HooksReady_CheckOnlyReads()
    {
        var x = new Rig();
        x.Allowed = false;   // the scroller on; the hooks stay Ready
        x.Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Wait(10);
        Assert.Equal(2, x.Redraws);
        Assert.NotEmpty(x.E.Calls);
        Assert.All(x.E.Calls, c => Assert.Equal("Covered", c));   // reads only: never Hold or Resume
        Assert.Empty(x.Log);   // no swap
        Assert.Contains(x.R.Log.Lines, l => l.Text.StartsWith("[Pickles] Song sound check:"));
    }

    [Fact] // [AC-song-swap-4][EDGE-song-swap-34]
    public void MarkRedrawOwed_NextSwitchRedraws()
    {
        var x = new Rig().Playing();
        x.R.Engine.MarkRedrawOwed();
        x.R.Frame(NextCmd);
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
        Assert.Empty(x.E.Writes);
        x.R.Frame(NextCmd);   // that redraw paid it: the next one swaps
        x.Through();
        Assert.Equal(2, x.Redraws);
        Assert.Contains("Hold", x.E.Calls);
    }

    [Theory] // [AC-song-swap-5][EDGE-song-swap-1][EDGE-song-swap-10][EDGE-song-swap-29]
    [InlineData("unknown")]
    [InlineData("noRoot")]
    [InlineData("noSongFiles")]
    [InlineData("refusedSource")]
    [InlineData("otherPath")]
    public void EmitterUnknown_PathMismatch_NoExpectedFile_RedrawsWithoutHolding(string what)
    {
        var b = what switch
        {
            "noSongFiles" => new OptionInfo(B, new[] { SwapSongs.GamePath }, FileKinds.Song, null, true),
            "refusedSource" => SwapSongs.Opt(B, "b", source: "../../evil.scd"),
            _ => SwapSongs.Opt(B, "b"),
        };
        var x = new Rig(songs: new[] { SwapSongs.Opt(A, "a"), b });
        if (what == "unknown") x.E.Covers = null;
        if (what == "otherPath") x.E.Covers = "sound/bpmother.scd";
        x.Playing();
        if (what == "noRoot") x.R.Pen.Root = null;
        x.R.Frame(NextCmd);
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
        Assert.Empty(x.E.Writes);
        Assert.False(x.R.Swapper!.Active);
    }

    [Fact] // [AC-song-swap-5][EDGE-song-swap-30]
    public void ResolveLag_WaitsOldSongStillPlaying_ThenHolds()
    {
        var x = new Rig().Playing();
        x.Override = _ => SwapSongs.Full("a");
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Wait(1);
        Assert.Empty(x.E.Writes);   // a still plays
        Assert.True(x.R.Swapper!.Active);
        x.Override = null;
        x.R.Frame();
        Assert.Equal(new[] { "Hold" }, x.E.Writes);
        x.Through();
        Assert.Equal(1, x.Redraws);
        Assert.Equal(PlaybackState.Playing, x.Snap.State);
    }

    [Theory] // [AC-song-swap-5][EDGE-song-swap-31]
    [InlineData("foreign")]
    [InlineData("null")]
    [InlineData("throws")]
    [InlineData("malformed")]
    public void ResolveNeverMatches_WrongFile_RedrawsWithNoHold(string what)
    {
        var x = new Rig().Playing();
        switch (what)
        {
            case "foreign": x.Override = _ => "C:/other/mod/x.scd"; break;
            case "null": x.Override = _ => null; break;
            case "throws": x.Override = _ => throw new InvalidOperationException("ipc"); break;
            default: x.Override = _ => "C:\\bad\u0000name.scd"; break;
        }
        x.R.Frame(NextCmd);
        x.R.Wait(1.75);
        Assert.Equal(1, x.Redraws);
        x.R.Wait(0.5);
        Assert.Equal(2, x.Redraws);
        Assert.Empty(x.E.Writes);   // no silence: nothing was held
        Assert.Equal(SwapFailure.WrongFile, x.R.Swapper!.LastFailure);
    }

    [Fact] // [AC-song-swap-5][EDGE-song-swap-31]
    public void ResumeRecheckFails_ReleasesThenRedraws()
    {
        var x = new Rig().Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();   // held
        x.Override = _ => "C:/other/x.scd";
        x.Frames(3);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Equal(2, x.Redraws);
        Assert.Equal(SwapFailure.WrongFile, x.R.Swapper!.LastFailure);
    }

    [Fact] // [AC-song-swap-5][EDGE-song-swap-2]
    public void EmitterGoneAtResume_FallsBackToRedraw()
    {
        var x = new Rig(new FakeSongEmitter { ResumeResult = false }).Playing();
        x.R.Frame(NextCmd);
        x.Through();
        Assert.Equal(2, x.Redraws);
        Assert.Equal(SwapFailure.EmitterGone, x.R.Swapper!.LastFailure);
        Assert.Equal(PlaybackState.Playing, x.Snap.State);
    }

    [Fact] // [AC-song-swap-5][EDGE-song-swap-3]
    public void NotStartedIn2s_FallsBackToRedraw_TimedFromRedraw()
    {
        var x = new Rig(new FakeSongEmitter { StartOnResume = false }).Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Wait(2.5);   // the settle (3 frames), then 2 s with no sound
        Assert.Equal(1, x.Redraws);
        int frames = 0;
        while (x.Redraws == 1 && frames++ < 8) x.R.Wait(0.25);
        Assert.Equal(2, x.Redraws);
        Assert.Equal(SwapFailure.NotStarted, x.R.Swapper!.LastFailure);
        Assert.Equal(TimeSpan.Zero, x.Snap.Elapsed);   // timed from the redraw
    }

    [Fact] // [AC-song-swap-5][EDGE-song-swap-13]
    public void UnavailableMidSwap_FallsBackToRedraw()
    {
        var x = new Rig().Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.E.Status = SongEmitterStatus.Unavailable;
        x.R.Frame();
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);   // re-armed, then the redraw
        Assert.Equal(2, x.Redraws);
        Assert.Equal(SwapFailure.Unavailable, x.R.Swapper!.LastFailure);
    }

    // ------------------------------------------------------------------ the song's start

    [Fact] // [AC-song-swap-6]
    public void SwapStart_DrivesSongStartConsumers()
    {
        var x = new Rig().Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        Assert.False(x.R.Engine.TakeSongStart());   // not at the hold
        x.Frames(3);
        x.R.Frame();
        Assert.True(x.R.Engine.TakeSongStart());
        Assert.False(x.R.Engine.TakeDanceChange());
        Assert.False(x.R.Engine.TakePlayStart());
        Assert.Equal(TimeSpan.Zero, x.Snap.Elapsed);
    }

    [Fact] // [AC-song-swap-7][EDGE-song-swap-27]
    public void SettingOff_NoEmitterCalls_RedrawAsToday()
    {
        var x = new Rig();
        x.Allowed = false;
        x.E.Status = SongEmitterStatus.Off;   // as the game has it with the setting off: no hooks
        x.Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Wait(60);
        x.R.Wait(2.5);
        Assert.Equal(3, x.Redraws);
        Assert.DoesNotContain(x.E.Calls, c => c is "Covered" or "Hold" or "Resume");

        // No swapper at all (the engine's default): as today.
        var r = new EngineRig(SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b"));
        var ids = r.AddAll(A, B);
        r.Frame(new Cmd.Play(ids[0]));
        r.Frame();
        r.Frame(NextCmd);
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
    }

    [Fact] // [AC-song-swap-8]
    public void ChangeLog_HeldStartedFellBack()
    {
        var x = new Rig().Playing();
        x.R.Frame(NextCmd);
        x.Through();
        Assert.Contains(x.R.Log.Lines.Select(l => l.Text), l => l.Contains("song swap (no redraw) for \"b (00:01:00)\": waiting for Penumbra") && l.Contains("Trigger:"));
        Assert.Contains(x.R.Log.Lines.Select(l => l.Text), l => l.Contains("song swap (no redraw) for \"b (00:01:00)\": started."));

        foreach (var (emitter, text) in new (FakeSongEmitter, string)[]
                 {
                     (new FakeSongEmitter { ResumeResult = false }, "the dance's sound was gone"),
                     (new FakeSongEmitter { StartOnResume = false }, "the song didn't start in time"),
                 })
        {
            var y = new Rig(emitter).Playing();
            y.R.Frame(NextCmd);
            y.R.Wait(3);
            Assert.Contains(y.R.Log.Lines.Select(l => l.Text), l => l.Contains("fell back to a redraw: " + text));
        }
        var z = new Rig().Playing();
        z.Override = _ => "C:/x.scd";
        z.R.Frame(NextCmd);
        z.R.Wait(3);
        Assert.Contains(z.R.Log.Lines.Select(l => l.Text), l => l.Contains("fell back to a redraw: Penumbra didn't resolve the new file in time"));
        var w = new Rig().Playing();
        w.R.Frame(NextCmd);
        w.R.Frame();
        w.E.Status = SongEmitterStatus.Unavailable;
        w.R.Frame();
        Assert.Contains(w.R.Log.Lines.Select(l => l.Text), l => l.Contains("fell back to a redraw: the song swap stopped being available"));
        Assert.DoesNotContain(x.R.Log.Lines.Select(l => l.Text).Concat(z.R.Log.Lines.Select(l => l.Text)), l => l.Contains("song swap") && l.Contains(":/"));   // no file paths
    }

    // ------------------------------------------------------------------ never silent

    [Fact] // [AC-song-swap-9][EDGE-song-swap-8]
    public void InterruptDuringHold_Releases()
    {
        var x = new Rig().Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Pen.Status = PenumbraStatus.Missing;
        x.R.Frame();
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Equal(PlaybackState.Interrupted, x.Snap.State);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-7]
    public void StopDuringHold_ConfirmedRedraw_Forgets()
    {
        var x = new Rig().Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Frame(StopCmd);
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
        Assert.Equal(new[] { "Hold" }, x.E.Writes);   // no blip of the new song
        Assert.Contains("Forget", x.E.Calls);
        Assert.False(x.R.Swapper!.Unsettled);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-15]
    public void SwapFails_RedrawFails_Releases()
    {
        var x = new Rig().Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Pen.RedrawOk = false;
        x.R.Frame(StopCmd);
        x.R.Frame();
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);   // the failed redraw left the hold: re-armed
        x.R.Pen.RedrawOk = true;
        x.R.Frame(new Cmd.Play(x.Ids[2]));
        x.R.Frame();
        Assert.Equal(3, x.Redraws);   // from stop: a redraw anyway
        x.E.Calls.Clear();
        x.R.Pen.RedrawOk = false;
        x.R.Frame(new Cmd.Play(x.Ids[1]));   // owed after a dance change that never got its redraw
        x.R.Engine.MarkRedrawOwed();
        x.R.Frame();
        x.R.Pen.RedrawOk = true;
        x.R.Frame(NextCmd);
        x.R.Frame();
        Assert.Equal(5, x.Redraws);   // the failed redraw kept it owed: the next switch redraws too
        Assert.Empty(x.E.Writes);
    }

    [Fact] // [EDGE-song-swap-9]
    public void CharacterAbsentAtRedrawPoint_WaitsThenSwaps()
    {
        var x = new Rig().Playing();
        x.R.Wait(60);
        x.R.Game.PlayerPresent = false;
        x.R.Wait(3);
        Assert.Empty(x.E.Writes);
        x.R.Game.PlayerPresent = true;
        x.Through();
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Equal(1, x.Redraws);
    }

    [Fact] // [EDGE-song-swap-9]
    public void FallbackWaitsForCharacter()
    {
        var x = new Rig().Playing();
        x.Override = _ => "C:/x.scd";
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Game.PlayerPresent = false;
        x.R.Wait(3);
        Assert.Equal(1, x.Redraws);
        x.R.Game.PlayerPresent = true;
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
    }

    [Fact] // [EDGE-song-swap-11]
    public void SeekWithApplyNow_Redraws()
    {
        // The engine's rule: a seek redraw that also serves Apply now (cue pending) never swaps.
        var s = new FakeSeekFiles();
        var x = new Rig(seeks: s).Playing();
        x.R.Engine.MarkRedrawOwed();   // what Apply now's write leaves (cueRedrawPending sets redrawOwed)
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
        Assert.Empty(x.E.Writes);
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);
    }

    private static string[] NotTried(EngineRig r) =>
        r.Log.Lines.Where(l => l.Text.Contains("song swap not tried")).Select(l => l.Level + ": " + l.Text).ToArray();

    [Fact] // [AC-song-swap-7]
    public void SettingOff_NoNotTriedLine()
    {
        var x = new Rig(null, new FakeSeekFiles()) { Allowed = false }.Playing();
        x.R.Frame(NextCmd);
        x.R.Frame();
        x.R.Frame(new Cmd.Seek(x.Ids[1], TimeSpan.FromSeconds(20)));
        x.R.Frame();
        Assert.Equal(3, x.Redraws);
        Assert.Empty(NotTried(x.R));
    }

    [Fact] // [AC-song-swap-4]
    public void NotTriedLine_SaysWhy()
    {
        string[] Why(Rig r, Action? before = null)
        {
            r.R.Log.Lines.Clear();
            before?.Invoke();
            r.R.Frame(NextCmd);
            r.R.Frame();
            return NotTried(r.R);
        }

        var stop = new Rig();
        stop.R.Frame(new Cmd.Play(stop.Ids[0]));
        stop.R.Frame();
        Assert.Contains(NotTried(stop.R), l => l.StartsWith("Debug: ") && l.Contains("\"a (00:01:00)\"") && l.Contains("nothing was playing"));

        var hooks = new Rig(new FakeSongEmitter()).Playing();
        Assert.Contains(Why(hooks, () => hooks.E.Status = SongEmitterStatus.Unavailable), l => l.Contains("game hooks aren't ready"));

        var unknown = new Rig(new FakeSongEmitter()).Playing();
        Assert.Contains(Why(unknown, () => unknown.E.Covers = null), l => l.Contains("song sound isn't known yet"));

        var owed = new Rig().Playing();
        Assert.Contains(Why(owed, () => owed.R.Engine.MarkRedrawOwed()), l => l.Contains("title scroller changed"));

        var file = new Rig(null, null, SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b", source: "C:/abs/b.scd"), SwapSongs.Opt(C, "c")).Playing();
        var lines = Why(file);
        Assert.Contains(lines, l => l.Contains("file couldn't be located"));
        Assert.DoesNotContain(file.R.Log.Lines, l => l.Text.Contains("C:/abs"));
    }

    [Fact] // [EDGE-song-swap-12]
    public void SongEndSkippedDuringSeekHoldAndWatch()
    {
        // During a jump's swap: a's old end (60 s) passes while the jump back to 10 s is held and waiting.
        var x = new Rig(new FakeSongEmitter { StartOnResume = false }, new FakeSeekFiles()).Playing();
        x.R.Wait(59.5);
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(10)));
        x.R.Frame();
        Assert.True(x.R.Swapper!.Active);
        x.R.Wait(1);   // now 60.5 s after a started
        Assert.StartsWith("a", x.R.Selected);
        Assert.True(x.R.Swapper.Active);
        Assert.DoesNotContain(x.R.Pen.Calls, c => c.StartsWith("Set M/P=b"));

        // During a watch: the same, after a command that failed took the swap over.
        var y = new Rig(new FakeSongEmitter { StartOnResume = false }, new FakeSeekFiles()).Playing();
        y.R.Wait(59);
        y.R.Frame(new Cmd.Seek(y.Ids[0], TimeSpan.FromSeconds(10)));
        y.R.Frame();
        y.R.Pen.Lookup = CollectionLookup.Failed;
        y.R.Frame(NextCmd);
        Assert.True(y.R.Swapper!.Watching);
        y.R.Wait(1.5);   // 60.5 s after a started, inside the watch's 2 s
        Assert.StartsWith("a", y.R.Selected);
        Assert.True(y.R.Swapper.Watching);
    }

    [Fact] // [AC-song-swap-2][AC-song-swap-6]
    public void SwapTimedFromConfirmedStart_NotFromBeginOrHold()
    {
        var x = new Rig().Playing();
        x.Override = _ => SwapSongs.Full("a");
        x.R.Frame(NextCmd);
        x.R.Wait(1);   // the file wait, with the clock moving
        x.Override = null;
        int frames = 0;
        do { x.R.Wait(0.25); frames++; }   // hold, settle, resume, start: every frame a quarter second
        while (x.R.Swapper!.Active && frames < 20);
        Assert.Equal(PlaybackState.Playing, x.Snap.State);
        Assert.Equal(TimeSpan.Zero, x.Snap.Elapsed);   // not 1 s+ (Begin) or 0.25 s+ (the hold)
        x.R.Clock.Advance(59.9);
        x.R.Frame();
        Assert.StartsWith("b", x.R.Selected);
        x.R.Clock.Advance(0.1);
        x.R.Frame();
        Assert.StartsWith("c", x.R.Selected);
    }

    [Fact] // [AC-song-swap-4][EDGE-song-swap-18]
    public void FailedSwitchAcceptedWrites_RetryRedraws()
    {
        // b and c in a disabled mod N: b's switch enables N, then fails on its option; the retry to c must redraw
        // for the newly enabled mod even though c's own switch is sound-only.
        const string NB = "nb (00:01:00)", NC = "nc (00:01:00)";
        var x = new Rig();
        x.R.Library = Lib(Mod("M", G("M", "P", OffOpt(), SwapSongs.Opt(A, "a"), SwapSongs.Opt(B, "b"), SwapSongs.Opt(C, "c"))),
                          Mod("N", G("N", "P", OffOpt(), SwapSongs.Opt(NB, "nb"), SwapSongs.Opt(NC, "nc"))));
        x.R.Pen.Mods["N"] = new ModState(false, Sel(("P", "Off")));
        x.R.Queue.Add(new[] { new SongKey("N", "P", NB), new SongKey("N", "P", NC) });
        x.Playing();
        x.R.Frame(new Cmd.Play(x.Ids[2]));   // c, the last of M's: autoplay goes on to N's
        x.Through();
        x.E.Calls.Clear();
        int redraws = x.Redraws;
        x.R.Pen.FailSetOption[NB] = 5;
        x.Override = _ => Path.GetFullPath("C:/mods/N/songs/nc.scd");
        x.R.Wait(60);
        x.R.Wait(5);
        Assert.Equal(NC, x.R.Pen.Selected("N", "P"));
        Assert.Contains("Enable N", x.R.Pen.Calls);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.E.Writes);
    }

    [Fact] // [EDGE-song-swap-16]
    public void RetryFromPlaying_Swaps()
    {
        var x = new Rig().Playing();
        x.R.Pen.FailSetOption[B] = 5;
        x.R.Wait(60);   // a ends: b fails, the retry goes to c
        x.R.Wait(4);
        x.Through();
        Assert.StartsWith("c", x.R.Selected);
        Assert.Equal(1, x.Redraws);
        Assert.Contains("Hold", x.E.Calls);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-22]
    public void OrphanHold_IsWatched_TimedFromMappedStart()
    {
        var s = new FakeSeekFiles();
        var x = new Rig(seeks: s).Playing();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.R.Frame();   // held
        x.R.Pen.Lookup = CollectionLookup.Failed;   // the command fails without a chain: a keeps playing
        x.R.Frame(NextCmd);   // cancels the seek swap, then fails: a keeps playing
        Assert.True(x.R.Swapper!.Watching || x.R.Swapper.Unsettled);
        x.Through();
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Equal(1, x.Redraws);
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-32]
    public void CancelDuringWaiting_FailedCommand_TimesFromMappedStart()
    {
        var e = new FakeSongEmitter { StartOnResume = false };
        var x = new Rig(e, new FakeSeekFiles()).Playing();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.Frames(5);   // resumed, waiting for the sound
        x.R.Pen.Lookup = CollectionLookup.Failed;   // the command fails without a chain: a keeps playing
        x.R.Frame(NextCmd);
        Assert.True(x.R.Swapper!.Watching);
        e.Started = true;
        x.R.Frame();
        Assert.False(x.R.Swapper.Watching);
        Assert.Equal(1, x.Redraws);
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-32]
    public void CancelDuringWaiting_NoClip_RestartRedraw()
    {
        var x = new Rig(new FakeSongEmitter { StartOnResume = false }, new FakeSeekFiles()).Playing();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.Frames(5);
        x.R.Clock.Advance(1);
        x.R.Pen.Lookup = CollectionLookup.Failed;   // the command fails without a chain: a keeps playing
        x.R.Frame(NextCmd);
        x.R.Clock.Advance(0.9);
        x.R.Frame();
        Assert.Equal(1, x.Redraws);
        x.R.Clock.Advance(0.2);   // the original 2 s deadline, not a new one
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);
    }

    [Fact] // [EDGE-song-swap-45]
    public void WatchedSwap_Unavailable_RestartRedraw()
    {
        var x = new Rig(new FakeSongEmitter { StartOnResume = false }, new FakeSeekFiles()).Playing();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.R.Frame();
        x.R.Pen.Lookup = CollectionLookup.Failed;   // the command fails without a chain: a keeps playing
        x.R.Frame(NextCmd);
        Assert.True(x.R.Swapper!.Watching);
        x.E.Status = SongEmitterStatus.Unavailable;
        x.R.Frame();
        Assert.Equal(2, x.Redraws);
        Assert.False(x.R.Swapper.Watching);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-47]
    public void WatchThenNext_EndsWatch_NoLaterRestartRedraw()
    {
        var e = new FakeSongEmitter { StartOnResume = false };
        var x = new Rig(e, new FakeSeekFiles()).Playing();
        x.R.Frame(new Cmd.Seek(x.Ids[0], TimeSpan.FromSeconds(30)));
        x.R.Frame();
        x.R.Pen.Lookup = CollectionLookup.Failed;   // the command fails without a chain: a keeps playing
        x.R.Frame(NextCmd);
        Assert.True(x.R.Swapper!.Watching);
        x.R.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
        e.StartOnResume = true;
        x.R.Frame(NextCmd);   // succeeds: the watch ends
        Assert.False(x.R.Swapper.Watching);
        x.Through();
        int redraws = x.Redraws;
        x.R.Wait(3);   // past the old watch's deadline
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(1, redraws);
        Assert.StartsWith("b", x.R.Selected);
    }

    [Fact] // [EDGE-song-swap-28]
    public void WindowClosedSongEnd_NoSwap()
    {
        var x = new Rig().Playing();
        x.R.WindowOpen = false;
        x.R.Wait(63);
        Assert.Empty(x.E.Writes);
        Assert.StartsWith("a", x.R.Selected);
    }
}

/// <summary>The swap with dance/VFX cues and Apply now (through the controller, as the cue tests do).</summary>
public class SongSwapCueTests
{
    [Fact] // [AC-song-swap-4]
    public void CueWriteOnSwitch_Redraws()
    {
        var e = new FakeSongEmitter();
        using var r = new CueRig(emitter: e);
        r.Cue(1, CueFixtures.Set("Pickles", "Flamethrower", "Red"));
        r.Play(0);
        int redraws = r.Pen.Redraws;
        r.Do(new Cmd.Next());
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Empty(e.Writes);

        // A cue-less song after it: the cue's redraw paid it, so this one swaps.
        r.Do(new Cmd.Next(), frames: 8);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Contains("Hold", e.Writes);
    }

    [Fact] // [AC-song-swap-4][EDGE-song-swap-6]
    public void ApplyNowPending_ThenSwitch_Redraws()
    {
        var e = new FakeSongEmitter();
        using var r = new CueRig(emitter: e);
        r.Play(0);
        r.Cue(0, CueFixtures.Set("Pickles", "Flamethrower", "Red"));
        int redraws = r.Pen.Redraws;
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));   // its redraw is due next frame...
        r.C.Post(new Cmd.Next());                  // ...but Next comes first
        r.R.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Empty(e.Writes);
    }

    [Fact] // [EDGE-song-swap-6]
    public void ApplyNow_ThenNext_Redraws()
    {
        var e = new FakeSongEmitter();
        using var r = new CueRig(emitter: e);
        r.Play(0);
        r.Cue(0, CueFixtures.Set("Pickles", "Flamethrower", "Red"));
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);   // Apply now's redraw
        int redraws = r.Pen.Redraws;
        r.Do(new Cmd.Next(), frames: 8);
        Assert.Equal(redraws, r.Pen.Redraws);   // that redraw paid for the cue: the next song-only switch swaps
        Assert.Contains("Hold", e.Writes);
    }

    [Fact] // [EDGE-song-swap-11]
    public void ApplyNowDuringSeekSwap_OneSharedRedraw_Forgets()
    {
        var e = new FakeSongEmitter { StartOnResume = false };
        using var r = new CueRig(seeks: new FakeSeekFiles(), emitter: e);
        r.Play(0);
        r.Cue(0, CueFixtures.Set("Pickles", "Flamethrower", "Red"));
        int redraws = r.Pen.Redraws;
        r.C.Post(new Cmd.Seek(r.Id(0), TimeSpan.FromSeconds(30)));
        r.R.Update(2);   // the jump's swap holds
        Assert.Equal(new[] { "Hold" }, e.Writes);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);   // one redraw serves the jump and the cue
        Assert.Equal(new[] { "Hold" }, e.Writes);
        Assert.Contains("Forget", e.Calls);
        Assert.Equal(TimeSpan.FromSeconds(29.9), r.Snap.Playback.Elapsed);
    }

    [Fact] // [EDGE-song-swap-11]
    public void ApplyNowNothingToChange_DuringSeekSwap_SwapCarriesOn()
    {
        var e = new FakeSongEmitter();
        using var r = new CueRig(seeks: new FakeSeekFiles(), emitter: e);
        r.Play(0);
        int redraws = r.Pen.Redraws;
        r.C.Post(new Cmd.Seek(r.Id(0), TimeSpan.FromSeconds(30)));
        r.R.Update(2);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));   // no cue: nothing to change
        r.R.Update(8);
        Assert.Equal(redraws, r.Pen.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, e.Writes);
    }
}
