using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

public class ContextMenuTests
{
    private static readonly string[] Names =
    {
        "A - x (120 BPM) [8B C]", "B - x (110 BPM) [7B F]", "C - x (130 BPM) [8A Am]", "D - x (131 BPM) [8B C]",
        "E - x (125 BPM) [3A]", "F - x [9B G]", "G - x (115 BPM)", "H - x (5 BPM) [1A]", "I - x (995 BPM) [12A]", "K - x (100 BPM) [12B]",
    };

    private static SongLibrary Library() =>
        Lib(Mod("M", G("M", "P1", new[] { OffOpt() }.Concat(Names.Take(5).Select(n => S(n))).ToArray()),
                     G("M", "P2", new[] { OffOpt() }.Concat(Names.Skip(5).Select(n => S(n))).ToArray())));

    private static IEnumerable<string> Shown(LibraryViewModel vm, SongLibrary lib) => vm.Rows(lib).Select(s => s.Parsed.Primary);

    private static QueueRow Row(bool current = false, int? bpm = null, string? code = null) =>
        new(Guid.NewGuid(), new SongKey("M", "P1", "x"), "x", "", "x", null, code, EntryStatus.Ok, null, current, false, bpm);

    private static ControllerSnapshot Snap(params QueueRow[] rows) => ControllerSnapshot.Initial with { Queue = rows };

    // ---------------------------------------------------------------- queue menu

    [Fact] // [AC-playback-plugin-24][EDGE-playback-plugin-133]
    public void QueueMenu_OpenRecordsTarget_IgnoredWhileDragging()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var a = Row();
        vm.OpenMenu(a.EntryId);
        Assert.Equal(a.EntryId, vm.MenuEntry);
        Assert.True(vm.TakeMenuRequest());
        Assert.False(vm.TakeMenuRequest());   // one OpenPopup per click
        vm.CloseMenu();
        vm.BeginDrag(a.EntryId);
        vm.OpenMenu(a.EntryId);
        Assert.Null(vm.MenuEntry);
        Assert.False(vm.TakeMenuRequest());
    }

    [Fact] // [AC-playback-plugin-24]
    public void QueueMenu_Delete_NonPlayingRow_PostsRemoveForThatEntry()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var row = Row();
        Assert.Null(QueueViewModel.RemoveBlockedReason(row));
        vm.Remove(row);
        Assert.Equal(new EditCommand[] { new Edit.RemoveEntry(row.EntryId) }, edits);
    }

    [Fact] // [AC-playback-plugin-24][EDGE-playback-plugin-129][EDGE-playback-plugin-21]
    public void QueueMenu_Delete_PlayingRow_DisabledWithReason_PostsNothing()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var playing = Row(current: true);
        Assert.Equal("The playing song can't be removed. Use Next or Stop.", QueueViewModel.RemoveBlockedReason(playing));
        vm.Remove(playing);
        Assert.Empty(edits);
    }

    [Fact] // [EDGE-playback-plugin-129]
    public void QueueMenu_RowBecomesCurrentWhileOpen_ReasonFromLiveRow_TargetGoneGivesNull()
    {
        var row = Row();
        var vm = new QueueViewModel(_ => { }, _ => { });
        vm.OpenMenu(row.EntryId);
        Assert.Null(QueueViewModel.RemoveBlockedReason(QueueViewModel.MenuRow(Snap(row), vm.MenuEntry)!));
        var nowPlaying = row with { IsCurrent = true };
        Assert.NotNull(QueueViewModel.RemoveBlockedReason(QueueViewModel.MenuRow(Snap(nowPlaying), vm.MenuEntry)!));
        Assert.Null(QueueViewModel.MenuRow(Snap(Row()), vm.MenuEntry));
        Assert.Null(QueueViewModel.MenuRow(Snap(row), null));
    }

    [Fact] // [EDGE-playback-plugin-129][EDGE-playback-plugin-20]
    public void Controller_DeleteDuplicate_RemovesOnlyThatEntry_UnknownIdIgnored_PlayingRefusedWithMessage()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "a (00:01:00)");
        r.Update();
        var second = r.Snap.Queue[2].EntryId;
        r.Controller.Post(new Edit.RemoveEntry(second));
        r.Controller.Post(new Edit.RemoveEntry(Guid.NewGuid()));
        r.Update();
        Assert.Equal(new[] { "a (00:01:00)", "b (00:01:00)" }, r.Snap.Queue.Select(q => q.Key.OptionName));
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Edit.RemoveEntry(r.Snap.Queue[0].EntryId));
        r.Update();
        Assert.Equal(2, r.Snap.Queue.Count);
        Assert.Equal(Messages.PlayingCantBeRemoved, r.Snap.EditMessage);
    }

    [Fact] // [AC-playback-plugin-25]
    public void FilterCompatible_BpmAndKey_SetsRangeAndKey_ShowsExactlyCompatible()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.FilterCompatible(SongLibrary.Empty, 120, "8B", null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal((110, 130), (vm.BpmMin, vm.BpmMax));
        Assert.Equal(new[] { "8B" }, vm.Keys);
        Assert.True(vm.Compatible);
        Assert.Equal(new[] { "7B", "8A", "8B", "9B" }, vm.CompatibleKeys.OrderBy(k => k));
        Assert.Equal(new[] { "A", "B", "C" }, Shown(vm, lib).OrderBy(n => n));
    }

    [Fact] // [AC-playback-plugin-25][EDGE-playback-plugin-131]
    public void FilterCompatible_LeavesNameArtistPlaylistSortSelectionFolders()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.SetName("A");
        vm.SetArtist("x");
        vm.SetGroup("P1");
        vm.SetSort(SongSort.Bpm, true);
        vm.ToggleSelected(lib.Songs[0].Key, false);
        vm.ToggleFolder("M/P2");
        vm.FilterCompatible(SongLibrary.Empty, 120, "8B", null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal(("A", "x", "P1"), (vm.Name, vm.Artist, vm.Group));
        Assert.Equal((SongSort.Bpm, true), (vm.Sort, vm.Descending));
        Assert.Single(vm.Selected);
        Assert.Equal(new[] { "A" }, Shown(vm, lib));
    }

    [Fact] // [AC-playback-plugin-25][EDGE-playback-plugin-131][AC-cue-issues-23]
    public void FilterCompatible_UnknownPart_ClearsItsFilter()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.ToggleKey("3A");
        vm.FilterCompatible(SongLibrary.Empty, 120, null, null, Configuration.DefaultCompatibleEnergyRange);   // BPM only: the key filter would hide this song
        Assert.Equal((110, 130), (vm.BpmMin, vm.BpmMax));
        Assert.Empty(vm.Keys);
        Assert.False(vm.Compatible);
        vm.SetBpm(50, 60);
        vm.FilterCompatible(SongLibrary.Empty, null, "9B", null, Configuration.DefaultCompatibleEnergyRange);  // key only: so would the BPM range
        Assert.Equal((0, 0), (vm.BpmMin, vm.BpmMax));
        Assert.Equal(new[] { "9B" }, vm.Keys);
        Assert.True(vm.Compatible);
    }

    [Fact] // [AC-playback-plugin-25]
    public void FilterCompatible_NeitherKnown_DisabledWithReason_NoChange()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.SetBpm(50, 60);
        Assert.Equal(Messages.NoBpmKeyOrEnergy, LibraryViewModel.CompatibleBlockedReason(null, null, null));
        Assert.Equal(Messages.NoBpmKeyOrEnergy, LibraryViewModel.CompatibleBlockedReason(null, "13C", null));
        var before = vm.Filter;
        vm.FilterCompatible(SongLibrary.Empty, null, null, null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal((50, 60), (vm.BpmMin, vm.BpmMax));
        Assert.Empty(vm.Keys);
        Assert.Equal(before.Compatible, vm.Compatible);
    }

    [Fact] // [AC-playback-plugin-25]
    public void CompatibleHint_SaysWhatChangesAndWhatStays()
    {
        Assert.Equal("Sets BPM to 110-130 and keys to 8B plus compatible keys. This song has no energy, so the energy range is cleared. Songs with no BPM or key are hidden. Name and artist stay.", LibraryViewModel.CompatibleHint(120, "8B", null, Configuration.DefaultCompatibleEnergyRange));
        Assert.Equal("Sets BPM to 110-130. This song has no key, so the key filter is cleared. This song has no energy, so the energy range is cleared. Songs with no BPM are hidden. Name and artist stay.", LibraryViewModel.CompatibleHint(120, null, null, Configuration.DefaultCompatibleEnergyRange));
        Assert.Equal("Sets keys to 8B plus compatible keys. This song has no BPM, so the BPM range is cleared. This song has no energy, so the energy range is cleared. Songs with no key are hidden. Name and artist stay.", LibraryViewModel.CompatibleHint(null, "8B", null, Configuration.DefaultCompatibleEnergyRange));
        Assert.Null(LibraryViewModel.CompatibleHint(null, null, null, Configuration.DefaultCompatibleEnergyRange));
    }

    [Fact] // [EDGE-playback-plugin-130]
    public void FilterCompatible_BpmEdges_ClampedTo0And999()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(SongLibrary.Empty, 5, null, null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal((0, 15), (vm.BpmMin, vm.BpmMax));
        vm.FilterCompatible(SongLibrary.Empty, 995, null, null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal((985, 999), (vm.BpmMin, vm.BpmMax));
        Assert.Equal("Sets BPM to 0-15. This song has no key, so the key filter is cleared. This song has no energy, so the energy range is cleared. Songs with no BPM are hidden. Name and artist stay.", LibraryViewModel.CompatibleHint(5, null, null, Configuration.DefaultCompatibleEnergyRange));
    }

    [Fact] // [EDGE-playback-plugin-131]
    public void FilterCompatible_ReplacesOldKeysToggleAndBpm()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.ToggleKey("1A");
        vm.ToggleKey("5B");
        vm.SetBpm(10, 20);
        vm.FilterCompatible(SongLibrary.Empty, 100, "12B", null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal(new[] { "12B" }, vm.Keys);
        Assert.Equal((90, 110), (vm.BpmMin, vm.BpmMax));
        Assert.True(vm.Compatible);
    }

    [Fact] // [EDGE-playback-plugin-132]
    public void FilterCompatible_RingWraps_BadCodeIsNoKey()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(SongLibrary.Empty, null, "12B", null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal(new[] { "11B", "12A", "12B", "1B" }, vm.CompatibleKeys.OrderBy(k => k));
        Assert.Null(LibraryViewModel.CompatibleHint(null, "0A", null, Configuration.DefaultCompatibleEnergyRange));
        vm.FilterCompatible(SongLibrary.Empty, 80, "Am", null, Configuration.DefaultCompatibleEnergyRange);   // not a Camelot code: counts as no key
        Assert.Empty(vm.Keys);
        Assert.Equal((70, 90), (vm.BpmMin, vm.BpmMax));
    }

    [Fact] // [EDGE-playback-plugin-132]
    public void QueueRow_BpmAndCode_FromLibrary_OrStoredNameWhenStale()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "Gone - x (120 BPM) [8B C] (00:02:00)");
        r.Update();
        Assert.Null(r.Snap.Queue[0].Bpm);
        Assert.Equal(120, r.Snap.Queue[1].Bpm);   // not in the library: parsed from the stored name
        Assert.Equal("8B", r.Snap.Queue[1].Code);
    }

    [Fact] // [EDGE-playback-plugin-133][EDGE-playback-plugin-54]
    public void QueueMenu_WorksWithTransportDisabled()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var row = Row(bpm: 120, code: "8B");
        var s = Snap(row) with { Status = PenumbraStatus.Missing };
        Assert.False(s.TransportEnabled);
        vm.OpenMenu(row.EntryId);
        Assert.Same(row, QueueViewModel.MenuRow(s, vm.MenuEntry));
        Assert.Null(LibraryViewModel.CompatibleBlockedReason(row.Bpm, row.Code, null));
    }

    [Fact] // [EDGE-playback-plugin-133]
    public void FilterCompatible_BeforeLibraryLoads_AppliesLater()
    {
        var vm = new LibraryViewModel(_ => { });
        Assert.Empty(vm.Rows(SongLibrary.Empty));
        vm.FilterCompatible(SongLibrary.Empty, 120, "8B", null, Configuration.DefaultCompatibleEnergyRange);
        Assert.Equal(new[] { "A", "B", "C" }, Shown(vm, Library()).OrderBy(n => n));
    }

    [Fact] // [EDGE-playback-plugin-108]
    public void FilterCompatible_OpensMatchingFolders()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        Assert.All(vm.FolderRows(lib), f => Assert.False(f.Open));
        vm.FilterCompatible(SongLibrary.Empty, 120, "8B", null, Configuration.DefaultCompatibleEnergyRange);
        var rows = vm.FolderRows(lib);
        Assert.Equal("P1", rows[0].Label);
        Assert.True(rows[0].Open);
        Assert.DoesNotContain(rows, f => f.IsFolder && f.Label == "P2");   // no match there: hidden
    }

    // ---------------------------------------------------------------- library menu

    private static LibraryRow SongRow(SongLibrary lib, string primary)
    {
        var song = lib.Songs.First(s => s.Parsed.Primary == primary);
        return new LibraryRow(LibraryViewModel.FolderKeyOf(song.Key), song.Parsed.Base, 1, true, song);
    }

    [Fact] // [AC-playback-plugin-26][EDGE-playback-plugin-134]
    public void LibraryMenu_SelectedSong_UsesSelectionInShownOrder_ThenClears()
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        var lib = Library();
        vm.ToggleSelected(SongRow(lib, "C").Song!.Key, true);
        vm.ToggleSelected(SongRow(lib, "A").Song!.Key, true);
        vm.OpenMenu(SongRow(lib, "C"));
        Assert.Equal(new[] { "A", "C" }, vm.MenuKeys(lib).Select(k => SongNameParser.Parse(k.OptionName).Primary));
        vm.QueueAtEnd(lib);
        var add = Assert.IsType<Edit.AddToQueue>(Assert.Single(edits));
        Assert.Equal(2, add.Keys.Count);
        Assert.Empty(vm.Selected);
        Assert.Null(vm.MenuRow);
    }

    [Fact] // [AC-playback-plugin-26][EDGE-playback-plugin-134]
    public void LibraryMenu_UnselectedSong_OnlyThatSong_SelectionKept_RightClickDoesNotSelect()
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        var lib = Library();
        vm.ToggleSelected(SongRow(lib, "A").Song!.Key, false);
        vm.OpenMenu(SongRow(lib, "B"));
        Assert.Equal(new[] { SongRow(lib, "B").Song!.Key }, vm.MenuKeys(lib));
        vm.QueueNext(lib);
        Assert.Equal(new[] { SongRow(lib, "B").Song!.Key }, Assert.IsType<Edit.QueueNext>(Assert.Single(edits)).Keys);
        Assert.Equal(new[] { SongRow(lib, "A").Song!.Key }, vm.Selected);
    }

    [Fact] // [AC-playback-plugin-26][EDGE-playback-plugin-136]
    public void LibraryMenu_FolderRow_UsesFolderShownSongs_InOrder()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.SetBpm(100, 130);
        var folder = vm.FolderRows(lib).First(f => f.Label == "P1");
        vm.OpenMenu(folder);
        Assert.Equal(new[] { "A", "B", "C", "E" }, vm.MenuKeys(lib).Select(k => SongNameParser.Parse(k.OptionName).Primary));
    }

    [Fact] // [AC-playback-plugin-26][EDGE-playback-plugin-134]
    public void LibraryMenu_Labels_ShowCountAboveOne()
    {
        Assert.Equal("Queue next", LibraryViewModel.MenuLabel("Queue next", 1));
        Assert.Equal("Queue at end", LibraryViewModel.MenuLabel("Queue at end", 0));
        Assert.Equal("Queue at end (3 songs)", LibraryViewModel.MenuLabel("Queue at end", 3));
    }

    [Fact] // [EDGE-playback-plugin-136]
    public void LibraryMenu_EmptyKeys_PostsNothing()
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        var lib = Library();
        vm.QueueAtEnd(lib);   // no target
        var folder = vm.FolderRows(lib).First(f => f.Label == "P2");
        vm.OpenMenu(folder);
        vm.SetName("nothing matches this");
        Assert.Empty(vm.MenuKeys(lib));
        vm.QueueNext(lib);
        Assert.Empty(edits);
    }

    [Fact] // [AC-playback-plugin-27]
    public void LibraryMenu_QueueAtEnd_PostsAddToQueue_QueueNext_PostsQueueNext()
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        var lib = Library();
        vm.OpenMenu(SongRow(lib, "A"));
        vm.QueueAtEnd(lib);
        vm.OpenMenu(SongRow(lib, "A"));
        vm.QueueNext(lib);
        Assert.IsType<Edit.AddToQueue>(edits[0]);
        Assert.IsType<Edit.QueueNext>(edits[1]);
    }

    [Fact] // [AC-playback-plugin-27][EDGE-playback-plugin-137]
    public void LibraryRow_DoubleClickAdd_StillAppendsOnlyThatSong()
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        var lib = Library();
        vm.ToggleSelected(SongRow(lib, "B").Song!.Key, false);
        vm.Add(lib, SongRow(lib, "A").Song!.Key);
        Assert.Equal(new[] { SongRow(lib, "A").Song!.Key }, Assert.IsType<Edit.AddToQueue>(Assert.Single(edits)).Keys);
    }

    // ---------------------------------------------------------------- queue next in the controller

    private static string[] Order(ControllerRig r) => r.Snap.Queue.Select(q => q.Key.OptionName).ToArray();
    private static Edit QueueNextOf(params string[] options) => new Edit.QueueNext(options.Select(o => new SongKey("Muzik", "Love", o)).ToList());

    [Fact] // [AC-playback-plugin-27][EDGE-playback-plugin-135]
    public void Controller_QueueNext_WhilePlaying_AfterCurrent_NextPlaysIt()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(QueueNextOf("c (00:01:00)"));
        r.Update();
        Assert.Equal(new[] { "a (00:01:00)", "c (00:01:00)", "b (00:01:00)" }, Order(r));
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal("c (00:01:00)", r.Pen.Selected("Muzik", "Love"));
    }

    [Fact] // [AC-playback-plugin-27][EDGE-playback-plugin-135]
    public void Controller_QueueNext_WhenStopped_AfterLastPlayed_PlayPicksIt_NotDimmed()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        r.Controller.Post(QueueNextOf("c (00:01:00)"));
        r.Update();
        Assert.Equal(new[] { "a (00:01:00)", "c (00:01:00)", "b (00:01:00)" }, Order(r));
        Assert.False(r.Snap.Queue[1].IsPlayed);
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Equal("c (00:01:00)", r.Pen.Selected("Muzik", "Love"));
    }

    [Fact] // [EDGE-playback-plugin-135]
    public void Controller_QueueNext_NothingPlayed_GoesToTop()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(QueueNextOf("c (00:01:00)"));
        r.Update();
        Assert.Equal(new[] { "c (00:01:00)", "a (00:01:00)", "b (00:01:00)" }, Order(r));
    }

    [Fact] // [EDGE-playback-plugin-135]
    public void Controller_QueueNext_Interrupted_AfterCurrent()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Pen.Status = PenumbraStatus.Missing;   // Penumbra goes away mid-song
        r.Wait(6);
        r.Controller.Post(QueueNextOf("c (00:01:00)"));
        r.Update();
        Assert.Equal("c (00:01:00)", Order(r)[1]);
    }

    [Fact] // [EDGE-playback-plugin-135]
    public void Controller_QueueNext_Repeated_NewestFirst()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(QueueNextOf("b (00:01:00)"));
        r.Controller.Post(QueueNextOf("c (00:01:00)"));
        r.Update();
        Assert.Equal(new[] { "a (00:01:00)", "c (00:01:00)", "b (00:01:00)" }, Order(r));
    }

    [Fact] // [EDGE-playback-plugin-136][EDGE-playback-plugin-74]
    public void Controller_QueueNext_PastCap_RefusedWholeWithMessage_SavesThrottled()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add(Enumerable.Repeat("a (00:01:00)", QueueModel.MaxEntries - 1).ToArray());
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        int saves = r.Saves;
        r.Controller.Post(QueueNextOf("b (00:01:00)", "c (00:01:00)"));
        r.Update();
        Assert.Equal(QueueModel.MaxEntries - 1, r.Snap.Queue.Count);
        Assert.Contains("at most", r.Snap.EditMessage);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(saves, r.Saves);   // nothing changed: nothing written
    }
}
