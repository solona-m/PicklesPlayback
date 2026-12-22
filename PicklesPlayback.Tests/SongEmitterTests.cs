using System.Text;
using PicklesPlayback.Interop;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The swap's steps over a fake emitter (docs/design/song-swap.md).</summary>
public class SongSwapperTests
{
    private readonly FakeClock clock = new();
    private readonly FakeSongEmitter e = new();
    private bool ready = true;

    private SongSwapper New() => new(e, clock, () => true);

    private static void Ticks(SongSwapper s, int n)
    {
        for (int i = 0; i < n; i++) s.Tick();
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-32]
    public void Watch_EmitterGone_FailsAtNextTick()
    {
        var s = New();
        s.Begin(() => true);
        s.Tick();   // holds
        s.Cancel();
        e.ResumeResult = false;
        s.Watch();
        Assert.Equal(SwapStep.Failed, s.Tick());   // no clock advance: not 2 s of silence
        Assert.Equal(SwapFailure.NotStarted, s.LastFailure);
    }

    [Fact] // [AC-song-swap-1]
    public void Begin_WaitsForFile_Holds_Settles3Ticks_Rechecks_Resumes_StartedOnClip()
    {
        var s = New();
        Assert.True(s.CanSwap(new[] { SwapSongs.GamePath }, out var path));
        Assert.Equal(SwapSongs.GamePath, path);
        ready = false;
        s.Begin(() => ready);
        Assert.Empty(e.Writes);
        Assert.Equal(SwapStep.AwaitingFile, s.Tick());
        ready = true;
        Assert.Equal(SwapStep.Settling, s.Tick());
        Assert.Equal(new[] { "Hold" }, e.Writes);
        Assert.Equal(SwapStep.Settling, s.Tick());
        Assert.Equal(SwapStep.Settling, s.Tick());
        Assert.Equal(SwapStep.Waiting, s.Tick());   // the third settle tick re-checks and resumes
        Assert.Equal(new[] { "Hold", "Resume" }, e.Writes);
        Assert.Equal(SwapStep.Started, s.Tick());
        Assert.False(s.Active);
        Assert.False(s.Unsettled);
    }

    [Theory] // [AC-song-swap-5][EDGE-song-swap-2][EDGE-song-swap-3][EDGE-song-swap-13][EDGE-song-swap-31]
    [InlineData(SwapFailure.EmitterGone)]
    [InlineData(SwapFailure.WrongFile)]
    [InlineData(SwapFailure.NotStarted)]
    [InlineData(SwapFailure.Unavailable)]
    public void Tick_Failures(SwapFailure why)
    {
        var s = New();
        switch (why)
        {
            case SwapFailure.EmitterGone:
                e.ResumeResult = false;
                s.Begin(() => true);
                Ticks(s, 3);
                break;
            case SwapFailure.WrongFile:
                // At the file wait: 2 s after Begin, with no hold.
                s.Begin(() => false);
                clock.Advance(1.9);
                Assert.Equal(SwapStep.AwaitingFile, s.Tick());
                clock.Advance(0.1);
                Assert.Equal(SwapStep.Failed, s.Tick());
                Assert.Empty(e.Writes);
                // At the re-check: released.
                bool ok = true;
                s.Begin(() => ok);
                ok = false;
                Ticks(s, 3);
                Assert.Equal(new[] { "Hold", "Resume" }, e.Writes);
                break;
            case SwapFailure.NotStarted:
                e.StartOnResume = false;
                s.Begin(() => true);
                Ticks(s, 3);
                clock.Advance(1.9);
                Assert.Equal(SwapStep.Waiting, s.Tick());
                clock.Advance(0.1);
                s.Tick();
                break;
            case SwapFailure.Unavailable:
                s.Begin(() => true);
                e.Status = SongEmitterStatus.Unavailable;
                s.Tick();
                Assert.Equal(new[] { "Hold", "Resume" }, e.Writes);
                Assert.False(s.Unsettled);
                break;
        }
        Assert.Equal(why, s.LastFailure);
        Assert.False(s.Active);
    }

    [Fact] // [EDGE-song-swap-30]
    public void FileReadyLate_HoldsOnlyThen()
    {
        var s = New();
        ready = false;
        s.Begin(() => ready);
        clock.Advance(1);
        s.Tick();
        Assert.Empty(e.Writes);
        ready = true;
        s.Tick();
        Assert.Equal(new[] { "Hold" }, e.Writes);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-32]
    public void Cancel_KeepsUnsettled_Watch_KeepsDeadline_Release_RearmsOnlyWhenHeld_Forget_DoesNot()
    {
        // Cancelled while held: still unsettled; Release re-arms.
        var s = New();
        s.Begin(() => true);
        s.Cancel();
        Assert.False(s.Active);
        Assert.True(s.Unsettled);
        Assert.True(s.Release());
        Assert.Equal(new[] { "Hold", "Resume" }, e.Writes);

        // Cancelled while held: Forget ends it with no write.
        e.Calls.Clear();
        s.Begin(() => true);
        s.Cancel();
        s.Forget();
        Assert.Equal(new[] { "Hold" }, e.Writes);
        Assert.False(s.Unsettled);

        // Cancelled while waiting: Watch keeps the resume's deadline.
        e.Calls.Clear();
        e.StartOnResume = false;
        s.Begin(() => true);
        Ticks(s, 3);
        clock.Advance(1.5);
        s.Cancel();
        s.Watch();
        Assert.True(s.Watching);
        Assert.Equal(new[] { "Hold", "Resume" }, e.Writes);   // not resumed again
        clock.Advance(0.5);
        Assert.Equal(SwapStep.Failed, s.Tick());
        Assert.Equal(SwapFailure.NotStarted, s.LastFailure);
        Assert.False(s.Release());   // nothing left: no write
        Assert.Equal(new[] { "Hold", "Resume" }, e.Writes);
    }

    [Fact] // [EDGE-song-swap-1]
    public void Begin_HoldFalse_FailsEmitterGone()
    {
        e.HoldResult = false;
        var s = New();
        s.Begin(() => true);
        Assert.Equal(SwapStep.Failed, s.Tick());
        Assert.Equal(SwapFailure.EmitterGone, s.LastFailure);
        Assert.False(s.Unsettled);
    }

    [Fact] // [EDGE-song-swap-47]
    public void BeginDuringWatch_LeavesOneState()
    {
        e.StartOnResume = false;
        var s = New();
        s.Begin(() => true);
        s.Cancel();
        s.Watch();
        Assert.True(s.Watching);
        s.Begin(() => true);
        Assert.False(s.Watching);
        Assert.True(s.Active);
    }

    [Fact] // [EDGE-song-swap-47]
    public void CancelDuringWatch_EndsWatch_NoWrites()
    {
        e.StartOnResume = false;
        var s = New();
        s.Begin(() => true);
        s.Cancel();
        s.Watch();
        int writes = e.Writes.Count;
        s.Cancel();
        Assert.False(s.Watching);
        clock.Advance(5);
        Assert.NotEqual(SwapStep.Failed, s.Tick());   // no deadline fires for an ended watch
        Assert.Equal(writes, e.Writes.Count);
    }

    [Fact] // [AC-song-swap-7]
    public void NotAllowed_OrNotReady_CannotSwap()
    {
        Assert.False(new SongSwapper(e, clock, () => false).CanSwap(new[] { SwapSongs.GamePath }, out _));
        e.Status = SongEmitterStatus.Off;
        Assert.False(New().CanSwap(new[] { SwapSongs.GamePath }, out _));
        Assert.DoesNotContain("Covered", e.Calls);
    }
}

/// <summary>The registry's hold over raw emitter fields.</summary>
public class SongEmitterRegistryTests
{
    private const string P = SwapSongs.GamePath;
    private readonly FakeEmitterMemory mem = new();
    private readonly SongEmitterRegistry reg;

    public SongEmitterRegistryTests() => reg = new SongEmitterRegistry(mem);

    private void Capture(nint e, nint clip = 0, nint stamp = 1)
    {
        mem.Clips[e] = clip;
        reg.OnCue(e, P, stamp);
    }

    [Fact] // [AC-qa-harness-5]
    public void Describe_ListsTheEmitters_AndWritesNothing()
    {
        Assert.Empty(reg.Describe());
        Capture(0x10, 0x99);
        Capture(0x20);
        int writes = mem.Writes.Count;
        var all = reg.Describe().OrderBy(e => e.Clip).ToList();
        Assert.Equal(new nint[] { 0, 0x99 }, all.Select(e => e.Clip));
        Assert.All(all, e => Assert.Equal((P, "Captured"), (e.Path, e.State)));
        Assert.False(all[0].Playing);   // no clip: nothing to play
        Assert.Equal(writes, mem.Writes.Count);
        Assert.Empty(mem.Stopped);
    }

    [Fact] // [EDGE-song-swap-35][EDGE-song-swap-41]
    public void Hold_AfterCancel_IsIdempotent_CoveredWhileHeld()
    {
        Capture(0x10, 0x99);
        Assert.True(reg.Hold());
        Assert.Equal(new nint[] { 0x99 }, mem.Stopped);
        Assert.Equal(0, mem.GetClip(0x10));
        Assert.Equal(-1, mem.GetPlayTime(0x10));
        int writes = mem.Writes.Count;
        Assert.True(reg.Hold());
        Assert.Equal(writes, mem.Writes.Count);
        Assert.Equal(P, reg.CoveredPath(new[] { P }));   // held, no clip: still live

        Assert.True(reg.Resume());
        Assert.Equal(P, reg.CoveredPath(new[] { P }));   // resumed, no clip yet: still live
        Assert.True(reg.Hold());   // a resumed entry is held again
        Assert.Equal(-1, mem.GetPlayTime(0x10));
    }

    [Fact] // [EDGE-song-swap-35]
    public void Hold_IgnoresClipless_UnownedEntries()
    {
        Capture(0x10, clip: 0);
        Assert.Null(reg.CoveredPath(new[] { P }));
        Assert.False(reg.Hold());
        Assert.Empty(mem.Writes);
        Assert.False(reg.Holding);
    }

    [Fact] // [EDGE-song-swap-35]
    public void Hold_IgnoresFinishedClip()
    {
        Capture(0x10, 0x99);
        mem.Finished.Add(0x99);
        Assert.Null(reg.CoveredPath(new[] { P }));
        Assert.False(reg.Hold());
        Assert.Empty(mem.Writes);
    }

    [Fact] // [AC-song-swap-9]
    public void Resume_LeavesAPlayingEmitterAlone()
    {
        Capture(0x10, 0x99);
        reg.Hold();
        mem.Clips[0x10] = 0x55;   // something else started it meanwhile
        Assert.True(reg.Resume());
        Assert.Equal(-1, mem.GetPlayTime(0x10));
        Assert.True(reg.Started);
    }

    [Fact] // [EDGE-song-swap-36]
    public void CaptureDuringHold_Held_ReplayedHeldEmitter_Reheld()
    {
        Capture(0x10, 0x99);
        reg.Hold();
        Capture(0x20);   // a new cue: its sound isn't made yet
        Assert.Equal(-1, mem.GetPlayTime(0x20));
        mem.PlayTimes[0x10] = 0.5f;   // the game replays the held one
        reg.OnCue(0x10, P, 1);
        Assert.Equal(-1, mem.GetPlayTime(0x10));
        Assert.True(reg.Resume());
        Assert.Equal(0, mem.GetPlayTime(0x20));
    }

    [Fact] // [EDGE-song-swap-37]
    public void Hold_StopsClipsOutsideLock()
    {
        Capture(0x10, 0x99);
        var gate = typeof(SongEmitterRegistry).GetField("gate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(reg)!;
        mem.LockProbe = () => Monitor.IsEntered(gate);
        reg.Hold();
        Assert.Equal(new[] { false }, mem.LockHeldAtStop);
    }

    [Fact] // [AC-song-swap-1]
    public void Resume_RearmsHeld_StartedWhenClipReturns()
    {
        Capture(0x10, 0x99);
        reg.Hold();
        Assert.False(reg.Started);
        Assert.True(reg.Resume());
        Assert.Equal(0, mem.GetPlayTime(0x10));
        Assert.False(reg.Started);
        mem.Clips[0x10] = 0x77;
        Assert.True(reg.Started);
    }

    [Fact] // [EDGE-song-swap-2]
    public void Destroy_RemovesEntry_ResumeFalse()
    {
        Capture(0x10, 0x99);
        reg.Hold();
        reg.OnDestroy(0x10);
        Assert.False(reg.Resume());
        Assert.Equal(0, reg.Count);
    }

    [Fact] // [EDGE-song-swap-38]
    public void Clear_DropsEntriesWithoutWrites()
    {
        Capture(0x10, 0x99);
        reg.Hold();
        int writes = mem.Writes.Count;
        reg.Clear();
        Assert.Equal(0, reg.Count);
        Assert.False(reg.Holding);
        Assert.Equal(writes, mem.Writes.Count);
    }

    [Fact] // [EDGE-song-swap-43]
    public void Prune_DropsOnlyOtherStamps_SameFrameCaptureSurvivesNextUpdate()
    {
        Capture(0x10, 0x99, stamp: 1);
        Capture(0x20, 0x98, stamp: 2);   // captured after the cache moved to player 2
        reg.Prune(2);
        Assert.Equal(1, reg.Count);
        reg.Prune(2);   // the next Update: same address, nothing more goes
        Assert.Equal(1, reg.Count);
        Assert.Empty(mem.Writes);
    }

    [Fact] // [AC-song-swap-9]
    public void Forget_EndsHoldWithoutWrites()
    {
        Capture(0x10, 0x99);
        reg.Hold();
        int writes = mem.Writes.Count;
        reg.Forget();
        Assert.False(reg.Holding);
        Assert.Equal(writes, mem.Writes.Count);
        Assert.False(reg.Resume());   // nothing held any more
        Assert.Null(reg.CoveredPath(new[] { P }));   // captured again, no clip: not live
    }

    [Fact] // [EDGE-song-swap-10]
    public void CoveredPath_ReturnsMatchedElementOfGivenList()
    {
        Capture(0x10, 0x99);
        Assert.Equal("SOUND/BPMSOLONA.SCD", reg.CoveredPath(new[] { "sound/other.scd", "SOUND/BPMSOLONA.SCD" }));
        Assert.Null(reg.CoveredPath(new[] { "sound/other.scd" }));
    }
}

/// <summary>The hook's filters.</summary>
public class SongEmitterRulesTests
{
    [Theory] // [EDGE-song-swap-24]
    [InlineData("bpm.scd", true)]
    [InlineData("BPMLOOP.SCD", true)]
    [InlineData("sound/bpmloop.scd", true)]
    [InlineData("bgm.scd", false)]
    [InlineData("bpm.scd.bak", false)]
    [InlineData("xbpm.scd", false)]
    [InlineData("sound/xbpm.scd", false)]
    [InlineData("", false)]
    [InlineData("bpm", false)]
    public void IsBpmScd(string path, bool expected) => Assert.Equal(expected, SongEmitterRules.IsBpmScd(Encoding.UTF8.GetBytes(path)));

    [Theory] // [EDGE-song-swap-25][EDGE-song-swap-42]
    [InlineData(0x100, 0, 0x100, 0x200, 0, true)]     // the caster is the player
    [InlineData(0x101, 0, 0x100, 0x200, 0, false)]    // someone else
    [InlineData(0, 0x200, 0x100, 0x200, 0, true)]     // no caster: the player's current DrawObject
    [InlineData(0, 0x300, 0x100, 0x200, 0x300, true)] // the previous DrawObject, while its window is open
    [InlineData(0, 0x300, 0x100, 0x200, 0, false)]    // the window closed
    [InlineData(0, 0x200, 0, 0x200, 0, false)]        // no player
    [InlineData(0, 0, 0x100, 0, 0, false)]            // no listener draw object
    [InlineData(0x100, 0, 0, 0, 0, false)]            // a caster, but no player
    public void IsLocalCaster(long caster, long listenerDraw, long player, long playerDraw, long previous, bool expected) =>
        Assert.Equal(expected, SongEmitterRules.IsLocalCaster((nint)caster, (nint)listenerDraw, (nint)player, (nint)playerDraw, (nint)previous));

    [Fact] // [EDGE-song-swap-48]
    public void DrawObjectWindow_PreviousExpiresAfter2sOrFirstNewCapture()
    {
        var w = new DrawObjectWindow();
        w.Changed(0x300, TimeSpan.FromSeconds(10));
        Assert.Equal(0x300, w.Previous(TimeSpan.FromSeconds(11.9)));
        Assert.Equal(0, w.Previous(TimeSpan.FromSeconds(12)));

        w.Changed(0x400, TimeSpan.FromSeconds(20));
        Assert.Equal(0x400, w.Previous(TimeSpan.FromSeconds(20.5)));
        w.CapturedOnCurrent();
        Assert.Equal(0, w.Previous(TimeSpan.FromSeconds(20.6)));
    }
}

/// <summary>Where the swap expects Penumbra to point the song: built the seek store's way, never outside the mod.</summary>
public class SongSwapExpectedFileTests
{
    [Theory] // [EDGE-song-swap-44][EDGE-song-swap-29]
    [InlineData("./songs/a.scd", true)]
    [InlineData("x/../songs/a.scd", true)]
    [InlineData("songs\\a.scd", true)]
    [InlineData("songs/a.scd", true)]
    [InlineData("../../evil.scd", false)]
    [InlineData("/songs/a.scd", false)]
    [InlineData("C:/songs/a.scd", false)]
    public void ExpectedFile_Forms(string source, bool swaps)
    {
        var e = new FakeSongEmitter();
        var r = new EngineRig(null, e, null, SwapSongs.Opt("a (00:01:00)", "a"), SwapSongs.Opt("b (00:01:00)", "b", source: source.Replace("/a.", "/b.").Replace("\\a.", "\\b.")));
        // Penumbra answers in its own form: upper case, backslashes.
        r.Pen.Resolver = p => r.Selected is { } sel && sel != "Off" ? SwapSongs.Full(sel[..1]).ToUpperInvariant() : p;
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(new PlaybackCommand.Play(ids[0]));
        r.Frame();
        r.Frame(new PlaybackCommand.Next());
        r.Frame();
        Assert.Equal(swaps, e.Calls.Contains("Hold"));
        Assert.Equal(swaps ? 1 : 2, r.Pen.Redraws);
    }

    [Fact] // [EDGE-song-swap-44]
    public void ExpectedFile_Link_Refused()
    {
        string root = Path.Combine(Path.GetTempPath(), "swap-link-" + Guid.NewGuid().ToString("N"));
        string target = root + "-target";
        Directory.CreateDirectory(Path.Combine(root, "M"));
        Directory.CreateDirectory(target);
        try
        {
            try { Directory.CreateSymbolicLink(Path.Combine(root, "M", "songs"), target); }
            catch (Exception) { return; }   // no right to make links here: nothing to prove
            var e = new FakeSongEmitter();
            var r = new EngineRig(null, e, null, SwapSongs.Opt("a (00:01:00)", "a"), SwapSongs.Opt("b (00:01:00)", "b"));
            r.Pen.Root = root;
            r.Pen.Resolver = _ => Path.Combine(root, "M", "songs", "b.scd");
            var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
            r.Frame(new PlaybackCommand.Play(ids[0]));
            r.Frame();
            r.Frame(new PlaybackCommand.Next());
            r.Frame();
            Assert.DoesNotContain("Hold", e.Calls);
            Assert.Equal(2, r.Pen.Redraws);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
            try { Directory.Delete(target, true); } catch (IOException) { }
        }
    }
}
