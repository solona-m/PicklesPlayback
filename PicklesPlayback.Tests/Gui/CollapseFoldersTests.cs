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
        G("M", "Q", OffOpt(), S("F - y (90 BPM)"), S("G - y (91 BPM)")),
        G("M", "R", OffOpt(), S("H - z (80 BPM)"))));

    private static SongKey K(SongLibrary lib, string primary) => lib.Songs.First(s => s.Parsed.Primary == primary).Key;

    private static (LibraryViewModel Vm, SongLibrary Lib) Rig(params string[] open)
    {
        var vm = new LibraryViewModel(_ => { });
        foreach (var f in open) vm.ToggleFolder("M/" + f);
        return (vm, Library());
    }

    private static bool AllClosed(IReadOnlyList<LibraryRow> rows) => rows.All(r => r.IsFolder && !r.Open);

    [Fact] // [AC-shift-select-mini-mode-16]
    public void CollapseAll_ClosesEveryOpenFolder()
    {
        var (vm, lib) = Rig("P", "Q");
        Assert.True(vm.AnyFolderOpen);
        Assert.Contains(vm.FolderRows(lib), r => r.Song != null);
        vm.CollapseAll();
        var rows = vm.FolderRows(lib);
        Assert.Equal(3, rows.Count);
        Assert.True(AllClosed(rows));
        Assert.False(vm.AnyFolderOpen);
    }

    [Fact] // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-58][EDGE-shift-select-mini-mode-61][EDGE-shift-select-mini-mode-65]
    public void CollapseAll_NothingOpen_NoOp_CacheKept_ElseRebuiltOnce()
    {
        var (vm, lib) = Rig();
        Assert.False(vm.AnyFolderOpen);
        var before = vm.FolderRows(lib);
        vm.CollapseAll();
        Assert.Same(before, vm.FolderRows(lib));

        vm.ToggleFolder("M/P");
        var open = vm.FolderRows(lib);
        vm.CollapseAll();
        var after = vm.FolderRows(lib);
        Assert.NotSame(open, after);
        Assert.Same(after, vm.FolderRows(lib));

        vm.ToggleFolder("M/Gone");                    // a folder that no longer exists
        Assert.True(vm.AnyFolderOpen);
        vm.CollapseAll();
        Assert.False(vm.AnyFolderOpen);
        Assert.Equal(after.Select(r => (r.FolderKey, r.Open)), vm.FolderRows(lib).Select(r => (r.FolderKey, r.Open)));
    }

    [Fact] // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-59][EDGE-shift-select-mini-mode-69]
    public void CollapseAll_WhileFiltering_MatchingFoldersStayOpenUntilCleared()
    {
        var (vm, lib) = Rig("P");
        vm.SetName("A");
        Assert.Contains(vm.FolderRows(lib), r => r.FolderKey == "M/P" && r.IsFolder && r.Open);
        vm.CollapseAll();
        Assert.Contains(vm.FolderRows(lib), r => r.FolderKey == "M/P" && r.IsFolder && r.Open);   // the filter keeps it open
        Assert.False(vm.AnyFolderOpen);
        vm.ClearFilters();
        Assert.True(AllClosed(vm.FolderRows(lib)));

        var (filtered, lib2) = Rig();
        filtered.SetName("A");
        Assert.False(filtered.AnyFolderOpen);
        Assert.Contains(filtered.FolderRows(lib2), r => r.FolderKey == "M/P" && r.Open);
        filtered.ToggleFolder("M/P");                 // clicking a folder the filter shows open: no visible change
        Assert.True(filtered.AnyFolderOpen);
        Assert.Contains(filtered.FolderRows(lib2), r => r.FolderKey == "M/P" && r.IsFolder && r.Open);
        filtered.CollapseAll();
        Assert.False(filtered.AnyFolderOpen);
    }

    [Fact] // [EDGE-shift-select-mini-mode-60]
    public void CollapseAll_KeepsSelection_AnchorBackWhenReopened()
    {
        var (vm, lib) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.CollapseAll();
        Assert.Contains(K(lib, "B"), vm.Selected);
        Assert.Equal(1, vm.SelectedShown(lib));
        vm.ToggleFolder("M/P");
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "B", "C", "D" }, lib.Songs.Where(s => vm.Selected.Contains(s.Key)).Select(s => s.Parsed.Primary).OrderBy(x => x, StringComparer.Ordinal));
    }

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

    [Fact] // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-58][EDGE-shift-select-mini-mode-62][EDGE-shift-select-mini-mode-63][EDGE-shift-select-mini-mode-64]
    public void DrawLibrary_CollapseAllButton_RightOfAddAllShown()
    {
        var src = Src("MainWindow.cs");
        var lib = Method(src, "private void DrawLibrary(");
        int at = Needle.At(lib, "library.AddAllShown(s.Library)");
        foreach (var line in new[]
                 {
                     "RightAlignOrWrap(collapseButtonWidth);",
                     "ImGui.BeginDisabled(!library.AnyFolderOpen);",
                     "ImGui.PushID(\"collapse-folders\");",
                     "if (ImGuiComponents.IconButton(FontAwesomeIcon.AngleDoubleUp)) library.CollapseAll();",
                     "ImGui.PopID();",
                     "ImGui.EndDisabled();",
                     "if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Main.CollapseFoldersTip);",
                     "collapseButtonWidth = ImGui.GetItemRectSize().X;",
                 })
            at = Needle.At(lib, line, at);
        Assert.True(at < Needle.At(lib, "BeginTable(\"##songs\""));
        Assert.Contains("private float collapseButtonWidth = 24;", src);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"\.CollapseAll\(\)"));
        var wrap = Method(src, "private static void RightAlignOrWrap(float width)");
        Assert.True(Needle.At(wrap, "ImGui.SameLine();") < Needle.At(wrap, "if (ImGui.GetContentRegionAvail().X < width) ImGui.NewLine();"));
        Assert.True(Needle.At(wrap, "ImGui.NewLine();") < Needle.At(wrap, "Math.Max("));
        Assert.Contains("Math.Max(", Method(src, "private static void RightAlign(float width)"));
        var collapse = Method(Src("LibraryViewModel.cs"), "public void CollapseAll()");
        foreach (var untouched in new[] { "selected", "anchor", "DragKeys" }) Assert.DoesNotContain(untouched, collapse);
    }
}
