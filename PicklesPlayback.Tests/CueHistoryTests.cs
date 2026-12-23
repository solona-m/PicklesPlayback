using PicklesPlayback.Gui;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Tidying the queue doesn't undo the dances and VFX of songs already played (<see cref="CueHistory"/>).</summary>
public class CueHistoryTests
{
    private static readonly Guid[] G = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
    private static readonly Cue Red = C(Set("Pickles", "Flamethrower", "Red")), Blue = C(Set("Pickles", "Flamethrower", "Blue"));

    private static List<CuePlayed> Rows(params int[] ids) => ids.Select(i => new CuePlayed(G[i], Cue.Empty)).ToList();
    private static int[] Ids(IEnumerable<CueStep> steps) => steps.Select(s => Array.IndexOf(G, s.EntryId)).ToArray();
    private static int[] Steps(int[] played, int[] queue, int target) => Ids(CueHistory.Steps(Rows(played), Rows(queue), Array.IndexOf(queue, target)));

    [Fact] // [AC-cue-issues-16]
    public void Steps_EveryCase()
    {
        Assert.Equal(new[] { 0, 1, 2 }, Steps([], [0, 1, 2, 3], 2));             // the first apply: every row to it
        Assert.Equal(new[] { 0, 1, 2, 3 }, Steps([0, 1], [0, 1, 2, 3], 3));      // a skipped row counts
        Assert.Equal(new[] { 0, 1, 2 }, Steps([0, 1], [1, 2, 3], 2));            // a played one was removed
        Assert.Equal(new[] { 0, 1, 2 }, Steps([0, 1], [0, 2, 3], 2));            // the last played one was removed
        Assert.Equal(new[] { 0, 1, 2 }, Steps([0, 1], [2, 3], 2));               // all were
        Assert.Equal(new[] { 0, 1 }, Steps([0, 1], [0, 1, 2], 1));               // Apply now
        Assert.Equal(new[] { 0 }, Steps([0, 1, 2], [0, 1, 2], 0));               // back to the first
        Assert.Equal(new[] { 0, 4 }, Steps([0, 1, 2], [0, 4, 1, 2], 4));         // back to a row that never played
        Assert.Null(CueHistory.Steps(Rows(0, 1), Rows(1, 2), 1)[0].QueueIndex);
    }

    [Fact] // [EDGE-cue-issues-40]
    public void ReplayedSong_FoldedLast()
    {
        Assert.Equal(new[] { 1, 0 }, Steps([0, 1], [1, 0, 2], 0));   // moved after the current one: plays again
        Assert.Equal(new[] { 1, 0, 2 }, Steps([1, 0], [1, 0, 2], 2));
    }

    [Fact] // [EDGE-cue-issues-41]
    public void MovedAbovePlaying_PlayedCounts_UnplayedDoesNot()
    {
        Assert.Equal(new[] { 0, 1, 2 }, Steps([0, 1], [3, 0, 1, 2], 2));   // 3 never played
        Assert.Equal(new[] { 0, 1, 2 }, Steps([0, 1], [1, 0, 2], 2));      // 0 did
    }

    [Theory] // [AC-cue-issues-16]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("sort")]
    public void RemoveMoveSortPlayed_ChangesCarry_PanelAgrees(string how)
    {
        using var r = new CueRig();
        string target = CueRig.Songs[2];
        if (how == "sort")   // c, a, b: sorted by name, the played c ends up after the next song, b
        {
            r.C.Post(new Edit.MoveEntryTo(r.Id(2), 0));
            r.R.Update();
            target = CueRig.Songs[1];
            Assert.Equal(target, r.C.Queue.Entries[2].Key.OptionName);
        }
        r.Cue(0, Red.Changes[0]);
        r.Cue(2, Set("Pickles", "Snow", "Heavy"));
        r.Play(0);
        r.Do(new Cmd.Next());
        r.C.Post(how switch
        {
            "remove" => new Edit.RemoveEntry(r.Id(0)),
            "move" => new Edit.MoveEntryTo(r.Id(0), 2),
            _ => new Edit.SortQueue(PicklesPlayback.Library.SongSort.Name, false),
        });
        r.R.Update();
        var c = r.C.Queue.Entries.Single(e => e.Key.OptionName == target).EntryId;
        var queue = new QueueViewModel(_ => { }, _ => { });
        queue.SelectOnly(c);
        var before = new CuePanelViewModel(_ => { }, queue).Targets(r.Snap).Single().Before;
        Assert.Equal(new[] { "Red" }, before.Get("Pickles", "Flamethrower"));
        int m = r.Mark();
        r.C.Post(new Cmd.Play(c));
        r.R.Update(2);
        Assert.Equal("Red", r.Sel("Pickles", "Flamethrower"));
        Assert.Equal("Heavy", r.Sel("Pickles", "Snow"));
        Assert.DoesNotContain(r.CueWrites(m), w => w.Contains("Flamethrower"));
        r.Do(new Cmd.Stop());
        Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
        Assert.Empty(r.Snap.Cues.Played);
    }

    [Theory] // QA: a new set after the last one ended with the window closed
    [InlineData("mix")]
    [InlineData("clear")]
    public void NewSetAfterClosedEnd_StartsWithoutTheOldCues(string how)
    {
        using var r = new CueRig();
        int[] energies = [9, 5, 1];
        for (int i = 0; i < 3; i++) r.C.Post(new Edit.SetEnergyOverride(new[] { r.R.Key(CueRig.Songs[i]) }, energies[i]));
        r.Cue(0, Red.Changes[0]);
        r.Play(0);
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Next());
        Assert.Equal("Red", r.Sel("Pickles", "Flamethrower"));
        r.R.WindowOpen = false;
        r.R.Wait(62, 1);
        r.R.WindowOpen = true;
        r.R.Update(2);
        if (how == "mix") r.C.Post(new Edit.AutoMixQueue());
        else
        {
            r.C.Post(new Edit.ClearQueue());
            r.R.Add(CueRig.Songs[1], CueRig.Songs[2]);
        }
        r.R.Update();
        Assert.Empty(r.Snap.Cues.Played);
        Assert.NotEqual(CueRig.Songs[0], r.C.Queue.Entries[0].Key.OptionName);
        r.Do(new Cmd.Play());
        Assert.Equal(r.Id(0), r.C.Engine.CurrentEntryId);
        Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
    }

    [Fact] // [EDGE-cue-issues-18]
    public void EditPlayedCue_StillCounts()
    {
        using var r = new CueRig();
        r.Cue(0, Red.Changes[0]);
        r.Play(0);
        r.Do(new Cmd.Next());
        r.Cue(0, Blue.Changes[0]);
        r.Do(new Cmd.Next());
        Assert.Equal("Blue", r.Sel("Pickles", "Flamethrower"));
    }

    [Fact] // [EDGE-cue-issues-19]
    public void PreviousAfterRemoval_Truncates()
    {
        Assert.Equal(new[] { 0, 1 }, Steps([0, 1, 2, 3], [0, 1, 3], 1));   // 2 and 3 no longer count
        using var r = new CueRig();
        r.Cue(1, Red.Changes[0]);
        r.Play(0);
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Next());
        r.C.Post(new Edit.RemoveEntry(r.Id(1)));
        r.R.Update();
        Assert.Equal("Red", r.Sel("Pickles", "Flamethrower"));
        r.Do(new Cmd.Previous());
        Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));   // before the removed song, its change isn't on
    }

    [Fact] // [AC-cue-issues-16]
    public void Before_IndexesAreQueueRows_RemovedSongsHaveNone()
    {
        var cat = Catalog(Pickles());
        var init = Initial(cat, ("Pickles", On(("Flamethrower", new[] { "Off" }))));
        var queue = new List<CuePlayed> { new(G[5], Cue.Empty), new(G[1], C(Set("Pickles", "Snow", "Heavy"))), new(G[2], Cue.Empty) };
        var b = CueHistory.Before([new(G[0], Red), new(G[1], Cue.Empty)], queue, 2, cat, init, null);
        Assert.Equal(new[] { "Red" }, b.Get("Pickles", "Flamethrower"));
        Assert.Null(b.SetAtOf("Pickles", "Flamethrower"));
        Assert.Equal(1, b.SetAtOf("Pickles", "Snow"));
    }
}
