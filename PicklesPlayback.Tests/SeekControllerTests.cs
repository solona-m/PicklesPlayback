using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Seek through the controller: dropped without Penumbra, shared redraws with Apply now, the expression, and unload.</summary>
public class SeekControllerTests
{
    private const ushort Smile = 70, StepDance = 101;

    private static ControllerRig Rig(FakeSeekFiles s, bool expression = false)
    {
        var r = new ControllerRig { Seeks = s };
        if (expression) r.Emotes = ExpressionEmoteTests.ExprCatalog;
        r.Config.ExpressionEmoteEnabled = expression;
        r.Config.StopEmoteEnabled = false;
        r.Config.SongModDirectories.Add("Muzik");
        r.Config.SongModsChosen = true;
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Update();
        r.Controller.Post(new Cmd.Play(r.Controller.Queue.Entries[0].EntryId));
        r.Update(2);
        Assert.Equal(PlaybackState.Playing, r.Controller.Engine.State);
        return r;
    }

    private static Guid First(ControllerRig r) => r.Controller.Queue.Entries[0].EntryId;

    [Fact] // [EDGE-song-seek-8]
    public void Controller_PenumbraNotReady_SeekDropped()
    {
        var s = new FakeSeekFiles();
        using var r = Rig(s);
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        r.Clock.Advance(PlaybackController.RefreshInterval.TotalSeconds);
        r.Update();
        int m = r.Pen.Calls.Count;
        r.Controller.Post(new Cmd.Seek(First(r), TimeSpan.FromSeconds(30)));
        r.Update(2);
        Assert.Empty(s.Ops);
        Assert.DoesNotContain(r.Pen.Calls.Skip(m), c => c.StartsWith("Seek") || c == "Redraw");
        Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("Ignored 1 transport command(s)"));
    }

    [Fact] // [EDGE-song-seek-34]
    public void Controller_SeekRedraw_RerunsExpressionNotPlayEmote()
    {
        var s = new FakeSeekFiles();
        using var r = Rig(s, expression: true);
        r.Wait(2);
        int smiles = r.Emote.Played.Count(p => p == Smile);
        int dances = r.Emote.Played.Count(p => p == StepDance);
        Assert.Equal(1, smiles);
        r.Controller.Post(new Cmd.Seek(First(r), TimeSpan.FromSeconds(30)));
        r.Update(2);
        r.Wait(2);
        Assert.Equal(2, r.Emote.Played.Count(p => p == Smile));   // the redraw cleared it: run again
        Assert.Equal(dances, r.Emote.Played.Count(p => p == StepDance));   // the On Play emote isn't re-run
        Assert.Empty(r.Emote.Restarted);   // [EDGE-dance-loops-12] nor its loop restarted
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-28]
    public void Controller_Dispose_DeletesCutFilesAfterRemoval()
    {
        var s = new FakeSeekFiles();
        var r = Rig(s);
        r.Controller.Post(new Cmd.Seek(First(r), TimeSpan.FromSeconds(30)));
        r.Update(2);
        r.Controller.Dispose();
        r.Dispose();
        Assert.Equal("DeleteAll", s.Ops[^1]);
    }

    [Fact] // [EDGE-song-seek-20][EDGE-song-seek-38]
    public void SeekEngine_SeekWithPendingApplyNow_OneRedrawNextFrame_TimingFromSeek()
    {
        var s = new FakeSeekFiles();
        using var c = new CueRig(seeks: s);
        c.Play(0);
        c.Cue(0, Set("Pickles", "Flamethrower", "Blue"));
        int m = c.Mark();
        c.C.Post(new Edit.ApplyCueNow(c.Id(0)));
        c.C.Post(new Cmd.Seek(c.Id(0), TimeSpan.FromSeconds(30)));   // same frame: the redraw waits for the next
        c.R.Update();
        Assert.Equal(0, c.Since(m).Count(x => x == "Redraw"));
        c.R.Update();
        Assert.Equal(1, c.Since(m).Count(x => x == "Redraw"));
        Assert.Equal(TimeSpan.FromSeconds(29.9), c.C.Engine.Snapshot().Elapsed);
        c.R.Update(3);
        Assert.Equal(1, c.Since(m).Count(x => x == "Redraw"));
    }

    [Fact] // [EDGE-song-seek-21][AC-song-seek-1]
    public void SeekEngine_FailedSwitchAfterSeek_ApplyNowStillTimedFromCut()
    {
        // Play on a bad row fails and a keeps playing from its cut: Apply now's redraw replays the cut, timed from it.
        var s = new FakeSeekFiles();
        using var c = new CueRig(seeks: s);
        c.Play(0);
        c.Do(new Cmd.Seek(c.Id(0), TimeSpan.FromSeconds(30)));
        c.Pen.FailSetOption["b (00:01:00)"] = 5;
        c.Do(new Cmd.Play(c.Id(1)));
        Assert.Equal(c.Id(0), c.C.Engine.CurrentEntryId);
        Assert.NotEmpty(c.Pen.SeekMods);
        c.Cue(0, Set("Pickles", "Flamethrower", "Blue"));
        c.C.Post(new Edit.ApplyCueNow(c.Id(0)));
        c.R.Update();
        Assert.Equal(TimeSpan.FromSeconds(29.9), c.C.Engine.Snapshot().Elapsed);
    }

    [Fact] // [EDGE-song-seek-21]
    public void SeekEngine_ApplyNowAfterSeek_TimingFromSeekPoint()
    {
        var s = new FakeSeekFiles();
        using var c = new CueRig(seeks: s);
        c.Play(0);
        c.Do(new Cmd.Seek(c.Id(0), TimeSpan.FromSeconds(30)));
        c.R.Wait(5);
        c.Cue(0, Set("Pickles", "Flamethrower", "Blue"));
        c.C.Post(new Edit.ApplyCueNow(c.Id(0)));
        c.R.Update();   // Apply now's redraw replays the cut from its start
        Assert.Equal(TimeSpan.FromSeconds(29.9), c.C.Engine.Snapshot().Elapsed);
        Assert.NotEmpty(c.Pen.SeekMods);
    }

    [Fact] // [AC-seek-sync-4][EDGE-seek-sync-13]
    public void Controller_FirstScan_SweepsSeekLeftoversWithRoot()
    {
        var s = new FakeSeekFiles();
        using (var r = new ControllerRig { Seeks = s })
        {
            r.Start();
            Assert.Equal(new[] { r.Pen.Root }, s.Swept);
            Assert.Empty(s.Ops);
        }

        var none = new FakeSeekFiles();
        using (var r = new ControllerRig { Seeks = none })
        {
            r.Pen.Root = null;
            r.Build();
            r.Update(3);
            Assert.Empty(none.Swept);
        }

        var off = new FakeSeekFiles();
        using (var r = new ControllerRig { Seeks = off })
        {
            r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
            r.Build();
            r.Update(3);
            Assert.Empty(off.Swept);
        }
    }
}
