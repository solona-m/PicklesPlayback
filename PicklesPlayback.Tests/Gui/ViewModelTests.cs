using System.Reflection;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests.Gui;

public class QueueStopAndSortTests
{
    [Fact] // [AC-cue-issues-2]
    public void StopButton_OnlyWhileSongLeftOn()
    {
        var s = ControllerSnapshot.Initial;
        ControllerSnapshot With(PlaybackState state, bool leftOn, bool stopping = false) =>
            s with { Playback = s.Playback with { State = state, SongLeftOn = leftOn, Stopping = stopping } };
        Assert.False(QueueViewModel.ShowStop(s));
        Assert.True(QueueViewModel.ShowStop(With(PlaybackState.Idle, true)));
        Assert.True(QueueViewModel.ShowStop(With(PlaybackState.Interrupted, true)));
        Assert.False(QueueViewModel.ShowStop(With(PlaybackState.Idle, false)));
        Assert.False(QueueViewModel.ShowStop(With(PlaybackState.Playing, true)));   // the big button is Stop
    }

    [Fact] // [AC-cue-issues-17]
    public void QueueSort_DirtyAgainSameSpec_NotSent()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        vm.HeaderSort(SongSort.Bpm, false);
        vm.HeaderSort(SongSort.Bpm, false);   // the window came back: the table's specs are dirty, nobody clicked
        Assert.Equal([new EditCommand.SortQueue(SongSort.Bpm, false)], edits);
        vm.HeaderSortCleared();
        vm.HeaderSort(SongSort.Bpm, false);   // a new click after the third one
        Assert.Equal(2, edits.Count);
    }

    [Fact] // [EDGE-cue-issues-20]
    public void QueueSort_DirectionChange_Sent()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        vm.HeaderSort(SongSort.Bpm, false);
        vm.HeaderSort(SongSort.Bpm, true);
        vm.HeaderSort(SongSort.Key, true);
        Assert.Equal([new EditCommand.SortQueue(SongSort.Bpm, false), new EditCommand.SortQueue(SongSort.Bpm, true), new EditCommand.SortQueue(SongSort.Key, true)], edits);
    }
}

public class NowPlayingViewModelTests
{
    private static Song Song(string name) => Lib(Mod("M", G("M", "P", OffOpt(), S(name)))).Songs[0];

    private static PlaybackSnapshot Snap(PlaybackState st, Song? song, TimeSpan elapsed, TimeSpan? len, TimeSpan? redrawIn = null, bool stopping = false,
                                         bool waiting = false, string? msg = null) =>
        new(st, Guid.NewGuid(), null, song, stopping, elapsed, len, redrawIn, waiting, msg, Array.Empty<string>());

    [Fact] // [AC-playback-plugin-12][EDGE-playback-plugin-52]
    public void ElapsedTotalText_And_QuestionMarkForUnknown()
    {
        var vm = new NowPlayingViewModel(Snap(PlaybackState.Playing, Song("A - B (120 BPM) [8B C] (00:03:00)"), TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(3)));
        Assert.Equal("1:30", vm.ElapsedText);
        Assert.Equal("3:00", vm.TotalText);
        Assert.Equal(0.5f, vm.Progress, 3);
        Assert.Equal("A", vm.Title);
        Assert.Equal("8B", vm.KeyCode);
        Assert.Equal(120, vm.Bpm);
        var unknown = new NowPlayingViewModel(Snap(PlaybackState.Playing, Song("No length"), TimeSpan.FromSeconds(5), null));
        Assert.Equal("?:??", unknown.TotalText);
    }

    [Fact] // [AC-playback-plugin-12][EDGE-playback-plugin-8]
    public void Indeterminate_WhenUnknown()
    {
        var vm = new NowPlayingViewModel(Snap(PlaybackState.Playing, Song("No length"), TimeSpan.FromSeconds(5), null));
        Assert.True(vm.Indeterminate);
        Assert.True(vm.ShowBar);
        Assert.Equal(0f, vm.Progress);
    }

    [Fact] // [AC-playback-plugin-12][EDGE-playback-plugin-57]
    public void Switching_ShowsTargetSong_ProgressZero_RedrawCountdown()
    {
        var vm = new NowPlayingViewModel(Snap(PlaybackState.Switching, Song("Next one (00:02:00)"), TimeSpan.Zero, TimeSpan.FromMinutes(2),
                                              redrawIn: TimeSpan.FromSeconds(1.2)));
        Assert.Equal("Next one", vm.Title);
        Assert.Equal(0f, vm.Progress);
        Assert.Equal("Switching, redraw in 2 s", vm.StateText);
        Assert.Equal("2:00", vm.TotalText);
        var waiting = new NowPlayingViewModel(Snap(PlaybackState.Switching, Song("x"), TimeSpan.Zero, null, TimeSpan.Zero, waiting: true));
        Assert.Equal(Messages.WaitingForCharacter, waiting.StateText);
    }

    [Fact] // [AC-playback-plugin-12]
    public void NowPlayingVm_SeekContract()   // [AC-song-seek-1]: was ProgressIsDisplayOnly_NoSeekCommand
    {
        foreach (var prop in typeof(NowPlayingViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            Assert.False(prop.CanWrite && prop.SetMethod!.IsPublic, prop.Name);
        Assert.DoesNotContain(typeof(NowPlayingViewModel).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
                              m => !m.IsSpecialName);
        Assert.Equal(new[] { "PositionAt", "PreviewText" },
                     typeof(NowPlayingViewModel).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => m.Name).OrderBy(n => n));
        Assert.Equal(5, typeof(PlaybackCommand).GetNestedTypes().Length);
    }

    private static PlaybackSnapshot PlayingSnap(TimeSpan? length) => PlaybackSnapshot.Initial with
    {
        State = PlaybackState.Playing, CurrentEntryId = Guid.NewGuid(), Elapsed = TimeSpan.FromSeconds(10), Length = length,
    };

    [Fact] // [AC-song-seek-3][EDGE-song-seek-4][EDGE-song-seek-5]
    public void NowPlayingVm_CanSeek_OnlyPlayingKnownLengthTransportEnabled()
    {
        var min = TimeSpan.FromMinutes(1);
        Assert.True(new NowPlayingViewModel(PlayingSnap(min), transportEnabled: true).CanSeek);
        Assert.False(new NowPlayingViewModel(PlayingSnap(min)).CanSeek);                            // the mini player
        Assert.False(new NowPlayingViewModel(PlayingSnap(min), transportEnabled: false).CanSeek);   // Penumbra or the character not ready
        Assert.False(new NowPlayingViewModel(PlayingSnap(null), transportEnabled: true).CanSeek);   // length unknown
        foreach (var state in new[] { PlaybackState.Idle, PlaybackState.Switching, PlaybackState.Interrupted })
            Assert.False(new NowPlayingViewModel(PlayingSnap(min) with { State = state }, transportEnabled: true).CanSeek, state.ToString());
        Assert.False(new NowPlayingViewModel(PlayingSnap(min) with { State = PlaybackState.Switching, Stopping = true }, true).CanSeek);
    }

    [Fact] // [AC-song-seek-1]
    public void NowPlayingVm_PositionAt_MapsFractionToTime()
    {
        var len = TimeSpan.FromMinutes(3);
        Assert.Equal(TimeSpan.Zero, NowPlayingViewModel.PositionAt(0, len));
        Assert.Equal(TimeSpan.FromSeconds(90), NowPlayingViewModel.PositionAt(0.5f, len));
        Assert.Equal(TimeSpan.FromSeconds(45), NowPlayingViewModel.PositionAt(0.25f, len));
    }

    [Fact] // [EDGE-song-seek-2]
    public void NowPlayingVm_PositionAt_ClampsToLengthMinusOne()
    {
        var len = TimeSpan.FromMinutes(3);
        Assert.Equal(TimeSpan.FromSeconds(179), NowPlayingViewModel.PositionAt(1, len));
        Assert.Equal(TimeSpan.FromSeconds(179), NowPlayingViewModel.PositionAt(7, len));
        Assert.Equal(TimeSpan.Zero, NowPlayingViewModel.PositionAt(-1, len));
        Assert.Equal(TimeSpan.Zero, NowPlayingViewModel.PositionAt(float.NaN, len));
        Assert.Equal(TimeSpan.Zero, NowPlayingViewModel.PositionAt(0.9f, TimeSpan.FromSeconds(0.5)));
        Assert.Equal(TimeSpan.Zero, NowPlayingViewModel.PositionAt(0.5f, TimeSpan.Zero));
    }

    [Fact] // [AC-song-seek-2]
    public void NowPlayingVm_PreviewText_FollowsFraction()
    {
        var len = TimeSpan.FromMinutes(3);
        Assert.Equal("0:00", NowPlayingViewModel.PreviewText(0, len));
        Assert.Equal("1:30", NowPlayingViewModel.PreviewText(0.5f, len));
        Assert.Equal("2:59", NowPlayingViewModel.PreviewText(1, len));
    }

    [Fact] // [AC-playback-plugin-12][EDGE-playback-plugin-139]
    public void Idle_And_Interrupted()
    {
        var idle = new NowPlayingViewModel(PlaybackSnapshot.Initial);
        Assert.Equal("", idle.Title);       // no "Nothing playing"
        Assert.Equal("", idle.StateText);   // no "Stopped"
        Assert.Equal("Penumbra is gone", new NowPlayingViewModel(PlaybackSnapshot.Initial with { Message = "Penumbra is gone" }).StateText);
        var i = new NowPlayingViewModel(Snap(PlaybackState.Interrupted, Song("x"), TimeSpan.FromSeconds(3), null, msg: Messages.ZoneChange));
        Assert.Equal(Messages.ZoneChange, i.StateText);
        Assert.False(i.ShowBar);
    }
}

public class LibraryViewModelTests
{
    private static SongLibrary Library() => Lib(Mod("M",
        G("M", "Love", OffOpt(), S("Alpha - Ann (120 BPM) [8B C] (00:03:00)"), S("Beta - Bob (128 BPM) [9B G] (00:04:00)"), S("dup"), S("dup")),
        G("M", "Party", OffOpt(), S("Gamma - Ann (100 BPM) [1A G#m] (00:02:00)"))));

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-72]
    public void NotLoadedHint_CachedPerLibraryInstance()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("a (00:01:00)"), S("b (00:01:00)"))));
        var notLoaded = lib.WithLoadedState(_ => new Dictionary<string, (string[], int)> { ["P"] = (new[] { "Off", "a (00:01:00)" }, 0) });
        string? first = vm.CachedNotLoadedHint(notLoaded);
        Assert.NotNull(first);
        Assert.Same(first, vm.CachedNotLoadedHint(notLoaded));   // same instance: not recounted
        Assert.Null(vm.CachedNotLoadedHint(lib));
    }

    [Fact] // [AC-playback-plugin-2]
    public void NotLoadedHint_CountsSongs_NullWhenAllLoaded()
    {
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("a (00:01:00)"), S("b (00:01:00)"), S("c (00:01:00)"), S("d (00:01:00)"))));
        IReadOnlyDictionary<string, (string[] Options, int Type)> Loaded(params string[] names) =>
            new Dictionary<string, (string[], int)> { ["P"] = (names.Prepend("Off").ToArray(), 0) };
        string tail = " loaded in Penumbra yet. Reload the mod in Penumbra (or turn on the editor's auto-reload).";
        Assert.Equal("1 song isn't" + tail,
                     LibraryViewModel.NotLoadedHint(lib.WithLoadedState(_ => Loaded("a (00:01:00)", "b (00:01:00)", "c (00:01:00)"))));
        Assert.Equal("3 songs aren't" + tail, LibraryViewModel.NotLoadedHint(lib.WithLoadedState(_ => Loaded("a (00:01:00)"))));
        Assert.Null(LibraryViewModel.NotLoadedHint(lib));
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-18]
    public void FolderRows_OnePerGroup_ClosedByDefault_ToggleOpens()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        var rows = vm.FolderRows(lib);
        Assert.Equal(new[] { "Love", "Party" }, rows.Select(r => r.Label));
        Assert.All(rows, r => Assert.True(r.IsFolder && !r.Open));
        Assert.Equal(new[] { 4, 1 }, rows.Select(r => r.Count));
        vm.ToggleFolder("M/Love");
        rows = vm.FolderRows(lib);
        Assert.Equal(6, rows.Count); // Love's folder, its 4 songs, then Party's folder
        Assert.True(rows[0].Open);
        Assert.All(rows.Skip(1).Take(4), r => Assert.Equal("M/Love", r.FolderKey));
        Assert.Same(rows, vm.FolderRows(lib)); // cached until something changes
    }

    [Fact] // [AC-playback-plugin-3][AC-playback-plugin-18]
    public void FolderRows_FilterOpensMatchingFolders_HidesEmptyOnes_AddFolderAddsShown()
    {
        var posted = new List<EditCommand>();
        var vm = new LibraryViewModel(posted.Add);
        var lib = Library();
        vm.SetArtist("Ann");
        var rows = vm.FolderRows(lib);
        Assert.Equal(new[] { "Love", "Alpha - Ann", "Party", "Gamma - Ann" }, rows.Select(r => r.Label));
        Assert.True(rows[0].Open && rows[2].Open);
        vm.SetName("Gamma");
        Assert.Equal(new[] { "Party", "Gamma - Ann" }, vm.FolderRows(lib).Select(r => r.Label)); // Love has no match: hidden
        vm.AddFolder(lib, "M/Party");
        var add = Assert.IsType<EditCommand.AddToQueue>(Assert.Single(posted));
        Assert.Equal(new[] { "Gamma - Ann (100 BPM) [1A G#m] (00:02:00)" }, add.Keys.Select(k => k.OptionName));
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-18][EDGE-playback-plugin-109]
    public void FolderRows_SeveralMods_LabelNamesTheMod()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Lib(Mod("A", G("A", "Love", OffOpt(), S("x (00:01:00)"))), Mod("B", G("B", "Love", OffOpt(), S("y (00:01:00)"))));
        Assert.Equal(new[] { "Love  ·  A name", "Love  ·  B name" }, vm.FolderRows(lib).Select(r => r.Label));
    }

    [Fact] // [EDGE-playback-plugin-33]
    public void FilterRecomputedOnlyOnChange()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.Rows(lib); vm.Rows(lib); vm.Rows(lib);
        Assert.Equal(1, vm.Recomputes);
        vm.SetName("al");
        vm.Rows(lib); vm.Rows(lib);
        Assert.Equal(2, vm.Recomputes);
        vm.SetName("al");
        vm.Rows(lib);
        Assert.Equal(2, vm.Recomputes);
        vm.Rows(Library());
        Assert.Equal(3, vm.Recomputes);
    }

    [Fact] // [AC-playback-plugin-3]
    public void Filters_NameArtistBpmKeyGroup()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.SetArtist("ann");
        Assert.Equal(new[] { "Alpha", "Gamma" }, vm.Rows(lib).Select(s => s.Parsed.Primary));
        vm.SetBpm(110, 0);
        Assert.Equal(new[] { "Alpha" }, vm.Rows(lib).Select(s => s.Parsed.Primary));
        vm.ClearFilters();
        vm.ToggleKey("8B");
        Assert.Equal(new[] { "Alpha" }, vm.Rows(lib).Select(s => s.Parsed.Primary));
        vm.SetCompatible(true);
        Assert.Equal(new[] { "Alpha", "Beta" }, vm.Rows(lib).Select(s => s.Parsed.Primary));
        vm.ClearFilters();
        vm.SetGroup("Party");
        Assert.Equal(new[] { "Gamma" }, vm.Rows(lib).Select(s => s.Parsed.Primary));
    }

    [Fact] // [AC-playback-plugin-4]
    public void AddSelected_InShownOrder_ThenClears()
    {
        var posted = new List<EditCommand>();
        var vm = new LibraryViewModel(posted.Add);
        var lib = Library();
        var rows = vm.Rows(lib);
        vm.ToggleSelected(rows[1].Key, additive: true);
        vm.ToggleSelected(rows[0].Key, additive: true);
        vm.AddSelected(lib);
        var add = Assert.IsType<EditCommand.AddToQueue>(Assert.Single(posted));
        Assert.Equal(new[] { rows[0].Key, rows[1].Key }, add.Keys);
        Assert.Empty(vm.Selected);
        vm.AddAllShown(lib);
        Assert.Equal(rows.Count, ((EditCommand.AddToQueue)posted[1]).Keys.Count);
    }

    [Fact]
    public void ClickWithoutModifier_SelectsOnlyThat_SecondClickClears()
    {
        var vm = new LibraryViewModel(_ => { });
        var rows = vm.Rows(Library());
        vm.ToggleSelected(rows[0].Key, true);
        vm.ToggleSelected(rows[1].Key, false);
        Assert.Equal(new[] { rows[1].Key }, vm.Selected);
        vm.ToggleSelected(rows[1].Key, false);
        Assert.Empty(vm.Selected);
    }

    [Fact] // [AC-playback-plugin-9][EDGE-playback-plugin-43]
    public void DuplicateRow_ShowsReason()
    {
        var lib = Library();
        var dups = lib.Songs.Where(s => s.Key.OptionName == "dup").ToList();
        Assert.Null(LibraryViewModel.Reason(dups[0]));
        Assert.Equal(Messages.DuplicateName, LibraryViewModel.Reason(dups[1]));
    }
}

public class QueueViewModelTests
{
    [Fact] // [AC-penumbra-change-log-1]
    public void ViewModel_TransportCommandsAreWindowSourced()
    {
        var posted = new List<PlaybackCommand>();
        var vm = new QueueViewModel(_ => { }, posted.Add);
        var s = ControllerSnapshot.Initial with { Queue = new[] { Row() }, Status = PenumbraStatus.Available, Collection = CollectionState.Ok };
        Assert.True(s.TransportEnabled);
        vm.Play(s);
        vm.Play(s, s.Queue[0].EntryId);
        vm.Next(s);
        vm.Previous(s);
        vm.Stop();
        Assert.Equal(5, posted.Count);
        Assert.All(posted, c => Assert.Equal(CommandSource.Window, c.Source));
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19][EDGE-playback-plugin-110]
    public void DragAndDrop_OneMoveToTarget_SameRowOrNoTargetPostsNothing()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var rows = new[] { Row(), Row(), Row() };
        var s = ControllerSnapshot.Initial with { Queue = rows };
        vm.BeginDrag(rows[0].EntryId);
        vm.HoverDrop(1);
        vm.HoverDrop(2);
        vm.BeginDrag(rows[1].EntryId); // already dragging: ignored
        vm.EndDrag(s);
        Assert.Equal(new EditCommand[] { new EditCommand.MoveEntryTo(rows[0].EntryId, 2) }, edits);
        Assert.Null(vm.Dragging);
        vm.BeginDrag(rows[1].EntryId);
        vm.HoverDrop(1);
        vm.EndDrag(s);                 // dropped where it was
        vm.BeginDrag(rows[2].EntryId);
        vm.EndDrag(s);                 // never over a row
        vm.HoverDrop(0);               // not dragging
        Assert.Single(edits);
        Assert.Null(vm.DropIndex);
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19]
    public void ClearButton_SecondClickWithinWindowClears_OtherwiseRearms()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var t = TimeSpan.FromSeconds(100);
        vm.ClearClicked(t);
        Assert.True(vm.ClearArmed(t + TimeSpan.FromSeconds(1)));
        Assert.Empty(edits);
        vm.ClearClicked(t + TimeSpan.FromSeconds(2));
        Assert.Equal(new EditCommand[] { new EditCommand.ClearQueue() }, edits);
        Assert.False(vm.ClearArmed(t + TimeSpan.FromSeconds(2)));
        vm.ClearClicked(t + TimeSpan.FromSeconds(10));
        vm.ClearClicked(t + TimeSpan.FromSeconds(10) + QueueViewModel.ClearConfirmWindow);   // too late: arms again
        Assert.Single(edits);
        Assert.True(vm.ClearArmed(t + TimeSpan.FromSeconds(15)));
    }

    [Fact] // [AC-playback-plugin-1][AC-playback-plugin-5][AC-playback-plugin-7][AC-playback-plugin-11][AC-playback-plugin-28][EDGE-playback-plugin-54][EDGE-playback-plugin-142]
    public void CenterButton_PlaysWhenIdle_StopsWhileActive_StopAllowedWithoutTransport()
    {
        var plays = new List<PlaybackCommand>();
        var vm = new QueueViewModel(_ => { }, plays.Add);
        Assert.Equal((CenterAction.Play, true), QueueViewModel.Center(Snap()));
        vm.PressCenter(Snap());
        Assert.IsType<PlaybackCommand.Play>(Assert.Single(plays));
        Assert.Equal((CenterAction.Play, false), QueueViewModel.Center(Snap(pen: PenumbraStatus.Missing)));
        vm.PressCenter(Snap(pen: PenumbraStatus.Missing));
        Assert.Single(plays);
        var playing = Snap(PlaybackState.Playing, pen: PenumbraStatus.Missing);
        Assert.Equal((CenterAction.Stop, true), QueueViewModel.Center(playing));
        vm.PressCenter(playing);
        Assert.IsType<PlaybackCommand.Stop>(plays[^1]);
    }

    [Fact] // [AC-playback-plugin-28][EDGE-playback-plugin-142][EDGE-playback-plugin-117]
    public void CenterButton_StoppingOrInterrupted_ShowsPlay_SwitchingShowsStop()
    {
        var plays = new List<PlaybackCommand>();
        var vm = new QueueViewModel(_ => { }, plays.Add);
        var switching = Snap(PlaybackState.Switching, col: CollectionState.NoCollection);
        Assert.Equal((CenterAction.Stop, true), QueueViewModel.Center(switching));
        vm.PressCenter(switching);
        Assert.IsType<PlaybackCommand.Stop>(Assert.Single(plays));
        var stopping = Snap(PlaybackState.Switching) with { Playback = PlaybackSnapshot.Initial with { State = PlaybackState.Switching, Stopping = true } };
        Assert.Equal((CenterAction.Play, true), QueueViewModel.Center(stopping));
        var stoppingNoPen = stopping with { Status = PenumbraStatus.Missing };
        Assert.Equal((CenterAction.Play, false), QueueViewModel.Center(stoppingNoPen));
        vm.PressCenter(stoppingNoPen);
        Assert.Single(plays);
        Assert.Equal((CenterAction.Play, true), QueueViewModel.Center(Snap(PlaybackState.Interrupted)));
        Assert.Equal((CenterAction.Play, false), QueueViewModel.Center(Snap(PlaybackState.Interrupted, pen: PenumbraStatus.Missing)));
    }

    [Fact] // [AC-playback-plugin-4][AC-playback-plugin-19]
    public void HeaderSort_PostsSortQueue()
    {
        var edits = new List<EditCommand>();
        new QueueViewModel(edits.Add, _ => { }).Sort(SongSort.Length, true);
        Assert.Equal(new EditCommand[] { new EditCommand.SortQueue(SongSort.Length, true) }, edits);
    }

    [Fact] // [AC-playback-plugin-5][AC-playback-plugin-19][EDGE-playback-plugin-111]
    public void PlayEntry_PostsPlayWithId_OnlyWhenTransportEnabled()
    {
        var plays = new List<PlaybackCommand>();
        var vm = new QueueViewModel(_ => { }, plays.Add);
        var id = Guid.NewGuid();
        vm.Play(Snap(), id);
        Assert.Equal(new PlaybackCommand[] { new PlaybackCommand.Play(id) }, plays);
        vm.Play(Snap(pen: PenumbraStatus.Missing), id);
        Assert.Single(plays);
    }

    private static QueueRow Row(bool current = false, EntryStatus status = EntryStatus.Ok, string? reason = null) =>
        new(Guid.NewGuid(), new SongKey("M", "G", "x"), "x", "", "x", null, null, status, reason, current, false);

    private static ControllerSnapshot Snap(PlaybackState st = PlaybackState.Idle, PenumbraStatus pen = PenumbraStatus.Available,
                                           CollectionState col = CollectionState.Ok, string? edit = null, string? pbMsg = null,
                                           params string[] saved) =>
        ControllerSnapshot.Initial with
        {
            Playback = PlaybackSnapshot.Initial with { State = st, Message = pbMsg },
            Status = pen,
            Collection = col,
            EditMessage = edit,
            SavedQueueNames = saved,
        };

    [Fact] // [AC-playback-plugin-1]
    public void TransportDisabled_WhenNotAvailable_OrCollectionStateNotOk()
    {
        Assert.True(QueueViewModel.TransportEnabled(Snap()));
        Assert.False(QueueViewModel.TransportEnabled(Snap(pen: PenumbraStatus.Missing)));
        Assert.False(QueueViewModel.TransportEnabled(Snap(col: CollectionState.NoCollection)));
        var posted = new List<PlaybackCommand>();
        var vm = new QueueViewModel(_ => { }, posted.Add);
        vm.Play(Snap(pen: PenumbraStatus.ModsDisabled));
        vm.Next(Snap(col: CollectionState.NoCharacter));
        Assert.Empty(posted);
        vm.Stop();
        Assert.IsType<PlaybackCommand.Stop>(Assert.Single(posted));
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-28]
    public void LoadDisabledWhilePlaying_AppendEnabled()
    {
        var posted = new List<EditCommand>();
        var vm = new QueueViewModel(posted.Add, _ => { }) { SelectedSaved = "Set" };
        Assert.False(QueueViewModel.CanLoad(Snap(PlaybackState.Playing)));
        Assert.False(QueueViewModel.CanLoad(Snap(PlaybackState.Switching)));
        Assert.True(QueueViewModel.CanLoad(Snap(PlaybackState.Interrupted)));
        vm.Load(Snap(PlaybackState.Playing));
        Assert.Empty(posted);
        vm.Append();
        Assert.IsType<EditCommand.AppendQueue>(Assert.Single(posted));
    }

    [Fact] // [AC-playback-plugin-4][EDGE-playback-plugin-21]
    public void RemoveDisabledForCurrentRow()
    {
        var posted = new List<EditCommand>();
        var vm = new QueueViewModel(posted.Add, _ => { });
        Assert.False(QueueViewModel.CanRemove(Row(current: true)));
        vm.Remove(Row(current: true));
        Assert.Empty(posted);
        vm.Remove(Row());
        Assert.Single(posted);
    }

    [Fact] // [AC-playback-plugin-9][EDGE-playback-plugin-12]
    public void StaleRowFlagged()
    {
        var row = Row(status: EntryStatus.Stale, reason: Messages.EntryStale);
        Assert.Equal(Messages.EntryStale, QueueViewModel.RowReason(row));
        Assert.Null(QueueViewModel.RowReason(Row()));
    }

    [Fact] // [EDGE-playback-plugin-42]
    public void ErrorText_PathStripped()
    {
        string m = QueueViewModel.MessageText(Snap(edit: @"Couldn't read C:\Users\someone\mods\Muzik\meta.json"))!;
        Assert.DoesNotContain("someone", m);
        Assert.Contains("meta.json", m);
        Assert.Equal("x", QueueViewModel.MessageText(Snap(pbMsg: "x")));
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-27]
    public void Save_ExistingName_AsksBeforeReplacing()
    {
        var posted = new List<EditCommand>();
        var vm = new QueueViewModel(posted.Add, _ => { }) { SaveName = " friday " };
        vm.Save(Snap(saved: "Friday"));
        Assert.Empty(posted);
        Assert.Equal("friday", vm.PendingOverwrite);
        vm.ConfirmOverwrite();
        Assert.Equal(new EditCommand.SaveQueueAs("friday", true), Assert.Single(posted));
        vm.SaveName = "New";
        vm.Save(Snap(saved: "Friday"));
        Assert.Equal(new EditCommand.SaveQueueAs("New", false), posted[1]);
    }

    [Fact] // [AC-playback-plugin-10]
    public void Delete_PostsAndClearsSelection()
    {
        var posted = new List<EditCommand>();
        var vm = new QueueViewModel(posted.Add, _ => { }) { SelectedSaved = "Set" };
        vm.Delete();
        Assert.Equal(new EditCommand.DeleteSavedQueue("Set"), Assert.Single(posted));
        Assert.Null(vm.SelectedSaved);
    }
}

public class SettingsViewModelTests
{
    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-51]
    public void DelayDrag_NoPostUntilDeactivate_OneSetDelay()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        var snap = ControllerSnapshot.Initial;
        vm.Sync(snap);
        for (float v = 2f; v < 5f; v += 0.1f) { vm.DelayChanged(v); vm.Sync(snap); }
        Assert.Empty(posted);
        vm.DelayDeactivated(snap);
        var set = Assert.IsType<EditCommand.SetDelay>(Assert.Single(posted));
        Assert.InRange(set.Seconds, 4.8f, 5f);
        vm.DelayDeactivated(snap);
        Assert.Single(posted);
    }

    [Fact]
    public void DelayUnchanged_NoPost()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        vm.DelayChanged(Configuration.DefaultDelaySeconds);
        vm.DelayDeactivated(ControllerSnapshot.Initial);
        Assert.Empty(posted);
    }

    [Fact] // [AC-playback-plugin-2]
    public void ToggleSongMod_PostsFullChosenList()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        var snap = ControllerSnapshot.Initial with
        {
            SongMods = new[] { new SongModChoice("A", "A", 5, true, false), new SongModChoice("B", "B", 3, false, false) },
        };
        vm.ToggleSongMod(snap, "B");
        Assert.Equal(new[] { "A", "B" }, ((EditCommand.SetSongMods)posted[0]).ModDirectories);
        vm.ToggleSongMod(snap, "A");
        Assert.Empty(((EditCommand.SetSongMods)posted[1]).ModDirectories);
    }
}

public class SettingsFollowingTextTests
{
    private static ControllerSnapshot Snap(FollowedMod? f, string? note, int selected) => ControllerSnapshot.Initial with
    {
        Following = f,
        EditorNote = note,
        SongMods = Enumerable.Range(0, selected).Select(i => new SongModChoice("M" + i, "Mod " + i, 1, true, false)).ToList(),
    };

    [Fact] // [AC-playback-plugin-17]
    public void FollowingText_RegistryMostSongsNone_OtherModsNote_EditorNoteWarn()
    {
        Assert.Equal(new[] { ("Following changes to: Gimme (from Pickles Playlist Editor)", false) },
                     SettingsViewModel.FollowingText(Snap(new FollowedMod("G", "Gimme", MainModOrigin.Registry), null, 1)));
        var lines = SettingsViewModel.FollowingText(Snap(new FollowedMod("O", "Other", MainModOrigin.MostSongs), "Editor note.", 2));
        Assert.Equal(new[]
        {
            ("Following changes to: Other (your song mod with the most songs)", false),
            ("Other song mods are re-read along with it, or when you press Look for song mods again.", false),
            ("Editor note.", true),
        }, lines);
        Assert.Equal(new[] { ("Not following changes: no song mod chosen yet.", false) }, SettingsViewModel.FollowingText(Snap(null, null, 0)));
        Assert.Equal(new[] { ("Not following changes: none of your song mods has songs right now.", false) },
                     SettingsViewModel.FollowingText(Snap(null, null, 2))); // nothing followed: no "along with it" line
    }
}
