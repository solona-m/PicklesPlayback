using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests;

public class QueueModelTests
{
    private static SongKey K(string o) => new("M", "P", o);

    [Fact] // [AC-playback-plugin-4]
    public void Add_Selection_AndAllFiltered_PreserveOrder()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a") });
        q.Add(new[] { K("b"), K("c") });
        Assert.Equal(new[] { "a", "b", "c" }, q.Entries.Select(e => e.Key.OptionName));
    }

    [Fact] // [AC-playback-plugin-4][EDGE-playback-plugin-20]
    public void Duplicates_DistinctEntries_RemoveOneLeavesOther()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("a") });
        Assert.NotEqual(q.Entries[0].EntryId, q.Entries[1].EntryId);
        var second = q.Entries[1].EntryId;
        Assert.True(q.Remove(q.Entries[0].EntryId, playing: null));
        Assert.Equal(second, Assert.Single(q.Entries).EntryId);
    }

    [Fact] // [AC-playback-plugin-4]
    public void MoveUpDown()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b"), K("c") });
        var c = q.Entries[2].EntryId;
        Assert.True(q.Move(c, -1));
        Assert.Equal(new[] { "a", "c", "b" }, q.Entries.Select(e => e.Key.OptionName));
        Assert.False(q.Move(q.Entries[0].EntryId, -1));
        Assert.False(q.Move(q.Entries[2].EntryId, +1));
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19][EDGE-playback-plugin-114]
    public void MoveTo_LandsAtIndex_Clamped_NoOpWhenSame()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b"), K("c"), K("d") });
        var a = q.Entries[0].EntryId;
        int v = q.Version;
        Assert.True(q.MoveTo(a, 2));
        Assert.Equal(new[] { "b", "c", "a", "d" }, q.Entries.Select(e => e.Key.OptionName));
        Assert.True(q.MoveTo(q.Entries[3].EntryId, -5));
        Assert.Equal(new[] { "d", "b", "c", "a" }, q.Entries.Select(e => e.Key.OptionName));
        Assert.True(q.MoveTo(q.Entries[0].EntryId, 99));
        Assert.Equal(new[] { "b", "c", "a", "d" }, q.Entries.Select(e => e.Key.OptionName));
        int v2 = q.Version;
        Assert.False(q.MoveTo(q.Entries[1].EntryId, 1));
        Assert.Equal(v2, q.Version);
        Assert.True(v2 > v);
        Assert.False(q.MoveTo(Guid.NewGuid(), 0));
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19][EDGE-playback-plugin-112]
    public void SortBy_NameKeyLength_Stable_IdsKept_MissingLast()
    {
        var q = new QueueModel();
        q.Add(new[] { K("Beta [8A Am] (00:04:00)"), K("alpha [1B B] (00:02:00)"), K("Gamma"), K("alpha [1B B] (00:02:00)") });
        var ids = q.Entries.Select(e => e.EntryId).ToList();
        Assert.True(q.SortBy(SongSort.Name, false));
        Assert.Equal(new[] { ids[1], ids[3], ids[0], ids[2] }, q.Entries.Select(e => e.EntryId)); // stable for the duplicate
        Assert.True(q.SortBy(SongSort.Length, true));
        Assert.Equal(new[] { ids[0], ids[1], ids[3], ids[2] }, q.Entries.Select(e => e.EntryId)); // no length: last
        Assert.True(q.SortBy(SongSort.Key, false));
        Assert.Equal(ids[2], q.Entries[^1].EntryId);
        int v = q.Version;
        Assert.False(q.SortBy(SongSort.Key, false));   // already in that order
        Assert.Equal(v, q.Version);
    }

    [Fact] // [AC-playback-plugin-27][EDGE-playback-plugin-135][EDGE-playback-plugin-58]
    public void InsertAfter_AnchorOrTop_BlockInOrder_CapRefused()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b") });
        var a = q.Entries[0].EntryId;
        int v = q.Version;
        Assert.Null(q.InsertAfter(a, new[] { K("x"), K("y") }));
        Assert.Equal(new[] { "a", "x", "y", "b" }, q.Entries.Select(e => e.Key.OptionName));
        Assert.Equal(v + 1, q.Version);
        Assert.Null(q.InsertAfter(null, new[] { K("top") }));
        Assert.Null(q.InsertAfter(Guid.NewGuid(), new[] { K("gone") }));   // unknown anchor: top too
        Assert.Equal(new[] { "gone", "top", "a", "x", "y", "b" }, q.Entries.Select(e => e.Key.OptionName));
        v = q.Version;
        Assert.Null(q.InsertAfter(a, Array.Empty<SongKey>()));
        Assert.Equal(v, q.Version);
        var full = Enumerable.Repeat(K("f"), QueueModel.MaxEntries - q.Entries.Count).ToList();
        Assert.Null(q.InsertAfter(a, full));
        Assert.NotNull(q.InsertAfter(a, new[] { K("over") }));   // refused whole
        Assert.Equal(QueueModel.MaxEntries, q.Entries.Count);
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19][EDGE-playback-plugin-10][EDGE-playback-plugin-112]
    public void SortBy_Bpm_MissingLast_BothDirections()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a (128 BPM)"), K("b"), K("c (90 BPM)") });
        Assert.True(q.SortBy(SongSort.Bpm, false));
        Assert.Equal(new[] { "c (90 BPM)", "a (128 BPM)", "b" }, q.Entries.Select(e => e.Key.OptionName));
        Assert.True(q.SortBy(SongSort.Bpm, true));
        Assert.Equal(new[] { "a (128 BPM)", "c (90 BPM)", "b" }, q.Entries.Select(e => e.Key.OptionName));
    }

    [Fact] // [AC-playback-plugin-4][EDGE-playback-plugin-8]
    public void RemainingTime_SumsKnown_CountsUnknown()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b"), K("c") });
        var lengths = new Dictionary<string, TimeSpan?> { ["a"] = TimeSpan.FromMinutes(3), ["b"] = null, ["c"] = TimeSpan.FromMinutes(2) };
        var (known, unknown) = q.RemainingTime(k => lengths[k.OptionName], q.Entries[0].EntryId, 2f);
        Assert.Equal(new TimeSpan(0, 5, 4), known);   // two delays between three songs, the one with no length included
        Assert.Equal(1, unknown);
        Assert.Equal(TimeSpan.FromMinutes(2), q.RemainingTime(k => lengths[k.OptionName], q.Entries[2].EntryId, 2f).Known);   // no delay after the last song
        Assert.Equal(TimeSpan.FromMinutes(5), q.RemainingTime(k => lengths[k.OptionName], null, 0f).Known);
    }

    [Fact] // [AC-playback-plugin-4][EDGE-playback-plugin-21]
    public void RemovePlaying_Refused()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a") });
        var id = q.Entries[0].EntryId;
        Assert.False(q.Remove(id, playing: id));
        Assert.Single(q.Entries);
    }

    [Fact] // [AC-playback-plugin-4][EDGE-playback-plugin-21]
    public void MovePlaying_PointerFollows()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(new PlaybackCommand.Play(ids[0]));
        r.Wait(3);
        r.Queue.Move(ids[0], +1);
        r.Queue.Move(ids[0], +1); // b, c, a
        r.Frame(new PlaybackCommand.Previous());
        Assert.Equal(ids[2], r.Engine.CurrentEntryId);
    }

    [Fact] // [EDGE-playback-plugin-28]
    public void ClearWhilePlaying_KeepsPlayingOnly()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b"), K("c") });
        var keep = q.Entries[1].EntryId;
        q.Clear(keep);
        Assert.Equal(keep, Assert.Single(q.Entries).EntryId);
        q.Clear(null);
        Assert.Empty(q.Entries);
    }

    [Fact] // [EDGE-playback-plugin-58]
    public void AddPastCap_Refused_NothingDropped()
    {
        var q = new QueueModel();
        Assert.Null(q.Add(Enumerable.Range(0, QueueModel.MaxEntries).Select(i => K("s" + i))));
        Assert.NotNull(q.Add(new[] { K("one more") }));
        Assert.Equal(QueueModel.MaxEntries, q.Count);
    }

    [Fact] // [AC-playback-plugin-9][EDGE-playback-plugin-12][EDGE-playback-plugin-13]
    public void Revalidate_FlagsStaleAndUnplayable_RenamesByBaseName()
    {
        var lib = SongLibraryTests.Lib(Mod("M", G("M", "P", OffOpt(), S("Song A (120 BPM) (00:03:00)"), S("dup"), S("dup"))));
        var q = new QueueModel();
        q.Add(new[] { K("Song A"), K("gone"), K("dup") });
        int v = q.Version;
        Assert.True(q.Revalidate(lib));
        Assert.True(q.Version > v);
        Assert.Equal("Song A (120 BPM) (00:03:00)", q.Entries[0].Key.OptionName);
        Assert.Equal(EntryStatus.Ok, q.Entries[0].Status);
        Assert.Equal(EntryStatus.Stale, q.Entries[1].Status);
        Assert.Equal(EntryStatus.Ok, q.Entries[2].Status); // the key resolves to the first, playable copy
    }

    [Fact] // [EDGE-playback-plugin-16]
    public void Revalidate_NotLoadedIsUnplayable()
    {
        var lib = SongLibraryTests.Lib(Mod("M", G("M", "P", OffOpt(), S("x")))).WithLoadedState(_ => new Dictionary<string, (string[], int)>());
        var q = new QueueModel();
        q.Add(new[] { K("x") });
        q.Revalidate(lib);
        Assert.Equal(EntryStatus.Unplayable, q.Entries[0].Status);
        Assert.Equal(Messages.NotLoaded, q.Entries[0].Reason);
    }

    [Fact] // [AC-playback-plugin-10]
    public void ToData_RoundTrips()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b") });
        var keys = QueueModel.KeysOf(q.ToData());
        Assert.Equal(q.Entries.Select(e => e.Key), keys);
    }

    [Fact] // [AC-columns-names-drag-4]
    public void InsertBefore_Positions_BlockInOrder()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b") });
        var (a, b) = (q.Entries[0].EntryId, q.Entries[1].EntryId);
        int v = q.Version;
        Assert.Null(q.InsertBefore(a, new[] { K("x"), K("y") }));
        Assert.Equal(v + 1, q.Version);
        Assert.Null(q.InsertBefore(b, new[] { K("m") }));
        Assert.Null(q.InsertBefore(null, new[] { K("end") }));
        Assert.Equal(new[] { "x", "y", "a", "m", "b", "end" }, q.Entries.Select(e => e.Key.OptionName));
        v = q.Version;
        Assert.Null(q.InsertBefore(a, System.Array.Empty<SongKey>()));
        Assert.Equal(v, q.Version);
    }

    [Fact] // [AC-columns-names-drag-9][EDGE-columns-names-drag-6]
    public void InsertBefore_CapRefusedWhole()
    {
        var q = new QueueModel();
        q.Add(Enumerable.Range(0, QueueModel.MaxEntries - 1).Select(i => K("s" + i)));
        int v = q.Version;
        Assert.Equal($"The queue holds at most {QueueModel.MaxEntries} songs.", q.InsertBefore(null, new[] { K("x"), K("y") }));
        Assert.Equal(QueueModel.MaxEntries - 1, q.Count);
        Assert.Equal(v, q.Version);
        Assert.Null(q.InsertBefore(null, new[] { K("last") }));   // exactly at the cap is fine
        Assert.Equal(QueueModel.MaxEntries, q.Count);
    }

    [Fact] // [EDGE-columns-names-drag-9]
    public void InsertBefore_UnknownId_AppendsAtEnd()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a") });
        Assert.Null(q.InsertBefore(System.Guid.NewGuid(), new[] { K("x") }));
        Assert.Equal(new[] { "a", "x" }, q.Entries.Select(e => e.Key.OptionName));
    }

    [Fact] // [EDGE-columns-names-drag-21]
    public void InsertBefore_SameKeyTwice_DistinctEntryIds()
    {
        var q = new QueueModel();
        q.InsertBefore(null, new[] { K("a") });
        q.InsertBefore(null, new[] { K("a") });
        Assert.NotEqual(q.Entries[0].EntryId, q.Entries[1].EntryId);
    }
}
