using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>Seek in the engine: the cut, the seek temporary mod, the next-frame redraw, the timing and every cleanup.</summary>
public class SeekEngineTests
{
    private static readonly Cmd StopCmd = new Cmd.Stop();
    private static readonly Cmd NextCmd = new Cmd.Next();
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)";

    /// <summary>a, b, c queued; a playing (its switch and redraw done).</summary>
    private static (EngineRig R, FakeSeekFiles S, Guid[] Ids) Playing()
    {
        var s = new FakeSeekFiles();
        var r = new EngineRig(s, S(A), S(B), S(C));
        var ids = r.AddAll(A, B, C);
        r.Frame(new Cmd.Play(ids[0]));
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        return (r, s, ids);
    }

    private static Cmd Seek(Guid id, double seconds) => new Cmd.Seek(id, TimeSpan.FromSeconds(seconds));

    private static int Mark(EngineRig r) => r.Pen.Calls.Count;
    private static List<string> Since(EngineRig r, int mark) => r.Pen.Calls.Skip(mark).ToList();
    private static TimeSpan Elapsed(EngineRig r) => r.Engine.Snapshot().Elapsed;

    /// <summary>Seek, then its redraw on the next frame.</summary>
    private static void SeekAndRedraw(EngineRig r, Guid id, double seconds)
    {
        r.Frame(Seek(id, seconds));
        r.Frame();
    }

    [Fact] // [AC-song-seek-1]
    public void SeekEngine_Playing_SeekCutsSetsRedirect_RedrawNextFrame_ElapsedFromStart()
    {
        var (r, s, ids) = Playing();
        int m = Mark(r);
        r.Frame(Seek(ids[0], 30));
        Assert.Equal(new[] { "Cut a (00:01:00)@30" }, s.Ops);
        Assert.Equal(new[] { "Collection", "SeekRemove", "SeekSet" }, Since(r, m));   // no redraw on the write's frame
        Assert.Equal("cut-1", r.Pen.SeekMods[FakePenumbra.Collection]["sound/bpmsolona.scd"]);
        r.Frame();
        Assert.Equal(new[] { "Collection", "SeekRemove", "SeekSet", "Redraw" }, Since(r, m));
        Assert.Equal(TimeSpan.FromSeconds(29.9), Elapsed(r));
        Assert.True(r.Engine.TakeSeekRedraw());
        Assert.False(r.Engine.TakeSeekRedraw());
        r.Wait(1);
        Assert.Equal(TimeSpan.FromSeconds(30.9), Elapsed(r));
        Assert.Equal(1, r.Pen.Redraws - 1);   // one for a's start, one for the seek
        Assert.Contains(r.Log.Lines, l => l.Level == "Info" && l.Text.Contains("redraw (jump in \"a (00:01:00)\" to 0:29). Trigger: progress bar seek. Result: OK."));
    }

    [Fact] // [AC-cue-issues-19]
    public void CutPending_NothingWritten_AppliedOnCompletionFrame()
    {
        var (r, s, ids) = Playing();
        s.Hold = true;
        int m = Mark(r);
        r.Frame(Seek(ids[0], 30));
        r.Frame();
        r.Frame();
        Assert.DoesNotContain(Since(r, m), c => c is "SeekSet" or "SeekRemove" or "Redraw");   // the song plays on meanwhile
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        s.Hold = false;
        m = Mark(r);
        r.Frame();
        Assert.Equal(new[] { "Collection", "SeekRemove", "SeekSet" }, Since(r, m));   // the collection is looked up again
        r.Frame();
        Assert.Equal("Redraw", Since(r, m)[^1]);
        Assert.Equal(TimeSpan.FromSeconds(29.9), Elapsed(r));
    }

    [Theory] // [EDGE-cue-issues-23]
    [InlineData("seek")]
    [InlineData("switch")]
    [InlineData("stop")]
    [InlineData("gone")]
    public void CutSuperseded_NeverApplied(string by)
    {
        var (r, s, ids) = Playing();
        s.Hold = true;
        r.Frame(Seek(ids[0], 30));
        if (by == "gone") r.Game.PlayerPresent = false;
        r.Frame(by switch { "seek" => [Seek(ids[0], 40)], "switch" => [NextCmd], "stop" => [StopCmd], _ => Array.Empty<Cmd>() });
        Assert.Contains("Cancel 1", s.Ops);
        s.Hold = false;
        r.Game.PlayerPresent = true;
        r.Wait(5);
        Assert.Equal(by == "seek" ? 1 : 0, r.Pen.Calls.Count(c => c == "SeekSet"));
        if (by == "seek") Assert.Equal("cut-2", r.Pen.SeekMods[FakePenumbra.Collection]["sound/bpmsolona.scd"]);
    }

    [Fact] // [AC-song-seek-1][EDGE-song-seek-33]
    public void SeekEngine_SongEndsAtLengthMinusStart_Autoplays()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 50);   // starts at 49.9: 10.1 s left
        r.Wait(10);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        Assert.Equal(ids[0], r.Engine.CurrentEntryId);
        r.Wait(0.25);
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);   // b selected, its redraw after the delay
        Assert.Equal(B, r.Selected);
        Assert.Empty(r.Pen.SeekMods);   // the seek mod went with the switch
        Assert.DoesNotContain("KeepOnly null", s.Ops);   // the files wait for b's redraw
        r.Wait(2.25);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        Assert.Equal("KeepOnly null", s.Ops[^1]);
        Assert.True(Elapsed(r) < TimeSpan.FromSeconds(1));   // b is timed from its own start
    }

    [Fact] // [AC-song-seek-2][EDGE-song-seek-39][EDGE-song-seek-6]
    public void SeekEngine_CapturedEntryChangedMidDrag_Dropped()
    {
        var (r, s, ids) = Playing();
        r.Frame(NextCmd);
        r.Frame();
        int m = Mark(r);
        r.Frame(Seek(ids[0], 30));   // the drag began on a; b plays now
        r.Frame();
        Assert.Empty(s.Ops);
        Assert.Empty(Since(r, m));
        Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text == "[Pickles] Seek ignored: not the playing song.");
    }

    [Fact] // [EDGE-song-seek-6]
    public void SeekEngine_StaleEntry_Ignored_NoIpc()
    {
        var (r, s, _) = Playing();
        int m = Mark(r);
        r.Frame(Seek(Guid.NewGuid(), 30));
        Assert.Empty(s.Ops);
        Assert.Empty(Since(r, m));
        var idle = new EngineRig(new FakeSeekFiles(), S(A));
        var id = idle.Add(A);
        idle.Frame(Seek(id, 30));   // not playing
        Assert.Empty(idle.Seeks!.Ops);
        Assert.Empty(idle.Pen.Calls);
    }

    [Fact] // [AC-song-seek-4]
    public void SeekEngine_OnlyTemporaryWrites()
    {
        var (r, _, ids) = Playing();
        int m = Mark(r);
        SeekAndRedraw(r, ids[0], 30);
        SeekAndRedraw(r, ids[0], 0.5);
        r.Frame(StopCmd);
        r.Wait(1);
        var writes = Since(r, m).Where(c => FakePenumbra.IsPenumbraWrite(c)).ToList();
        Assert.All(writes, w => Assert.True(w.StartsWith("Seek") || w.StartsWith("Set ") || w.StartsWith("Remove") || w.StartsWith("SetOptions") || w == "Restore", w));
        Assert.DoesNotContain(r.Pen.Calls, c => c.Contains("Permanent", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-22]
    public void SeekEngine_Next_RemovesSeekBeforeRedraw_DeletesFilesAfterRedraw()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        int m = Mark(r);
        r.Frame(NextCmd);
        var calls = Since(r, m);
        Assert.Contains("SeekClear", calls);
        Assert.DoesNotContain("Redraw", calls);
        Assert.Empty(s.Ops);
        r.Frame();
        calls = Since(r, m);
        Assert.True(calls.IndexOf("SeekClear") < calls.IndexOf("Redraw"));
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
        Assert.Contains(r.Log.Lines, l => l.Text.Contains("remove Cue-cumber's seek temporary mod. Trigger: Next button. Result: OK"));
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-22]
    public void SeekEngine_NoSeekActive_CallSequenceUnchanged()
    {
        var with = Playing();
        var without = new EngineRig(S(A), S(B), S(C));
        var ids2 = without.AddAll(A, B, C);
        without.Frame(new Cmd.Play(ids2[0]));
        without.Frame();
        foreach (var r in new[] { with.R, without })
        {
            r.Frame(NextCmd);
            r.Frame();
            r.Frame(StopCmd);
            r.Wait(1);
        }
        Assert.Equal(without.Pen.Calls, with.R.Pen.Calls);
        Assert.Empty(with.S.Ops);
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-23]
    public void SeekEngine_StopQueueEndAllFailed_RemoveSeek()
    {
        // Stop: removed with the silence, files after its redraw
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        r.Frame(StopCmd);
        Assert.Empty(r.Pen.SeekMods);
        Assert.Empty(s.Ops);
        r.Frame();
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);

        // Queue end (Next on the last song): the same
        var (r2, s2, ids2) = Playing();
        r2.Frame(new Cmd.Play(ids2[2]));
        r2.Frame();
        SeekAndRedraw(r2, ids2[2], 30);
        s2.Ops.Clear();
        r2.Frame(NextCmd);
        Assert.Empty(r2.Pen.SeekMods);
        r2.Frame();
        Assert.Equal(new[] { "KeepOnly null" }, s2.Ops);

        // Every song failed: autoplay off a seeked song into songs that all fail
        var (r3, s3, ids3) = Playing();
        SeekAndRedraw(r3, ids3[0], 55);
        r3.Pen.FailSetOption[B] = 5;
        r3.Pen.FailSetOption[C] = 5;
        r3.Wait(12);
        Assert.Empty(r3.Pen.SeekMods);
        Assert.Contains("KeepOnly null", s3.Ops);

        // A refused silence: no redraw follows, so the files go at once
        var (r4, s4, ids4) = Playing();
        SeekAndRedraw(r4, ids4[0], 30);
        s4.Ops.Clear();
        r4.Pen.FailRestore = 19;
        r4.Frame(StopCmd);
        Assert.Equal(PlaybackState.Idle, r4.Engine.State);
        Assert.Empty(r4.Pen.SeekMods);
        Assert.Equal(new[] { "KeepOnly null" }, s4.Ops);
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-24]
    public void SeekEngine_InterruptZoneChange_RemovesViaTrackedCollections_DeletesAtOnce()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        int m = Mark(r);
        r.Game.PlayerPresent = false;
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Equal(new[] { "SeekClear" }, Since(r, m));   // no collection lookup: the tracked collections are used
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
        Assert.Contains(r.Log.Lines, l => l.Text.Contains("seek temporary mod. Trigger: playback interrupted. Result: OK"));
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-41][EDGE-song-seek-30]
    public void SeekEngine_ChatStopWhileIdleAfterClosedWindowEnd_ClearsSeek_RedrawsOnce()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 58);
        r.WindowOpen = false;
        r.Wait(2.5);   // the song ends with the window closed: nothing changes in Penumbra
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.NotEmpty(r.Pen.SeekMods);
        s.Ops.Clear();
        int m = Mark(r);
        var stop = CommandParser.Parse("stop").Command!;
        r.Frame(stop);   // the song was left on: a real Stop (#34)
        Assert.Equal(new[] { "Collection", "Restore", "SeekClear" }, Since(r, m));
        Assert.Empty(s.Ops);   // the cut goes after the redraw
        r.Wait(1);
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        int done = Mark(r);
        Assert.Contains(r.Log.Lines, l => l.Text.Contains("seek temporary mod. Trigger: /pickles stop. Result: OK"));
        r.Frame(stop);   // nothing left: no call
        Assert.Empty(Since(r, done));
    }

    [Fact] // [EDGE-song-seek-30]
    public void SeekEngine_WindowClosedSongEnd_SeekLeftOn_RemovedAtNextPlay()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 58);
        r.WindowOpen = false;
        r.Wait(2.5);
        Assert.NotEmpty(r.Pen.SeekMods);
        s.Ops.Clear();
        r.WindowOpen = true;
        r.Frame(new Cmd.Play(ids[1]));
        Assert.Empty(r.Pen.SeekMods);
        r.Frame();
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-49]
    public void SeekEngine_StopStopWhilePlaying_RemovesSeekOnce_KeepOnlyAfterSilenceRedraw()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        int m = Mark(r);
        r.Engine.ApplyFrame(new[] { StopCmd, StopCmd });
        r.Engine.Tick();
        r.Frame(StopCmd);
        r.Frame();
        Assert.Single(Since(r, m), "SeekClear");
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
        var calls = Since(r, m);
        Assert.True(calls.IndexOf("Redraw") >= 0);
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-49]
    public void SeekEngine_NextAtEndThenStop_RemovesSeekOnce_KeepOnlyAfterSilenceRedraw()
    {
        var (r, s, ids) = Playing();
        r.Frame(new Cmd.Play(ids[2]));
        r.Frame();
        SeekAndRedraw(r, ids[2], 30);
        s.Ops.Clear();
        int m = Mark(r);
        r.Frame(NextCmd, StopCmd);
        r.Frame(StopCmd);
        r.Frame();
        Assert.Single(Since(r, m), "SeekClear");
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
    }

    [Fact] // [AC-song-seek-5][EDGE-song-seek-18]
    public void SeekEngine_RemoveFailed_EarlierSeekKept_MessageNoRedraw()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        r.Pen.FailSeekRemove = 19;
        int redraws = r.Pen.Redraws;
        var before = Elapsed(r);
        r.Frame(Seek(ids[0], 40));
        r.Frame();
        Assert.Equal(redraws, r.Pen.Redraws);
        Assert.Equal("cut-1", r.Pen.SeekMods[FakePenumbra.Collection]["sound/bpmsolona.scd"]);
        Assert.Equal("Discard 2", s.Ops[^1]);
        Assert.StartsWith("Couldn't jump: ", r.Engine.Snapshot().Message);
        Assert.Equal(before, Elapsed(r));   // the clock didn't move: timing unchanged
        Assert.Contains(r.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("removing the earlier jump's failed: it stays"));
    }

    [Fact] // [AC-song-seek-5][EDGE-song-seek-18]
    public void SeekEngine_AddFailedAfterRemove_ClearsSeekState_UndoneMessage_OldFilesScheduled()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        r.Pen.FailSeekAddAfterRemove = true;
        r.Frame(Seek(ids[0], 40));
        Assert.Equal(string.Format(Strings.NowPlaying.SeekRefusedUndoneFmt, new IpcResult(8).Message), r.Engine.Snapshot().Message);
        Assert.Empty(r.Pen.SeekCollections);
        Assert.Equal(new[] { "Cut a (00:01:00)@40", "Discard 2", "KeepOnly null" }, s.Ops);   // no redraw pending: at once
        r.Pen.FailSeekAddAfterRemove = false;

        // With a redraw pending (an earlier seek this frame-pair), the old files wait for it
        var (r2, s2, ids2) = Playing();
        r2.Frame(Seek(ids2[0], 30));   // seek 1 set, its redraw pending
        r2.Pen.FailSeekAddAfterRemove = true;
        r2.Frame(Seek(ids2[0], 40));   // same frame as that redraw would be: the redraw stays pending (this frame wrote)
        Assert.DoesNotContain("KeepOnly null", s2.Ops);
        r2.Frame();
        Assert.Equal("KeepOnly null", s2.Ops[^1]);
        Assert.Equal(TimeSpan.Zero, Elapsed(r2));   // the redraw plays the song's own file: timed from 0
        Assert.Contains(r2.Log.Lines, l => l.Text.Contains("redraw (jump in \"a (00:01:00)\" to 0:00)"));   // logged as what it plays
        Assert.DoesNotContain(r2.Log.Lines, l => l.Text.Contains("redraw (jump in \"a (00:01:00)\" to 0:29)"));
    }

    [Fact] // [AC-song-seek-5][EDGE-song-seek-18]
    public void SeekEngine_AddFailedNothingBefore_MessageNoRedraw()
    {
        var (r, s, ids) = Playing();
        r.Pen.FailSeekAdd = 8;
        int redraws = r.Pen.Redraws;
        r.Frame(Seek(ids[0], 30));
        r.Frame();
        Assert.Equal(redraws, r.Pen.Redraws);
        Assert.Equal(string.Format(Strings.NowPlaying.SeekRefusedFmt, new IpcResult(8).Message), r.Engine.Snapshot().Message);
        Assert.Equal(new[] { "Cut a (00:01:00)@30", "Discard 1", "KeepOnly null" }, s.Ops);
    }

    [Theory] // [AC-song-seek-5][EDGE-song-seek-3]
    [InlineData("Unsupported")]
    [InlineData("ReadFailed")]
    [InlineData("PastEnd")]
    public void SeekEngine_CutFails_MessageShownSongUnchanged(string failure)
    {
        var (r, s, ids) = Playing();
        var f = Enum.Parse<SeekFailure>(failure);
        s.Fail = f;
        int m = Mark(r);
        r.Frame(Seek(ids[0], 30));
        r.Frame();
        Assert.Equal(new[] { "Collection" }, Since(r, m));   // no Penumbra write
        Assert.Equal(f switch
        {
            SeekFailure.PastEnd => Strings.NowPlaying.SeekPastEnd,
            SeekFailure.ReadFailed => Strings.NowPlaying.SeekReadFailed,
            _ => Strings.NowPlaying.SeekUnsupported,
        }, r.Engine.Snapshot().Message);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        Assert.Contains(r.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("not made: jump to 0:30"));
    }

    [Fact] // [EDGE-song-seek-3]
    public void SeekEngine_PastEnd_Message()
    {
        var (r, s, ids) = Playing();
        s.Fail = SeekFailure.PastEnd;
        r.Frame(Seek(ids[0], 58));
        Assert.Equal(Strings.NowPlaying.SeekPastEnd, r.Engine.Snapshot().Message);
    }

    [Fact] // [AC-song-seek-7][EDGE-song-seek-1]
    public void SeekEngine_BelowOneSecond_RestartNoCut_RemovesActiveSeek_DeletesAfterRedraw()
    {
        var (r, s, ids) = Playing();
        r.Wait(5);
        int m = Mark(r);
        r.Frame(Seek(ids[0], 0.4));   // no seek active: a plain restart
        r.Frame();
        Assert.Empty(s.Ops);
        Assert.Equal(new[] { "Collection", "Redraw" }, Since(r, m));
        Assert.Equal(TimeSpan.Zero, Elapsed(r));

        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        m = Mark(r);
        r.Frame(Seek(ids[0], 0));
        Assert.Equal(new[] { "Collection", "SeekClear" }, Since(r, m));
        Assert.Empty(s.Ops);
        r.Frame();
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
        Assert.Equal(TimeSpan.Zero, Elapsed(r));

        // removal refused: a warning, no redraw, files kept
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        r.Pen.FailSeekClear = 19;
        int redraws = r.Pen.Redraws;
        r.Frame(Seek(ids[0], 0.2));
        r.Frame();
        Assert.Equal(redraws, r.Pen.Redraws);
        Assert.Empty(s.Ops);
        Assert.Contains(r.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod"));
    }

    [Fact] // [EDGE-song-seek-2]
    public void SeekEngine_ClampsPosition()
    {
        var (r, s, ids) = Playing();
        r.Frame(Seek(ids[0], 75));
        Assert.Equal("Cut a (00:01:00)@59", s.Ops[^1]);
        r.Frame();
        s.Ops.Clear();
        int m = Mark(r);
        r.Frame(Seek(ids[0], -3));   // clamped to 0: a restart
        Assert.DoesNotContain(s.Ops, o => o.StartsWith("Cut"));
        Assert.Contains("SeekClear", Since(r, m));
    }

    [Fact] // [EDGE-song-seek-7]
    public void SeekEngine_SeekWithNextSameFrame_NextWins()
    {
        var (r, s, ids) = Playing();
        r.Frame(Seek(ids[0], 30), NextCmd);
        Assert.Empty(s.Ops);
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);
        var (r2, s2, ids2) = Playing();
        r2.Frame(NextCmd, Seek(ids2[0], 30));
        Assert.Empty(s2.Ops);
        Assert.Equal(ids2[1], r2.Engine.CurrentEntryId);
    }

    [Fact] // [EDGE-song-seek-7]
    public void SeekEngine_TwoSeeksSameFrame_LastWins()
    {
        var (r, s, ids) = Playing();
        r.Frame(Seek(ids[0], 20), Seek(ids[0], 40));
        Assert.Equal(new[] { "Cut a (00:01:00)@40" }, s.Ops);
    }

    [Fact] // [EDGE-song-seek-8]
    public void SeekEngine_CollectionLookupFails_MessageWarningNoWrite()
    {
        var (r, s, ids) = Playing();
        r.Pen.Lookup = new CollectionLookup(Guid.Empty, CollectionProblem.NoCollection);
        int m = Mark(r);
        r.Frame(Seek(ids[0], 30));
        Assert.Equal(new[] { "Collection" }, Since(r, m));
        Assert.Empty(s.Ops);
        Assert.Equal(Messages.NoCollection, r.Engine.Snapshot().Message);
        Assert.Contains(r.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("not made: jump to 0:30: no collection"));
    }

    [Fact] // [EDGE-song-seek-19][EDGE-song-seek-40]
    public void SeekEngine_SecondSeek_RemoveThenAdd_OneRedrawWhenPending_NewFileName_KeepOnlyCurrentAfterRedraw()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 20);
        Assert.Equal("KeepOnly 1", s.Ops[^1]);   // nothing older to delete; the current cut is kept
        s.Ops.Clear();
        int m = Mark(r);
        r.Frame(Seek(ids[0], 30));
        r.Frame(Seek(ids[0], 40));   // the second lands before the first's redraw: that redraw waits one more frame
        r.Frame();
        Assert.Equal(1, Since(r, m).Count(c => c == "Redraw"));
        Assert.Equal(new[] { "SeekRemove", "SeekSet" }, Since(r, m).Where(c => c.StartsWith("Seek")).Take(2));
        Assert.Equal("cut-3", r.Pen.SeekMods[FakePenumbra.Collection]["sound/bpmsolona.scd"]);
        Assert.Equal(new[] { "Cut a (00:01:00)@30", "Cut a (00:01:00)@40", "KeepOnly 3" }, s.Ops);
        Assert.Equal(TimeSpan.FromSeconds(39.9), Elapsed(r));
    }

    [Fact] // [EDGE-song-seek-38]
    public void SeekEngine_SeekRedraw_NotSameFrame_NextFrame()
    {
        var (r, _, ids) = Playing();
        int redraws = r.Pen.Redraws;
        r.Engine.ApplyFrame(new[] { Seek(ids[0], 30) });
        r.Engine.Tick();
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Engine.ApplyFrame(Array.Empty<Cmd>());
        r.Engine.Tick();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Fact] // [EDGE-song-seek-25]
    public void SeekEngine_RemovalFails_WarningFilesKept_RetriedNextCleanup()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        r.Pen.FailSeekClear = 19;
        r.Frame(NextCmd);
        r.Frame();
        Assert.NotEmpty(r.Pen.SeekMods);
        Assert.Empty(s.Ops);   // the mod may still point at them
        Assert.Contains(r.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod"));
        Assert.Contains(r.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("seek temporary mod. Trigger: Next button. Result: failed"));
        r.Pen.FailSeekClear = null;
        r.Frame(StopCmd);
        r.Frame();
        Assert.Empty(r.Pen.SeekMods);
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
    }

    [Fact] // [EDGE-song-seek-36]
    public void SeekEngine_PlayBadRowPlusSeek_SameAsPlayBadRowAlone()
    {
        var (r, s, ids) = Playing();
        r.Pen.FailSetOption[B] = 5;
        r.Frame(new Cmd.Play(ids[1]), Seek(ids[0], 30));
        Assert.Empty(s.Ops);
        Assert.Empty(r.Pen.SeekMods);
    }

    [Fact] // [EDGE-song-seek-37]
    public void SeekEngine_RestartPendingThenInterruptThenNext_ExactlyOneRedraw()
    {
        var (r, _, ids) = Playing();
        r.Frame(Seek(ids[0], 0.3));   // restart pending
        r.Game.PlayerPresent = false;
        int redraws = r.Pen.Redraws;
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        r.Game.PlayerPresent = true;
        r.Frame(NextCmd);
        r.Wait(1);
        Assert.Equal(redraws + 1, r.Pen.Redraws);   // b's only
        Assert.False(r.Engine.TakeSeekRedraw());
    }

    [Fact] // [EDGE-song-seek-45]
    public void SeekEngine_IdleStopPenumbraUnavailable_NoCallNoWarning_TrackingKept()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 58);
        r.WindowOpen = false;
        r.Wait(2.5);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        r.Pen.Status = PenumbraStatus.Missing;
        int m = Mark(r);
        s.Ops.Clear();
        r.Frame(StopCmd);
        Assert.Empty(Since(r, m));
        Assert.Empty(s.Ops);
        Assert.Empty(r.Engine.Snapshot().Warnings);
        r.Pen.Status = PenumbraStatus.Available;
        r.Frame(StopCmd);
        Assert.Equal(new[] { "Collection", "Restore", "SeekClear" }, Since(r, m));
    }

    [Fact] // [EDGE-song-seek-46]
    public void SeekEngine_DeferredTrim_InterruptBeforeRedraw_DeletesAtOnce()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        r.Frame(NextCmd);   // removed; files wait for b's redraw
        Assert.Empty(s.Ops);
        r.Pen.Status = PenumbraStatus.Missing;   // Penumbra goes before the redraw
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
    }

    [Fact] // [EDGE-song-seek-46]
    public void SeekEngine_DeferredTrim_NewSeekBetween_KeepsItsCut()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 20);
        s.Ops.Clear();
        r.Frame(Seek(ids[0], 0.2));   // restart: seek 1 removed, its file waits for the redraw
        r.Frame(Seek(ids[0], 40));    // a new seek before that redraw
        r.Frame();
        Assert.Equal("KeepOnly 2", s.Ops[^1]);   // cut 1 goes, cut 2 (in use) stays
        Assert.DoesNotContain("KeepOnly null", s.Ops);
    }

    [Fact] // [EDGE-song-seek-43]
    public void SeekEngine_ReResolvesSong_MovedModFolder_CutGetsResolvedSong_NoRekey()
    {
        // A rescan renamed the playing option (stats added) and gave it its .scd sources: the cut gets the library's
        // song under its new key, the queue keeps its key, and the length still comes from the playing song.
        var (r, s, ids) = Playing();
        var key = r.Queue.Entries[0].Key;
        int version = r.Queue.Version;
        const string renamed = "a (120 BPM) (00:02:00)";
        r.Library = SongLibraryTests.Lib(Mod("M", G("M", "P", OffOpt(),
            new OptionInfo(renamed, new[] { "sound/bpmsolona.scd" }, SongFiles: new Dictionary<string, string> { ["sound/bpmsolona.scd"] = "a.scd" }),
            S(B), S(C)), G("M", "Q", OffOpt(), S("q (00:01:00)"))));
        r.Frame(Seek(ids[0], 90));
        var cutSong = s.CutSongs.Single();
        Assert.Equal(renamed, cutSong.Key.OptionName);
        Assert.Equal("a.scd", cutSong.SongFiles!["sound/bpmsolona.scd"]);
        Assert.Equal("Cut a (120 BPM) (00:02:00)@59", s.Ops.Single());   // clamped to the playing song's 1:00, not the library's 2:00
        Assert.Equal(key, r.Queue.Entries[0].Key);
        Assert.Equal(version, r.Queue.Version);

        // Gone from the library (no unique match): ignored, the queue untouched
        var (r2, s2, ids2) = Playing();
        r2.Library = SongLibraryTests.Lib(Mod("M", G("M", "P", OffOpt(), S(B), S(C))));
        int m2 = Mark(r2);
        r2.Frame(Seek(ids2[0], 30));
        Assert.Empty(s2.Ops);
        Assert.Empty(Since(r2, m2));

        // Not loaded by Penumbra yet: ignored
        var (r3, s3, ids3) = Playing();
        r3.Library = r3.Library.WithLoadedState(_ => new Dictionary<string, (string[], int)>
        {
            ["P"] = (new[] { "Off", B, C }, 0), ["Q"] = (new[] { "Off", "q (00:01:00)" }, 0),
        });
        Assert.Equal(SongFlag.NotLoaded, r3.Library.Get(r3.Queue.Entries[0].Key)!.Flags);
        r3.Frame(Seek(ids3[0], 30));
        Assert.Empty(s3.Ops);
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-24]
    public void SeekEngine_InterruptPenumbraGone_NoCallTrackingKept_StopLaterClears()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        int m = Mark(r);
        r.Pen.Status = PenumbraStatus.Missing;
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Empty(Since(r, m));       // no call to a missing Penumbra
        Assert.Empty(s.Ops);             // the mod may still point at the cut
        Assert.NotEmpty(r.Pen.SeekMods);
        r.Pen.Status = PenumbraStatus.Available;
        r.Frame(StopCmd);                // Stop from Interrupted: the song and the seek go now
        Assert.Contains("SeekClear", Since(r, m));
        Assert.Empty(r.Pen.SeekMods);
        r.Wait(1);
        Assert.Contains("Redraw", Since(r, m));
        Assert.Equal(new[] { "KeepOnly null" }, s.Ops);
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-24][EDGE-song-seek-25]
    public void SeekEngine_InterruptRemovalRefused_TrackedFilesKept_Warning()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);
        s.Ops.Clear();
        r.Pen.FailSeekClear = 19;
        r.Game.PlayerPresent = false;
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.NotEmpty(r.Pen.SeekMods);
        Assert.Empty(s.Ops);
        Assert.Contains(r.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod"));
    }

    [Fact] // [EDGE-song-seek-4][EDGE-song-seek-5][EDGE-song-seek-6]
    public void SeekEngine_NotPlaying_Ignored_NoIpc()
    {
        // Switching (the frame after Next), stopping, interrupted: nothing
        var (r, s, ids) = Playing();
        r.Delay = TimeSpan.FromSeconds(2);
        r.Frame(NextCmd);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
        int m = Mark(r);
        r.Engine.ApplyFrame(new[] { Seek(ids[1], 30) });
        Assert.Empty(Since(r, m));
        r.Frame();
        r.Engine.ApplyFrame(new[] { StopCmd });   // stopping
        m = Mark(r);
        r.Engine.ApplyFrame(new[] { Seek(ids[1], 30) });
        Assert.Empty(Since(r, m));
        var (r2, s2, ids2) = Playing();
        r2.Game.PlayerPresent = false;
        r2.Frame();
        r2.Game.PlayerPresent = true;
        Assert.Equal(PlaybackState.Interrupted, r2.Engine.State);
        int m2 = Mark(r2);
        r2.Frame(Seek(ids2[0], 30));
        Assert.Empty(Since(r2, m2));
        Assert.Empty(s.Ops);
        Assert.Empty(s2.Ops);
    }

    [Fact] // [EDGE-song-seek-4]
    public void SeekEngine_UnknownLength_Ignored()
    {
        var s = new FakeSeekFiles();
        var r = new EngineRig(s, S("nolength"), S(B));
        var ids = r.AddAll("nolength", B);
        r.Frame(new Cmd.Play(ids[0]));
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        int m = Mark(r);
        r.Frame(Seek(ids[0], 30));
        Assert.Empty(s.Ops);
        Assert.Empty(Since(r, m));
        Assert.Contains(r.Log.Lines, l => l.Text == "[Pickles] Seek ignored: the song's length is unknown.");
    }

    [Fact] // [AC-song-seek-4]
    public void SeekEngine_IdlePlayStopSameFrame_AfterClosedWindowEnd_ClearsSeek()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 58);
        r.WindowOpen = false;
        r.Wait(2.5);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.NotEmpty(r.Pen.SeekMods);
        r.WindowOpen = true;
        s.Ops.Clear();
        r.Frame(new Cmd.Play(), StopCmd);
        Assert.Empty(r.Pen.SeekMods);
        r.Wait(1);   // the left-on song's silence redraws, then the cut goes
        Assert.Equal("KeepOnly null", s.Ops[^1]);
    }

    [Fact] // [AC-song-seek-4]
    public void SeekEngine_IdlePlayEverySongFails_AfterClosedWindowEnd_ClearsSeek()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 58);
        r.WindowOpen = false;
        r.Wait(2.5);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.NotEmpty(r.Pen.SeekMods);
        r.WindowOpen = true;
        foreach (var o in new[] { A, B, C }) r.Pen.FailSetOption[o] = 5;
        s.Ops.Clear();
        r.Frame(new Cmd.Play());
        r.Wait(10);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Empty(r.Pen.SeekMods);
        Assert.Equal("KeepOnly null", s.Ops[^1]);
        Assert.Contains(r.Log.Lines, l => l.Text.Contains("remove Cue-cumber's seek temporary mod. Trigger: every song failed") && l.Text.Contains("Result: OK"));
    }

    [Fact] // [EDGE-song-seek-25]
    public void SeekEngine_CleanupWarning_GoesOnceTheModIsGone()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 58);
        r.WindowOpen = false;
        r.Wait(2.5);
        r.Pen.FailSeekClear = 19;
        r.Frame(StopCmd);
        Assert.Contains(r.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod"));
        r.Pen.FailSeekClear = null;
        r.Wait(1);   // that Stop's redraw
        r.Frame(StopCmd);
        Assert.Empty(r.Pen.SeekMods);
        Assert.DoesNotContain(r.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod"));

        // a new jump's Remove then Add also clears it
        var (r2, _, ids2) = Playing();
        SeekAndRedraw(r2, ids2[0], 30);
        r2.Pen.FailSeekClear = 19;
        r2.Frame(NextCmd);
        r2.Frame();
        Assert.Contains(r2.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod"));
        r2.Pen.FailSeekClear = null;
        SeekAndRedraw(r2, ids2[1], 30);
        Assert.DoesNotContain(r2.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod"));
    }

    [Fact] // [EDGE-song-seek-29][EDGE-song-seek-18]
    public void SeekEngine_AddFailedInNewCollection_EarlierModStillRemovedAtCleanup()
    {
        var (r, s, ids) = Playing();
        SeekAndRedraw(r, ids[0], 30);   // the seek mod in the first collection
        r.Pen.Lookup = CollectionLookup.Found(new Guid("99999999-2222-3333-4444-555555555555"));
        r.Pen.FailSeekAdd = 8;
        s.Ops.Clear();
        r.Frame(Seek(ids[0], 40));      // nothing to remove in the new collection, and the add is refused
        Assert.NotEmpty(r.Pen.SeekMods);   // the first collection's mod is still there
        Assert.Equal(new[] { "Cut a (00:01:00)@40", "Discard 2" }, s.Ops);   // its cut is kept while that mod points at it
        r.Pen.FailSeekAdd = null;
        r.Frame(StopCmd);
        r.Frame();
        Assert.Empty(r.Pen.SeekMods);
        Assert.Equal("KeepOnly null", s.Ops[^1]);
    }
}
