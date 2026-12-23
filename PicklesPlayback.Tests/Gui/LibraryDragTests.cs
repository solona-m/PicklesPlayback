using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Resizable columns, full names in the queue, and dragging library songs into the queue.</summary>
public class LibraryDragTests
{
    private static SongLibrary Library() => Lib(Mod("M",
        G("M", "P", OffOpt(), S("A - x [E5] (120 BPM) [8B C]"), S("B - x [E6] (122 BPM) [8B C]"), S("C - x [E7] (124 BPM) [9B G]")),
        G("M", "Q", OffOpt(), S("D - y [E3] (90 BPM) [1A]"))));

    private static Song Song(SongLibrary lib, string primary) => lib.Songs.First(s => s.Parsed.Primary == primary);
    private static LibraryRow RowOf(Song s) => new(LibraryViewModel.FolderKeyOf(s.Key), s.Parsed.Base, 1, true, s);
    private static LibraryRow FolderOf(string key) => new(key, key, 1, true, null);

    private static QueueRow Q(string name = "x", string? reason = null, EntryStatus status = EntryStatus.Ok) =>
        new(Guid.NewGuid(), new SongKey("M", "Group", name), name, "", name, null, null, status, reason, false, false);

    private static (LibraryViewModel Vm, List<EditCommand> Edits, SongLibrary Lib) Rig(bool auto = false, int queued = 0)
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        vm.UseQueueState(auto, 1, queued, true);
        return (vm, edits, Library());
    }

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int open = src.IndexOf('{', start), depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        throw new InvalidOperationException(signature);
    }

    // ---------------------------------------------------------------- columns

    [Fact] // [AC-columns-names-drag-2]
    public void Tables_WidthsSessionOnly_SortHandlingKept()
    {
        var src = Src("MainWindow.cs");
        foreach (var t in new[] { "BeginTable(\"##songs\", 5", "BeginTable(\"##queue\", 6" })
        {
            int table = src.IndexOf(t, StringComparison.Ordinal);
            Assert.Contains("ImGuiTableFlags.NoSavedSettings", src[src.LastIndexOf("var flags", table, StringComparison.Ordinal)..table]);
        }
        foreach (var (t, call) in new[] { ("BeginTable(\"##songs\", 5", "library.SetSort("), ("BeginTable(\"##queue\", 6", "queue.HeaderSort(") })
        {
            int table = src.IndexOf(t, StringComparison.Ordinal);
            int headers = src.IndexOf("TableHeadersRow()", table, StringComparison.Ordinal);
            int specs = src.IndexOf("TableGetSortSpecs()", headers, StringComparison.Ordinal);
            int sorted = src.IndexOf(call, specs, StringComparison.Ordinal);
            Assert.True(table >= 0 && headers > table && specs > headers && sorted > specs, call);
            Assert.True(sorted < src.IndexOf("EndTable()", table, StringComparison.Ordinal), call);
        }
        Assert.Contains("ImGuiTableFlags.SortTristate", src);
        var config = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Configuration.cs"));
        Assert.DoesNotMatch(@"public\s+\w+\s+\w*Width\w*\s*\{", config);   // widths aren't saved
    }

    // ---------------------------------------------------------------- full names

    [Fact] // [AC-columns-names-drag-3][EDGE-columns-names-drag-16][EDGE-columns-names-drag-17]
    public void QueueRow_ShowsFullName_OneLine()
    {
        var row = Method(Src("MainWindow.cs"), "private void DrawQueueRow");
        // the full name the row shows: the song file's tags when it has them, else the base name ([AC-song-tags-2])
        Assert.Contains("LibraryViewModel.Label(row.Shown) + \"##q\"", row);
        Assert.Contains("Shiny.DragCard(p, LibraryViewModel.Safe(row.Shown))", row);
        Assert.DoesNotContain("row.Primary", row);
        Assert.DoesNotContain("TextWrapped", row);
        Assert.DoesNotContain("PushTextWrapPos", row);
        Assert.Contains("string info = QueueViewModel.RowInfo(row);", row);
    }

    [Fact] // [AC-columns-names-drag-3][EDGE-columns-names-drag-16]
    public void QueueRowInfo_FullNameAndFolder_ReasonFirst()
    {
        var row = Q("Artist - Title - Remix");
        Assert.Equal("Artist - Title - Remix\nGroup", QueueViewModel.RowInfo(row));
        var stale = Q("Long - Name", reason: "Gone", status: EntryStatus.Stale);
        Assert.Equal(QueueViewModel.RowReason(stale) + "\nLong - Name\nGroup", QueueViewModel.RowInfo(stale));   // QA: warned rows show the full name too
    }

    [Fact] // [EDGE-columns-names-drag-17]
    public void QueueRowLabel_HashesStayVisible()
    {
        string label = LibraryViewModel.Label("A ## B#") + "##q";
        Assert.StartsWith("A # # B# ", label);
        Assert.Single(Regex.Matches(label, "##"));   // only the ID marker
    }

    // ---------------------------------------------------------------- slot maths

    [Fact] // [AC-columns-names-drag-4][EDGE-columns-names-drag-1][EDGE-columns-names-drag-2][EDGE-columns-names-drag-3]
    public void InsertSlot_AboveFirst_Between_AfterLast_Empty_ClampsToHeader()
    {
        var mids = new[] { 110f, 130f, 150f };
        Assert.Equal(0, QueueViewModel.InsertSlot(90, 100, mids));
        Assert.Equal(1, QueueViewModel.InsertSlot(115, 100, mids));
        Assert.Equal(2, QueueViewModel.InsertSlot(140, 100, mids));
        Assert.Equal(3, QueueViewModel.InsertSlot(400, 100, mids));
        Assert.Equal(0, QueueViewModel.InsertSlot(400, 100, Array.Empty<float>()));
        Assert.Equal(2, QueueViewModel.InsertSlot(60, 100, new[] { 80f, 95f, 115f }));   // scrolled: topmost visible boundary
    }

    [Fact] // [AC-columns-names-drag-4][EDGE-columns-names-drag-1][EDGE-columns-names-drag-3]
    public void DropLineY_BetweenRows_BelowLast_UnderHeaderWhenEmpty()
    {
        var rows = new List<(float, float)> { (100, 120), (120, 140) };
        Assert.Equal(99, QueueViewModel.DropLineY(0, rows, 90));
        Assert.Equal(119, QueueViewModel.DropLineY(1, rows, 90));
        Assert.Equal(141, QueueViewModel.DropLineY(2, rows, 90));
        Assert.Equal(92, QueueViewModel.DropLineY(0, new List<(float, float)>(), 90));
    }

    [Fact] // [AC-columns-names-drag-10]
    public void AutoScrollDelta_NearTopUp_OverHeaderUp_NearBottomDown_MiddleZero()
    {
        Assert.True(QueueViewModel.AutoScrollDelta(105, 100, 400, 20, 0.016f) < 0);
        Assert.True(QueueViewModel.AutoScrollDelta(80, 100, 400, 20, 0.016f) < 0);   // over the header
        Assert.True(QueueViewModel.AutoScrollDelta(395, 100, 400, 20, 0.016f) > 0);
        Assert.Equal(0, QueueViewModel.AutoScrollDelta(250, 100, 400, 20, 0.016f));
        Assert.Equal(-1, QueueViewModel.AutoScrollDelta(105, 100, 400, 20, 0.0001f));   // never below 1 px: ImGui floors scroll
        Assert.Equal(1, QueueViewModel.AutoScrollDelta(395, 100, 400, 20, 0.0001f));
    }

    // ---------------------------------------------------------------- the drag

    [Fact] // [AC-columns-names-drag-4]
    public void Drop_PostsInsertBeforeTargetEntry_OrEndForLastSlot()
    {
        var queue = new[] { Q("q0"), Q("q1"), Q("q2") };
        foreach (var (slot, before) in new (int, Guid?)[] { (0, queue[0].EntryId), (2, queue[2].EntryId), (3, null) })
        {
            var (vm, edits, lib) = Rig();
            var a = Song(lib, "A");
            vm.BeginDrag(lib, RowOf(a));
            vm.HoverSlot(slot);
            vm.MouseUp(lib, queue, true);
            var ins = Assert.IsType<Edit.InsertBefore>(Assert.Single(edits));
            Assert.Equal(before, ins.Before);
            Assert.Equal(new[] { a.Key }, ins.Keys);
            Assert.False(vm.Dragging);
        }
    }

    [Fact] // [AC-columns-names-drag-4][EDGE-columns-names-drag-1]
    public void Drop_IntoEmptyQueue_PostsBeforeNull()
    {
        var (vm, edits, lib) = Rig();
        vm.BeginDrag(lib, RowOf(Song(lib, "A")));
        vm.HoverSlot(0);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Null(Assert.IsType<Edit.InsertBefore>(Assert.Single(edits)).Before);
    }

    [Fact] // [AC-columns-names-drag-4]
    public void DragLabel_SongNameOrCount()
    {
        var (vm, _, lib) = Rig();
        vm.BeginDrag(lib, RowOf(Song(lib, "A")));
        Assert.Equal("A - x", vm.DragLabel);
        vm.CancelDrag();
        vm.BeginDrag(lib, FolderOf("M/P"));
        Assert.Equal("3 songs", vm.DragLabel);
    }

    [Fact] // [AC-columns-names-drag-5]
    public void DragSelected_AllShownSelectedInLibraryOrder_ThenLeaveSelection()
    {
        var (vm, edits, lib) = Rig();
        var (a, c) = (Song(lib, "A"), Song(lib, "C"));
        vm.ToggleSelected(c.Key, true);
        vm.ToggleSelected(a.Key, true);
        vm.BeginDrag(lib, RowOf(c));
        var order = vm.Rows(lib).Where(s => s == a || s == c).Select(s => s.Key).ToList();
        Assert.Equal(order, vm.DragKeys);
        Assert.Equal("2 songs", vm.DragLabel);
        vm.HoverSlot(0);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Equal(order, Assert.IsType<Edit.InsertBefore>(Assert.Single(edits)).Keys);
        Assert.Empty(vm.Selected);
    }

    [Fact] // [AC-columns-names-drag-5][EDGE-columns-names-drag-14]
    public void DragSelected_HiddenSelectedStaySelected_NotDragged()
    {
        var (vm, _, lib) = Rig();
        var (a, d) = (Song(lib, "A"), Song(lib, "D"));
        vm.ToggleSelected(a.Key, true);
        vm.ToggleSelected(d.Key, true);
        vm.SetArtist("x");   // hides D
        vm.BeginDrag(lib, RowOf(a));
        Assert.Equal(new[] { a.Key }, vm.DragKeys);
        vm.HoverSlot(0);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Equal(new[] { d.Key }, vm.Selected);
    }

    [Fact] // [AC-columns-names-drag-5]
    public void DragUnselected_OnlyThatSong_SelectionUnchanged()
    {
        var (vm, edits, lib) = Rig();
        var (a, b) = (Song(lib, "A"), Song(lib, "B"));
        vm.ToggleSelected(a.Key, true);
        vm.BeginDrag(lib, RowOf(b));
        vm.HoverSlot(0);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Equal(new[] { b.Key }, Assert.IsType<Edit.InsertBefore>(Assert.Single(edits)).Keys);
        Assert.Equal(new[] { a.Key }, vm.Selected);
    }

    [Fact] // [AC-columns-names-drag-6]
    public void DragFolder_ShownSongsInShownOrder()
    {
        var (vm, _, lib) = Rig();
        vm.BeginDrag(lib, FolderOf("M/P"));
        Assert.Equal(vm.Rows(lib).Where(s => s.Key.GroupName == "P").Select(s => s.Key), vm.DragKeys);
        Assert.Equal(3, vm.DragKeys.Count);
        var row = Method(Src("MainWindow.cs"), "private void DrawFolderRow");
        Assert.Contains("if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)) library.BeginDrag(lib, folder);", row);
    }

    [Fact] // [AC-columns-names-drag-7][EDGE-columns-names-drag-4]
    public void MouseUp_WithoutSlot_PostsNothing_DragEnds()
    {
        var (vm, edits, lib) = Rig();
        var a = Song(lib, "A");
        vm.ToggleSelected(a.Key, true);
        vm.BeginDrag(lib, RowOf(a));
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Empty(edits);
        Assert.False(vm.Dragging);
        Assert.Equal(new[] { a.Key }, vm.Selected);   // a cancelled drag keeps the selection
    }

    [Fact] // [AC-columns-names-drag-7][EDGE-columns-names-drag-4]
    public void ClearDropSlot_LeavingQueueThenRelease_Cancels()
    {
        var (vm, edits, lib) = Rig();
        var a = Song(lib, "A");
        vm.ToggleSelected(a.Key, true);
        vm.BeginDrag(lib, RowOf(a));
        vm.HoverSlot(1);
        vm.ClearDropSlot();
        vm.MouseUp(lib, new[] { Q(), Q() }, true);
        Assert.Empty(edits);
        Assert.Equal(new[] { a.Key }, vm.Selected);
    }

    [Fact] // [AC-columns-names-drag-7]
    public void MouseUp_NoDrag_PostsNothing_ClearsDoubleClickFlag()
    {
        var (vm, edits, lib) = Rig();
        var a = Song(lib, "A");
        vm.Add(lib, a.Key);
        edits.Clear();
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Empty(edits);
        vm.BeginDrag(lib, RowOf(a));
        Assert.True(vm.Dragging);
    }

    [Fact] // [AC-columns-names-drag-7]
    public void HoverSlot_BeforeBeginDrag_Ignored()
    {
        var (vm, edits, lib) = Rig();
        vm.HoverSlot(0);
        Assert.Null(vm.DropSlot);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Empty(edits);
    }

    [Fact] // [AC-columns-names-drag-7][EDGE-columns-names-drag-18]
    public void LibraryDragLifecycle_NeverReorders()
    {
        var (vm, libEdits, lib) = Rig();
        vm.BeginDrag(lib, RowOf(Song(lib, "A")));
        vm.HoverSlot(1);
        vm.MouseUp(lib, new[] { Q(), Q() }, true);
        Assert.IsType<Edit.InsertBefore>(Assert.Single(libEdits));
    }

    [Fact] // [AC-columns-names-drag-8][EDGE-columns-names-drag-1]
    public void AutoFilter_DropAtEnd_Filters_IncludingEmptyQueue()
    {
        foreach (var queue in new[] { Array.Empty<QueueRow>(), new[] { Q(), Q() } })
        {
            var (vm, _, lib) = Rig(auto: true, queued: queue.Length);
            var c = Song(lib, "C");
            vm.BeginDrag(lib, RowOf(c));
            vm.HoverSlot(queue.Length);
            vm.MouseUp(lib, queue, true);
            Assert.Equal((114, 134), (vm.BpmMin, vm.BpmMax));
            Assert.True(vm.Compatible);
        }
    }

    [Fact] // [AC-columns-names-drag-8]
    public void AutoFilter_DropInMiddle_NoFilter()
    {
        var queue = new[] { Q(), Q() };
        foreach (bool auto in new[] { true, false })
        {
            var (vm, _, lib) = Rig(auto, queue.Length);
            vm.BeginDrag(lib, RowOf(Song(lib, "C")));
            vm.HoverSlot(1);
            vm.MouseUp(lib, queue, true);
            Assert.Equal((0, 0), (vm.BpmMin, vm.BpmMax));
        }
        var (off, _, l2) = Rig(false, 0);
        off.BeginDrag(l2, RowOf(Song(l2, "C")));
        off.HoverSlot(0);
        off.MouseUp(l2, Array.Empty<QueueRow>(), true);
        Assert.Equal((0, 0), (off.BpmMin, off.BpmMax));   // setting off: never
    }

    [Fact] // [AC-columns-names-drag-9][EDGE-columns-names-drag-6]
    public void AutoFilter_DropAtEndOverCap_NoFilter()
    {
        var (vm, edits, lib) = Rig(auto: true, queued: QueueModel.MaxEntries);
        vm.BeginDrag(lib, RowOf(Song(lib, "C")));
        vm.HoverSlot(0);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        Assert.Single(edits);   // the controller refuses it
        Assert.Equal((0, 0), (vm.BpmMin, vm.BpmMax));
    }

    [Fact] // [EDGE-columns-names-drag-10]
    public void DoubleClickAdd_SamePressDrag_Blocked_UntilMouseUp()
    {
        var (vm, _, lib) = Rig();
        vm.Add(lib, Song(lib, "A").Key);
        vm.BeginDrag(lib, RowOf(Song(lib, "A")));
        Assert.False(vm.Dragging);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        vm.AddFolder(lib, "M/P");
        vm.BeginDrag(lib, FolderOf("M/P"));
        Assert.False(vm.Dragging);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        vm.BeginDrag(lib, FolderOf("M/P"));
        Assert.True(vm.Dragging);
    }

    [Fact] // [EDGE-columns-names-drag-12]
    public void OpenMenu_IgnoredWhileDragging()
    {
        var (vm, _, lib) = Rig();
        vm.BeginDrag(lib, RowOf(Song(lib, "A")));
        vm.OpenMenu(RowOf(Song(lib, "B")));
        Assert.Null(vm.MenuRow);
        Assert.False(vm.TakeMenuRequest());
    }

    [Fact] // [EDGE-columns-names-drag-13]
    public void MouseUp_LibraryNotLoaded_PostsNothing_CancelDrag_ClearsState()
    {
        var (vm, edits, lib) = Rig();
        vm.BeginDrag(lib, RowOf(Song(lib, "A")));
        vm.HoverSlot(0);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), false);
        Assert.Empty(edits);
        vm.BeginDrag(lib, RowOf(Song(lib, "A")));
        vm.HoverSlot(0);
        vm.CancelDrag();
        Assert.False(vm.Dragging);
        Assert.Null(vm.DropSlot);
        Assert.Empty(vm.DragKeys);
    }

    // ---------------------------------------------------------------- wiring

    [Fact] // [AC-columns-names-drag-4][EDGE-columns-names-drag-5]
    public void QueueTable_LibraryDropTarget_Wiring()
    {
        var src = Src("MainWindow.cs");
        var queueDraw = Method(src, "private void DrawQueue(");
        int begin = queueDraw.IndexOf("BeginTable(\"##queue\"", StringComparison.Ordinal);
        int headers = queueDraw.IndexOf("ImGui.TableHeadersRow();", begin, StringComparison.Ordinal);
        int top = queueDraw.IndexOf("float bodyTop = ImGui.GetItemRectMax().Y;", headers, StringComparison.Ordinal);
        int drop = queueDraw.IndexOf("if (library.Dragging && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) DrawLibraryDrop(bodyTop);", StringComparison.Ordinal);
        int end = queueDraw.IndexOf("ImGui.EndTable();", begin, StringComparison.Ordinal);
        Assert.True(begin >= 0 && headers > begin && top > headers && drop > top && end > drop, "drop target inside the queue table");
        // The library drop, and the dances & VFX drop (the same hover test, held in overQueue) [AC-dances-vfx-8]
        Assert.Equal(2, Regex.Matches(src, @"IsWindowHovered\(([^)]*)\)").Cast<Match>().Count(m => m.Groups[1].Value == "ImGuiHoveredFlags.AllowWhenBlockedByActiveItem"));
        Assert.Contains("bool overQueue = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);", queueDraw);
        var d = Method(src, "private void DrawLibraryDrop(float bodyTop)");
        Assert.Contains("library.HoverSlot(slot);", d);
        Assert.Contains("Shiny.DropLine(p, QueueViewModel.DropLineY(", d);
        Assert.Contains("ImGui.SetScrollY(", d);
        Assert.Contains("Shiny.DragCard(p, library.DragLabel)", Method(src, "public override void Draw()"));
    }

    [Fact] // [AC-columns-names-drag-4]
    public void Messages_TourAndTooltipsMentionDrag()
    {
        Assert.Contains("Drag songs into the queue to place them anywhere.", Messages.TourSongsBody);
        Assert.EndsWith("With Filter compatible on (in Settings), adding songs shows the ones that mix well with the last.", Messages.TourSongsBody);
        var src = Src("MainWindow.cs");
        // The English of both tooltips is pinned in EnglishPins; here, that the rows draw them.
        Assert.Contains("ImGui.SetTooltip(reason ?? Strings.Main.SongRowTip);", src);
        Assert.Contains("ImGui.SetTooltip(Strings.Main.FolderRowTip);", src);
        var readme = Regex.Replace(File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "README.md")), @"\s+", " ");
        Assert.Contains("into the queue to place it anywhere", readme);
        Assert.Contains("each row shows the song's full name", readme);
        Assert.Contains("Drag a header border to resize a column", readme);
    }

    [Fact] // [AC-columns-names-drag-7][EDGE-columns-names-drag-11]
    public void LibraryRows_DragGuards()
    {
        var src = Src("MainWindow.cs");
        foreach (var sig in new[] { "private void DrawSongRow", "private void DrawFolderRow" })
        {
            var row = Method(src, sig);
            // the song row's Selectable also lets headphone mode's button overlap it, and ignores a press on that button
            int sel = row.IndexOf(sig == "private void DrawSongRow" ? "ImGuiSelectableFlags.AllowItemOverlap) && !library.Dragging && !overPreview)"
                                                                    : "ImGuiSelectableFlags.SpanAllColumns) && !library.Dragging)", StringComparison.Ordinal);
            int drag = row.IndexOf("ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)", StringComparison.Ordinal);
            Assert.True(sel > 0 && drag > sel, sig);
        }
        Assert.Contains("library.BeginDrag(lib, new LibraryRow(LibraryViewModel.FolderKeyOf(song.Key), song.Parsed.Display, 1, true, song));", Method(src, "private void DrawSongRow"));   // [AC-song-tags-2]
    }

    [Fact] // [AC-columns-names-drag-7][EDGE-columns-names-drag-15]
    public void Draw_ClearsSlotFirst_MouseUpAfterPanes()
    {
        var draw = Method(Src("MainWindow.cs"), "public override void Draw()");
        int clear = draw.IndexOf("library.ClearDropSlot();", StringComparison.Ordinal);
        int panes = draw.IndexOf("BeginTable(\"##panes\"", StringComparison.Ordinal);
        int end = draw.IndexOf("ImGui.EndTable();", panes, StringComparison.Ordinal);
        int up = draw.IndexOf("if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) library.MouseUp(s.Library, s.Queue, s.LibraryLoaded);", StringComparison.Ordinal);
        int tour = draw.IndexOf("DrawTour()", StringComparison.Ordinal);
        Assert.True(clear >= 0 && clear < panes && end < up && up < tour, "clear, panes, mouse up, tour");
        Assert.DoesNotContain("library.Dragging && !ImGui.IsMouseDown", draw);   // the press flag must clear even with no drag
    }

    [Fact] // [EDGE-columns-names-drag-13] review: a drag left over from frames the window wasn't drawn is dropped
    public void Draw_CancelsDragLeftFromUndrawnFrames()
    {
        var draw = Method(Src("MainWindow.cs"), "public override void Draw()");
        int stale = draw.IndexOf("if (ImGui.GetFrameCount() != lastDrawFrame + 1) { library.CancelDrag(); queue.CancelDrag(); }", StringComparison.Ordinal);
        Assert.True(stale >= 0 && stale < draw.IndexOf("library.ClearDropSlot();", StringComparison.Ordinal));
        Assert.Contains("lastDrawFrame = ImGui.GetFrameCount();", draw);
    }

    [Fact] // [EDGE-columns-names-drag-18] QA: a queue reorder drag the window closed on mustn't move a row on reopen
    public void QueueReorderDrag_CancelledOnClose_NoMove()
    {
        var edits = new List<EditCommand>();
        var queue = new QueueViewModel(edits.Add, _ => { });
        var rows = new[] { Q("a"), Q("b"), Q("c") };
        var s = ControllerSnapshot.Initial with { Queue = rows };
        queue.BeginDrag(rows[0].EntryId);
        queue.HoverDrop(2);
        queue.CancelDrag();
        queue.EndDrag(s);
        Assert.Empty(edits);
        Assert.Null(queue.Dragging);
        Assert.Contains("queue.CancelDrag();", Method(Src("MainWindow.cs"), "public override void OnClose()"));
    }

    [Fact] // [EDGE-columns-names-drag-12][EDGE-columns-names-drag-15]
    public void QueueRightClick_ReturnsWhileLibraryDragging()
    {
        var m = Method(Src("MainWindow.cs"), "private void QueueRightClick");
        int guard = m.IndexOf("if (library.Dragging) return;", StringComparison.Ordinal);
        Assert.True(guard > 0 && guard < m.IndexOf("queue.RightClick(", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-columns-names-drag-18]
    public void QueueReorder_Unchanged()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("if (queue.Dragging != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) queue.HoverDrop(index);", src);
        Assert.Contains("queue.EndDrag(s);", src);
    }

    [Fact] // [EDGE-columns-names-drag-20]
    public void Tooltips_HiddenDuringLibraryDrag()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("if (!overPreview && !library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(reason ?? Strings.Main.SongRowTip);", Method(src, "private void DrawSongRow"));
        Assert.Contains("if (!library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.FolderRowTip);", Method(src, "private void DrawFolderRow"));
        Assert.Contains("if (!library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(LibraryViewModel.EnergyTooltip(energy, own));", Method(src, "private void DrawSongRow"));
        var queueRow = Method(src, "private void DrawQueueRow");
        Assert.Contains("if (queue.Dragging == null && !library.Dragging && ImGui.IsItemHovered())", queueRow);
        Assert.DoesNotMatch(@"[^!.\w]\s*if \(ImGui\.IsItemHovered\(\)\) ImGui\.SetTooltip\(LibraryViewModel\.EnergyTooltip", queueRow);   // energy cells too
        Assert.Equal(2, Regex.Matches(queueRow, @"if \(!library\.Dragging && ImGui\.IsItemHovered\(\)\) ImGui\.SetTooltip\(LibraryViewModel\.EnergyTooltip").Count);
    }
}

/// <summary>InsertBefore through the controller: position, playing song, cap, names.</summary>
public class InsertBeforeControllerTests
{
    private static Guid IdOf(ControllerRig r, string option) => r.Snap.Queue.First(q => q.Key.OptionName == option).EntryId;
    private static IEnumerable<string> Order(ControllerRig r) => r.Snap.Queue.Select(q => q.Key.OptionName);

    [Fact] // [AC-columns-names-drag-3]
    public void QueueRows_CarryFullBaseName()
    {
        using var r = new ControllerRig();
        r.Mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off(), ModFixtures.SongOption("Artist - Title - Remix [E5] (120 BPM) [8A Am] (00:03:00)", "x.scd")));
        r.Start();
        r.Add("Artist - Title - Remix [E5] (120 BPM) [8A Am] (00:03:00)");
        r.Update();
        Assert.Equal("Artist - Title - Remix", r.Snap.Queue[0].Name);
        Assert.Equal("Artist", r.Snap.Queue[0].Primary);
    }

    [Fact] // [AC-columns-names-drag-4]
    public void InsertBefore_LandsAtPosition_RevalidatedAndSaved()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Update();
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("c (00:01:00)") }, IdOf(r, "b (00:01:00)")));
        r.Update();
        Assert.Equal(new[] { "a (00:01:00)", "c (00:01:00)", "b (00:01:00)" }, Order(r));
        Assert.All(r.Snap.Queue, q => Assert.Equal(EntryStatus.Ok, q.Status));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(Order(r), r.Config.CurrentQueue.Select(d => d.OptionName));
    }

    [Fact] // [AC-columns-names-drag-9][EDGE-columns-names-drag-8]
    public void InsertBefore_WhilePlaying_KeepsPlaying_AboveIsPlayed_BelowPlaysNext()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        var a = IdOf(r, "a (00:01:00)");
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("c (00:01:00)") }, a));
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("c (00:01:00)") }, IdOf(r, "b (00:01:00)")));
        r.Update();
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.Equal(a, r.Snap.Playback.CurrentEntryId);
        Assert.True(r.Snap.Queue[0].IsPlayed);
        var below = r.Snap.Queue[2].EntryId;
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(below, r.Snap.Playback.CurrentEntryId);
    }

    [Fact] // [EDGE-columns-names-drag-8]
    public void InsertBefore_Stopped_AboveLastPlayedIsPlayed()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.NotNull(r.Snap.Playback.LastPlayedEntryId);
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("c (00:01:00)") }, IdOf(r, "a (00:01:00)")));
        r.Update();
        Assert.True(r.Snap.Queue[0].IsPlayed);
        Assert.False(r.Snap.Queue[2].IsPlayed);
    }

    [Fact] // [AC-columns-names-drag-9][EDGE-columns-names-drag-6]
    public void InsertBefore_OverCap_MessageQueueUnchanged()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Controller.Post(new Edit.AddToQueue(Enumerable.Repeat(r.Key("a (00:01:00)"), QueueModel.MaxEntries).ToList()));
        r.Update();
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("b (00:01:00)") }, null));
        r.Update();
        Assert.Equal(QueueModel.MaxEntries, r.Snap.Queue.Count);
        Assert.Equal($"The queue holds at most {QueueModel.MaxEntries} songs.", r.Snap.EditMessage);
    }

    [Fact] // [EDGE-columns-names-drag-7]
    public void InsertBefore_NotLoadedSong_Unplayable()
    {
        using var r = new ControllerRig();
        r.Pen.Available["Muzik"] = new Dictionary<string, (string[], int)> { ["Love"] = (new[] { "Off", "a (00:01:00)" }, 0) };
        r.Start();
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("b (00:01:00)") }, null));
        r.Update();
        Assert.Equal(EntryStatus.Unplayable, r.Snap.Queue[0].Status);
        Assert.Equal(Messages.NotLoaded, r.Snap.Queue[0].Reason);
    }

    [Fact] // [EDGE-columns-names-drag-19]
    public void InsertBefore_AfterSort_UsesSortedOrder()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Controller.Post(new Edit.SortQueue(SongSort.Name, true));
        r.Update();
        Assert.Equal(new[] { "b (00:01:00)", "a (00:01:00)" }, Order(r));
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("c (00:01:00)") }, r.Snap.Queue[1].EntryId));
        r.Update();
        Assert.Equal(new[] { "b (00:01:00)", "c (00:01:00)", "a (00:01:00)" }, Order(r));
    }

    [Fact] // [EDGE-columns-names-drag-22]
    public void InsertBefore_UnknownKey_Stale()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Controller.Post(new Edit.InsertBefore(new[] { r.Key("gone (00:01:00)") }, null));
        r.Update();
        Assert.Equal(EntryStatus.Stale, r.Snap.Queue[0].Status);
    }
}
