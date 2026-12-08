using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The library's button that undoes a column sort: back to Penumbra's order.</summary>
public class PenumbraOrderTests
{
    // name, BPM and option (Penumbra) order all differ
    private static SongLibrary Library() => Lib(Mod("M",
        G("M", "P", OffOpt(), S("Delta - x (124 BPM)"), S("Alpha (120 BPM)"), S("Charlie (122 BPM)"), S("Bravo (121 BPM)")),
        G("M", "Q", OffOpt(), S("Echo - x (90 BPM)"))));

    private static SongKey K(SongLibrary lib, string primary) => lib.Songs.First(s => s.Parsed.Primary == primary).Key;
    private static string[] Names(System.Collections.Generic.IEnumerable<Song> songs) => songs.Select(s => s.Parsed.Primary).ToArray();
    private static string[] SongRows(LibraryViewModel vm, SongLibrary lib, string folder) =>
        vm.FolderRows(lib).Where(r => r.Song != null && r.FolderKey == folder).Select(r => r.Song!.Parsed.Primary).ToArray();
    private static string[] Sel(LibraryViewModel vm, SongLibrary lib) =>
        lib.Songs.Where(s => vm.Selected.Contains(s.Key)).Select(s => s.Parsed.Primary).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [Fact] // [AC-shift-select-mini-mode-17][AC-shift-select-mini-mode-18][EDGE-shift-select-mini-mode-74]
    public void NewViewModel_InPenumbraOrder_NoPendingReset()
    {
        var vm = new LibraryViewModel(_ => { });
        Assert.Equal(SongSort.Library, vm.Sort);
        Assert.False(vm.Descending);
        Assert.True(vm.InPenumbraOrder);
        Assert.False(vm.TakeSortReset());
    }

    [Fact] // [AC-shift-select-mini-mode-17][EDGE-shift-select-mini-mode-83]
    public void ResetSort_BackToPenumbraOrder_HandsOutResetOnce()
    {
        var lib = Library();
        var vm = new LibraryViewModel(_ => { });
        vm.SetSort(SongSort.Name, true);
        Assert.Equal(new[] { "Echo", "Delta", "Charlie", "Bravo", "Alpha" }, Names(vm.Rows(lib)));
        Assert.False(vm.InPenumbraOrder);
        var sorted = vm.Rows(lib);
        vm.ResetSort();
        Assert.Equal(SongSort.Library, vm.Sort);
        Assert.False(vm.Descending);
        Assert.NotSame(sorted, vm.Rows(lib));
        Assert.Equal(Names(lib.Songs), Names(vm.Rows(lib)));
        Assert.True(vm.InPenumbraOrder);
        Assert.True(vm.TakeSortReset());
        Assert.False(vm.TakeSortReset());
        vm.SetSort(SongSort.Library, true);
        Assert.False(vm.InPenumbraOrder);
        vm.ResetSort();
        Assert.True(vm.InPenumbraOrder);
    }

    [Fact] // [EDGE-shift-select-mini-mode-75][EDGE-shift-select-mini-mode-81]
    public void ResetSort_KeepsFiltersFoldersSelection_OrdersInsideFolders()
    {
        var lib = Library();
        var vm = new LibraryViewModel(_ => { });
        vm.ToggleFolder("M/P");
        vm.ToggleFolder("M/Q");
        vm.ToggleSelected(K(lib, "Alpha"), false);
        vm.SetSort(SongSort.Name, false);
        vm.ResetSort();
        Assert.Equal(new[] { "Alpha" }, Sel(vm, lib));
        Assert.Equal(new[] { "Delta", "Alpha", "Charlie", "Bravo" }, SongRows(vm, lib, "M/P"));
        Assert.Equal(new[] { "M/P", "M/Q" }, vm.FolderRows(lib).Where(r => r.IsFolder).Select(r => r.FolderKey));

        vm.SetArtist("x");
        vm.ToggleFolder("M/Q");                       // closed while filtering
        vm.SetSort(SongSort.Bpm, true);
        vm.ResetSort();
        Assert.Equal("x", vm.Artist);
        Assert.Contains(vm.FolderRows(lib), r => r.FolderKey == "M/Q" && r.IsFolder && !r.Open);   // not a filter change
        Assert.Equal(new[] { "Delta" }, SongRows(vm, lib, "M/P"));
    }

    [Fact] // [EDGE-shift-select-mini-mode-76]
    public void ResetSort_ShiftClickRangesInPenumbraOrder()
    {
        var lib = Library();
        var vm = new LibraryViewModel(_ => { });
        vm.ToggleFolder("M/P");
        vm.SetSort(SongSort.Name, false);
        vm.ToggleSelected(K(lib, "Alpha"), false);
        vm.ResetSort();
        vm.SelectRange(lib, K(lib, "Charlie"));
        Assert.Equal(new[] { "Alpha", "Charlie" }, Sel(vm, lib));   // Delta, Alpha, Charlie, Bravo: not Bravo
    }

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int depth = 0;
        for (int i = src.IndexOf('{', start); i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        throw new InvalidOperationException(signature);
    }

    [Fact] // [AC-shift-select-mini-mode-17][EDGE-shift-select-mini-mode-74][EDGE-shift-select-mini-mode-82][EDGE-shift-select-mini-mode-83]
    public void DrawLibrary_PenumbraOrderButton_LeftOfCollapse()
    {
        var src = Src(Path.Combine("Gui", "MainWindow.cs"));
        var lib = Method(src, "private void DrawLibrary(");
        int at = Needle.At(lib, "library.AddAllShown(s.Library)");
        foreach (var line in new[]
                 {
                     "RightAlignOrWrap(sortButtonWidth + ImGui.GetStyle().ItemSpacing.X + collapseButtonWidth);",
                     "ImGui.BeginDisabled(library.InPenumbraOrder);",
                     "ImGui.PushID(\"penumbra-order\");",
                     "if (ImGuiComponents.IconButton(FontAwesomeIcon.UndoAlt)) library.ResetSort();",
                     "ImGui.PopID();",
                     "ImGui.EndDisabled();",
                     "if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Main.PenumbraOrderTip);",
                     "sortButtonWidth = ImGui.GetItemRectSize().X;",
                     "ImGui.SameLine();",
                     "ImGui.PushID(\"collapse-folders\");",
                 })
            at = Needle.At(lib, line, at);
        Assert.True(at < Needle.At(lib, "BeginTable(\"##songs\""));
        Assert.Contains("private float sortButtonWidth = 24;", src);
        Assert.Single(Regex.Matches(src, Regex.Escape("ResetSort()")));
        Assert.DoesNotContain("RightAlignOrWrap(collapseButtonWidth)", src);
    }

    [Fact] // [AC-shift-select-mini-mode-17][AC-shift-select-mini-mode-18][EDGE-shift-select-mini-mode-77][EDGE-shift-select-mini-mode-78][EDGE-shift-select-mini-mode-79][EDGE-shift-select-mini-mode-80]
    public void LibraryTable_Tristate_EmptySpecIsPenumbraOrder_ResetClearsImGuiSort()
    {
        var src = Src(Path.Combine("Gui", "MainWindow.cs"));
        var lib = Method(src, "private void DrawLibrary(");
        int table = Needle.At(lib, "BeginTable(\"##songs\", 5");
        int flags = Needle.Last(lib[..table], "var flags =");
        var flagText = lib[flags..table];
        foreach (var f in new[] { "ImGuiTableFlags.SortTristate", "ImGuiTableFlags.Sortable", "ImGuiTableFlags.NoSavedSettings" }) Assert.Contains(f, flagText);
        int headers = Needle.At(lib, "ImGui.TableHeadersRow();", table);
        int specs = Needle.At(lib, "ImGui.TableGetSortSpecs();", table);
        Assert.DoesNotContain("DefaultSort", lib[table..headers]);
        int reset = Needle.At(lib, "if (library.TakeSortReset()) ImGuiP.TableSetColumnSortDirection(0, ImGuiSortDirection.None, false);", table);
        Assert.True(headers < reset && reset < specs);
        int dirty = Needle.At(lib, "if (sort.SpecsDirty)", specs);
        int count = Needle.At(lib, "if (sort.SpecsCount > 0)", dirty);
        int set = Needle.At(lib, "library.SetSort((SongSort)spec.ColumnUserID, spec.SortDirection == ImGuiSortDirection.Descending);", count);
        int empty = Needle.At(lib, "else library.SetSort(SongSort.Library, false);", set);
        Needle.At(lib, "sort.SpecsDirty = false;", empty);
        Assert.Single(Regex.Matches(src, "TakeSortReset"));
        Assert.DoesNotContain("Sort", Src("Configuration.cs"));
    }
}
