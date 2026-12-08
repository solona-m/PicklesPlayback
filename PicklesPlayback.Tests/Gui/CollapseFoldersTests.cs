using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The library's collapse-all button closes every folder.</summary>
public class CollapseFoldersTests
{
    // P: A..E, Q: F G, R: H
    private static SongLibrary Library() => Lib(Mod("M",
        G("M", "P", OffOpt(), S("A - x (120 BPM)"), S("B - x (121 BPM)"), S("C - x (122 BPM)"), S("D - x (123 BPM)"), S("E - x (124 BPM)")),
        G("M", "Q", OffOpt(), S("F - x (90 BPM)"), S("G - y (91 BPM)")),
        G("M", "R", OffOpt(), S("H - z (80 BPM)"))));

    private static SongKey K(SongLibrary lib, string primary) => lib.Songs.First(s => s.Parsed.Primary == primary).Key;

    // every song mixes with P's last: BPM within 10 and key 8B
    private static SongLibrary Compat() => Lib(Mod("M",
        G("M", "P", OffOpt(), S("A - x (120 BPM) [8B]"), S("B - x (121 BPM) [8B]")),
        G("M", "Q", OffOpt(), S("F - x (118 BPM) [8B]"), S("G - x (119 BPM) [8B]")),
        G("M", "R", OffOpt(), S("H - x (122 BPM) [8B]"))));

    private static (LibraryViewModel Vm, SongLibrary Lib) Rig(params string[] open)
    {
        var vm = new LibraryViewModel(_ => { });
        foreach (var f in open) vm.ToggleFolder("M/" + f);
        return (vm, Library());
    }

    private static string Folders(LibraryViewModel vm, SongLibrary lib) =>
        string.Join(" ", vm.FolderRows(lib).Where(r => r.IsFolder).Select(r => r.FolderKey[2..] + (r.Open ? "+" : "-")));

    private static bool AllClosed(IReadOnlyList<LibraryRow> rows) => rows.All(r => r.IsFolder && !r.Open);

    [Fact] // [AC-shift-select-mini-mode-16]
    public void CollapseAll_ClosesEveryOpenFolder()
    {
        var (vm, lib) = Rig("P", "Q");
        Assert.True(vm.AnyFolderOpen(lib));
        Assert.Contains(vm.FolderRows(lib), r => r.Song != null);
        vm.CollapseAll(lib);
        var rows = vm.FolderRows(lib);
        Assert.Equal(3, rows.Count);
        Assert.True(AllClosed(rows));
        Assert.False(vm.AnyFolderOpen(lib));
    }

    [Fact] // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-58][EDGE-shift-select-mini-mode-61][EDGE-shift-select-mini-mode-65]
    public void CollapseAll_NothingOpen_NoOp_CacheKept_ElseRebuiltOnce()
    {
        var (vm, lib) = Rig();
        Assert.False(vm.AnyFolderOpen(lib));
        var before = vm.FolderRows(lib);
        vm.CollapseAll(lib);
        Assert.Same(before, vm.FolderRows(lib));

        vm.ToggleFolder("M/P");
        var open = vm.FolderRows(lib);
        vm.CollapseAll(lib);
        var after = vm.FolderRows(lib);
        Assert.NotSame(open, after);
        Assert.Same(after, vm.FolderRows(lib));

        vm.ToggleFolder("M/Gone");                    // a folder that no longer exists: nothing shown open
        Assert.False(vm.AnyFolderOpen(lib));
        vm.CollapseAll(lib);
        Assert.False(vm.AnyFolderOpen(lib));
        Assert.Equal(after.Select(r => (r.FolderKey, r.Open)), vm.FolderRows(lib).Select(r => (r.FolderKey, r.Open)));
    }

    [Fact] // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-59][EDGE-shift-select-mini-mode-70][EDGE-shift-select-mini-mode-72]
    public void CollapseAll_WhileFiltering_ClosesShownFolders_UntilFilterChanges()
    {
        var (vm, lib) = Rig("P");
        vm.SetName("A");
        Assert.Equal("P+", Folders(vm, lib));
        Assert.True(vm.AnyFolderOpen(lib));
        vm.CollapseAll(lib);
        Assert.Equal("P-", Folders(vm, lib));
        Assert.False(vm.AnyFolderOpen(lib));
        vm.SetSort(SongSort.Bpm, true);               // not a filter change
        Assert.Equal("P-", Folders(vm, lib));
        vm.SetName("B");
        vm.SetName("A");
        Assert.Equal("P+", Folders(vm, lib));         // the DJ changed the filter: matches open again
        vm.CollapseAll(lib);
        vm.ClearFilters();
        Assert.Equal("P- Q- R-", Folders(vm, lib));   // the collapse closed the hand-opened P too

        var (fresh, lib2) = Rig();
        fresh.SetName("A");
        Assert.True(fresh.AnyFolderOpen(lib2));       // matches start open
    }

    [Fact] // [EDGE-shift-select-mini-mode-69]
    public void ToggleFolder_WhileFiltering_ClosesVisibly_LeavesHandOpened()
    {
        var (vm, lib) = Rig("P");
        vm.SetArtist("x");
        Assert.Equal("P+ Q+", Folders(vm, lib));
        vm.ToggleFolder("M/Q");
        Assert.Equal("P+ Q-", Folders(vm, lib));
        Assert.DoesNotContain(vm.FolderRows(lib), r => r.FolderKey == "M/Q" && r.Song != null);
        Assert.True(vm.AnyFolderOpen(lib));
        vm.ToggleFolder("M/Q");
        Assert.Equal("P+ Q+", Folders(vm, lib));
        vm.ToggleFolder("M/Q");
        vm.ClearFilters();
        Assert.Equal("P+ Q- R-", Folders(vm, lib));   // as opened before the filter
    }

    [Fact] // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-59][EDGE-shift-select-mini-mode-69][EDGE-shift-select-mini-mode-70][EDGE-shift-select-mini-mode-71][EDGE-shift-select-mini-mode-73]
    public void QaFlow_AutoFilterAfterAdd_CollapseAndCloseWork()
    {
        var lib = Compat();
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        vm.UseQueueState(true, Configuration.DefaultCompatibleEnergyRange, 0, false);
        vm.ToggleFolder("M/P");
        vm.AddFolder(lib, "M/P");
        Assert.True(vm.Filter.IsActive);
        Assert.Equal("P+ Q+ R+", Folders(vm, lib));
        Assert.True(vm.AnyFolderOpen(lib));
        vm.CollapseAll(lib);
        Assert.Equal("P- Q- R-", Folders(vm, lib));
        Assert.False(vm.AnyFolderOpen(lib));
        vm.AddFolder(lib, "M/Q");                     // the auto filter again: closed folders stay closed
        Assert.Equal("P- Q- R-", Folders(vm, lib));
        Assert.False(vm.AnyFolderOpen(lib));

        edits.Clear();
        vm.AddAllShown(lib);                          // closed folders still count as shown
        var added = Assert.IsType<EditCommand.AddToQueue>(Assert.Single(edits));
        Assert.Equal(lib.Songs.Select(x => x.Key).OrderBy(k => k.ToString()), added.Keys.OrderBy(k => k.ToString()));

        vm.SetName("x");
        vm.SetName("");                               // the DJ changed the filter: matches open again
        Assert.Equal("P+ Q+ R+", Folders(vm, lib));
        vm.ToggleFolder("M/Q");
        Assert.Equal("P+ Q- R+", Folders(vm, lib));
        Assert.True(vm.AnyFolderOpen(lib));
        vm.ToggleFolder("M/P");                       // first click of a double-click while filtering
        vm.AddFolder(lib, "M/P");
        Assert.Equal("P- Q- R+", Folders(vm, lib));
        vm.ClearFilters();
        Assert.Equal("P- Q- R-", Folders(vm, lib));   // the collapse cleared the hand-opened P

        var other = new LibraryViewModel(_ => { });
        other.UseQueueState(true, Configuration.DefaultCompatibleEnergyRange, 0, false);
        other.ToggleFolder("M/P");
        other.AddFolder(lib, "M/P");
        other.ToggleFolder("M/Q");
        other.ClearFilters();
        Assert.Equal("P+ Q- R-", Folders(other, lib));
    }

    [Fact] // [EDGE-shift-select-mini-mode-60]
    public void CollapseAll_KeepsSelection_AnchorBackWhenReopened()
    {
        var (vm, lib) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.CollapseAll(lib);
        Assert.Contains(K(lib, "B"), vm.Selected);
        Assert.Equal(1, vm.SelectedShown(lib));
        vm.ToggleFolder("M/P");
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "B", "C", "D" }, Sel(vm, lib));

        var (f, lib2) = Rig();
        f.SetArtist("x");
        f.ToggleSelected(K(lib2, "B"), false);
        f.ToggleFolder("M/P");                        // closed while filtering: the anchor is hidden
        f.SelectRange(lib2, K(lib2, "C"));
        Assert.Equal(new[] { "B", "C" }, Sel(f, lib2));
        f.ToggleFolder("M/P");
        f.SelectRange(lib2, K(lib2, "E"));
        Assert.Equal(new[] { "B", "C", "D", "E" }, Sel(f, lib2));
    }

    private static string[] Sel(LibraryViewModel vm, SongLibrary lib) =>
        lib.Songs.Where(s => vm.Selected.Contains(s.Key)).Select(s => s.Parsed.Primary).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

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

    [Fact] // [EDGE-shift-select-mini-mode-70]
    public void AutoFilterCompatible_KeepsClosed_ManualReopens()
    {
        var lib = Compat();
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(lib, 120, "8B", null, Configuration.DefaultCompatibleEnergyRange);
        vm.CollapseAll(lib);
        vm.FilterCompatible(lib, 120, "8B", null, Configuration.DefaultCompatibleEnergyRange, reopen: false);   // a queue right-click
        Assert.Equal("P- Q- R-", Folders(vm, lib));
        vm.FilterCompatible(lib, 120, "8B", null, Configuration.DefaultCompatibleEnergyRange);                  // the menu item
        Assert.Equal("P+ Q+ R+", Folders(vm, lib));
    }

    [Fact] // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-58][EDGE-shift-select-mini-mode-62][EDGE-shift-select-mini-mode-63][EDGE-shift-select-mini-mode-64]
    public void DrawLibrary_CollapseAllButton_RightOfAddAllShown()
    {
        var src = Src("MainWindow.cs");
        var lib = Method(src, "private void DrawLibrary(");
        int at = Needle.At(lib, "library.AddAllShown(s.Library)");
        foreach (var line in new[]
                 {
                     "sortButtonWidth = ImGui.GetItemRectSize().X;",   // [rev 7] the pair: Penumbra order, then collapse all
                     "ImGui.SameLine();",
                     "ImGui.BeginDisabled(!library.AnyFolderOpen(s.Library));",
                     "ImGui.PushID(\"collapse-folders\");",
                     "if (ImGuiComponents.IconButton(FontAwesomeIcon.AngleDoubleUp)) library.CollapseAll(s.Library);",
                     "ImGui.PopID();",
                     "ImGui.EndDisabled();",
                     "if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Main.CollapseFoldersTip);",
                     "collapseButtonWidth = ImGui.GetItemRectSize().X;",
                 })
            at = Needle.At(lib, line, at);
        Assert.True(at < Needle.At(lib, "BeginTable(\"##songs\""));
        Assert.Contains("private float collapseButtonWidth = 24;", src);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"\.CollapseAll\("));
        var wrap = Method(src, "private static void RightAlignOrWrap(float width)");
        Assert.True(Needle.At(wrap, "ImGui.SameLine();") < Needle.At(wrap, "if (ImGui.GetContentRegionAvail().X < width) ImGui.NewLine();"));
        Assert.True(Needle.At(wrap, "ImGui.NewLine();") < Needle.At(wrap, "Math.Max("));
        Assert.Contains("Math.Max(", Method(src, "private static void RightAlign(float width)"));
        var vmSrc = Src("LibraryViewModel.cs");
        var collapse = Method(vmSrc, "public void CollapseAll(SongLibrary library)");
        foreach (var untouched in new[] { "selected", "anchor", "DragKeys" }) Assert.DoesNotContain(untouched, collapse);

        var changed = Method(vmSrc, "private void FilterChanged(bool reopen = true)");
        Assert.Contains("version++;", changed);
        Assert.Contains("if (reopen) filterClosed.Clear();", changed);
        foreach (var setter in new[] { "public void SetName(", "public void SetArtist(", "public void SetBpm(", "public void SetEnergy(", "public void SetGroup(", "public void SetCompatible(", "public void ToggleKey(", "public void ClearFilters()", "public void FilterCompatible(" })
            Assert.Contains("FilterChanged(", Method(vmSrc, setter));
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(vmSrc, @"version\+\+").Count);
        Assert.Contains("version++", Method(vmSrc, "public void SetSort("));
        Assert.Contains("version++", Method(vmSrc, "public void UseOverrides("));
        Assert.Contains("public void FilterCompatible(SongLibrary library, int? bpm, string? code, int? energy, int range, bool reopen = true)", vmSrc);
        Assert.Contains("FilterChanged(reopen);", Method(vmSrc, "public void FilterCompatible("));
        Assert.Contains("reopen: false", Method(vmSrc, "private void AfterAdd("));
        int uses = Directory.EnumerateFiles(PlayEmoteTests.SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Sum(file => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), "reopen: false").Count);
        Assert.Equal(2, uses);   // the two automatic Filter compatibles: after an add, and on a queue right-click
        Assert.Contains("if (queue.RightClick(row, s.AutoFilterCompatible)) library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange, reopen: false);", src);
        Assert.Contains("library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange); queue.CloseMenu();", src);   // the menu item is the DJ's own: reopens
        Assert.Contains("private bool Filtering => Filter.IsActive;", vmSrc);
        foreach (var m in new[] { "public void ToggleFolder(", "public void CollapseAll(SongLibrary library)", "public IReadOnlyList<LibraryRow> FolderRows(" })
        {
            var body = Method(vmSrc, m);
            Assert.Contains("Filtering", body);
            Assert.DoesNotContain("Filter.IsActive", body);
        }
        Assert.Contains("bool filtering = Filtering;", Method(vmSrc, "public IReadOnlyList<LibraryRow> FolderRows("));
        Assert.Contains("filtering ? !filterClosed.Contains(key) : openFolders.Contains(key)", vmSrc);
    }
}
