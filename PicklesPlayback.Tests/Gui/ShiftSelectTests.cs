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

/// <summary>Shift-click selects every shown song from the last one selected.</summary>
public class ShiftSelectTests
{
    // P: A..E, Q: F G, R: H
    private static SongLibrary Library() => Lib(Mod("M",
        G("M", "P", OffOpt(), S("A - x (120 BPM)"), S("B - x (121 BPM)"), S("C - x (122 BPM)"), S("D - x (123 BPM)"), S("E - x (124 BPM)")),
        G("M", "Q", OffOpt(), S("F - y (90 BPM)"), S("G - y (91 BPM)")),
        G("M", "R", OffOpt(), S("H - z (80 BPM)"))));

    private static SongKey K(SongLibrary lib, string primary) => lib.Songs.First(s => s.Parsed.Primary == primary).Key;

    private static string[] Sel(LibraryViewModel vm, SongLibrary lib) =>
        lib.Songs.Where(s => vm.Selected.Contains(s.Key)).Select(s => s.Parsed.Primary).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private static (LibraryViewModel Vm, SongLibrary Lib, List<EditCommand> Edits) Rig(params string[] open)
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        foreach (var f in open) vm.ToggleFolder("M/" + f);
        return (vm, Library(), edits);
    }

    [Fact] // [AC-shift-select-mini-mode-1][EDGE-shift-select-mini-mode-1]
    public void ShiftClick_SelectsEverySongBetweenAnchorAndClicked_BothDirections()
    {
        var (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "B", "C", "D" }, Sel(vm, lib));

        var (up, lib2, _) = Rig("P");
        up.ToggleSelected(K(lib2, "D"), false);
        up.SelectRange(lib2, K(lib2, "B"));
        Assert.Equal(new[] { "B", "C", "D" }, Sel(up, lib2));
    }

    [Fact] // [AC-shift-select-mini-mode-1]
    public void ShiftClick_KeepsEarlierSelection()
    {
        var (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "A"), true);
        vm.ToggleSelected(K(lib, "C"), true);   // anchor C
        vm.SelectRange(lib, K(lib, "E"));
        Assert.Equal(new[] { "A", "C", "D", "E" }, Sel(vm, lib));
        Assert.Equal(4, vm.SelectedShown(lib));
    }

    [Fact] // [AC-shift-select-mini-mode-2]
    public void PlainAndCtrlClick_Unchanged_ShiftNoLongerToggles()
    {
        var (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "A"), true);
        vm.ToggleSelected(K(lib, "B"), false);   // plain: only B
        Assert.Equal(new[] { "B" }, Sel(vm, lib));
        vm.ToggleSelected(K(lib, "B"), false);   // plain again: cleared
        Assert.Empty(Sel(vm, lib));
        vm.ToggleSelected(K(lib, "C"), true);
        vm.ToggleSelected(K(lib, "D"), true);
        vm.ToggleSelected(K(lib, "C"), true);    // Ctrl toggles
        Assert.Equal(new[] { "D" }, Sel(vm, lib));
        vm.SelectRange(lib, K(lib, "D"));        // Shift on a selected song keeps it
        Assert.Equal(new[] { "D" }, Sel(vm, lib));
    }

    [Fact] // [AC-shift-select-mini-mode-3][EDGE-shift-select-mini-mode-5]
    public void ShiftClick_NoAnchor_AddsOnlyClicked_SelectionStays()
    {
        var (vm, lib, _) = Rig("P");
        vm.SelectRange(lib, K(lib, "C"));
        Assert.Equal(new[] { "C" }, Sel(vm, lib));

        (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "A"), true);
        vm.ToggleSelected(K(lib, "B"), true);    // anchor B
        vm.ToggleSelected(K(lib, "B"), true);    // anchor deselected
        vm.SelectRange(lib, K(lib, "E"));
        Assert.Equal(new[] { "A", "E" }, Sel(vm, lib));

        (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "A"), true);
        vm.ToggleSelected(K(lib, "C"), true);    // anchor C
        vm.ToggleSelected(K(lib, "A"), true);    // a different song deselected
        vm.SelectRange(lib, K(lib, "E"));
        Assert.Equal(new[] { "C", "D", "E" }, Sel(vm, lib));

        (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.ToggleSelected(K(lib, "B"), false);   // plain click clears the sole song
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "D" }, Sel(vm, lib));
    }

    [Fact] // [EDGE-shift-select-mini-mode-2]
    public void ShiftClick_AcrossOpenFolders_SkipsFolderRows()
    {
        var (vm, lib, _) = Rig("P", "Q");
        vm.ToggleSelected(K(lib, "D"), false);
        vm.SelectRange(lib, K(lib, "F"));
        Assert.Equal(new[] { "D", "E", "F" }, Sel(vm, lib));
        Assert.Equal(3, vm.Selected.Count);
    }

    [Fact] // [EDGE-shift-select-mini-mode-3]
    public void ShiftClick_ClosedFolderBetween_NotSelected()
    {
        var (vm, lib, _) = Rig("P", "R");   // Q stays closed
        vm.ToggleSelected(K(lib, "E"), false);
        vm.SelectRange(lib, K(lib, "H"));
        Assert.Equal(new[] { "E", "H" }, Sel(vm, lib));
    }

    [Fact] // [AC-shift-select-mini-mode-3][EDGE-shift-select-mini-mode-4]
    public void ShiftClick_AnchorSelectedButHidden_AddsOnlyClicked()
    {
        // (a) hidden by a filter
        var (vm, lib, _) = Rig("P", "Q");
        vm.ToggleSelected(K(lib, "A"), false);
        vm.SetArtist("y");                       // only Q's songs show
        vm.SelectRange(lib, K(lib, "F"));
        Assert.Equal(new[] { "A", "F" }, Sel(vm, lib));
        vm.SelectRange(lib, K(lib, "G"));        // ranges from F now
        Assert.Equal(new[] { "A", "F", "G" }, Sel(vm, lib));

        // (b) its folder closed: folders start closed with no filter, so Rig opened P and Q first
        (vm, lib, _) = Rig("P", "Q");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.ToggleFolder("M/P");                  // close P
        vm.SelectRange(lib, K(lib, "F"));
        Assert.Equal(new[] { "B", "F" }, Sel(vm, lib));
        vm.ToggleFolder("M/P");
        vm.SelectRange(lib, K(lib, "D"));        // ranges from F, back up through E
        Assert.Equal(new[] { "B", "D", "E", "F" }, Sel(vm, lib));
    }

    [Fact] // [EDGE-shift-select-mini-mode-6]
    public void AnchorDropped_WhenSelectionConsumed()
    {
        // Add selected
        var (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.AddSelected(lib);
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "D" }, Sel(vm, lib));

        // a drop of the selection
        (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        var b = lib.Songs.First(s => s.Parsed.Primary == "B");
        vm.BeginDrag(lib, new LibraryRow(LibraryViewModel.FolderKeyOf(b.Key), b.Parsed.Base, 1, true, b));
        vm.HoverSlot(0);
        vm.MouseUp(lib, Array.Empty<QueueRow>(), true);
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "D" }, Sel(vm, lib));

        // menu Queue at end on the selection
        (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        b = lib.Songs.First(s => s.Parsed.Primary == "B");
        vm.OpenMenu(new LibraryRow(LibraryViewModel.FolderKeyOf(b.Key), b.Parsed.Base, 1, true, b));
        vm.QueueAtEnd(lib);
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "D" }, Sel(vm, lib));

        // ClearSelection
        (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.ClearSelection();
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "D" }, Sel(vm, lib));

        // pruned: a new library without the anchor song
        (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        var pruned = Lib(Mod("M", G("M", "P", OffOpt(), S("A - x (120 BPM)"), S("C - x (122 BPM)"), S("D - x (123 BPM)"))));
        vm.SelectRange(pruned, K(pruned, "D"));
        Assert.Equal(new[] { "D" }, Sel(vm, pruned));
    }

    [Fact] // [EDGE-shift-select-mini-mode-7]
    public void ShiftClick_OnAnchorOrSelected_StaysSelected()
    {
        var (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.SelectRange(lib, K(lib, "B"));
        Assert.Equal(new[] { "B" }, Sel(vm, lib));
        vm.SelectRange(lib, K(lib, "D"));
        vm.SelectRange(lib, K(lib, "C"));        // already selected: stays, and nothing is removed
        Assert.Equal(new[] { "B", "C", "D" }, Sel(vm, lib));
    }

    [Fact] // [EDGE-shift-select-mini-mode-9]
    public void ShiftClick_FollowsCurrentSort()
    {
        var (vm, lib, _) = Rig("P", "Q");
        vm.ToggleSelected(K(lib, "B"), false);
        vm.SetSort(SongSort.Bpm, true);          // within each folder: E D C B A, G F
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "B", "C", "D" }, Sel(vm, lib));
        vm.SelectRange(lib, K(lib, "G"));        // D, C, B, A then folder Q: G
        Assert.Equal(new[] { "A", "B", "C", "D", "G" }, Sel(vm, lib));
    }

    [Fact] // [EDGE-shift-select-mini-mode-10]
    public void ShiftClick_Chains_FromPreviousShiftTarget()
    {
        var (vm, lib, _) = Rig("P", "Q");
        vm.ToggleSelected(K(lib, "A"), false);
        vm.SelectRange(lib, K(lib, "B"));
        vm.ToggleSelected(K(lib, "A"), true);    // drop A: B (the last shift target) is still the anchor
        vm.SelectRange(lib, K(lib, "D"));
        Assert.Equal(new[] { "B", "C", "D" }, Sel(vm, lib));
        vm.SelectRange(lib, K(lib, "F"));
        Assert.Equal(new[] { "B", "C", "D", "E", "F" }, Sel(vm, lib));
    }

    [Fact] // [EDGE-shift-select-mini-mode-12]
    public void ShiftClick_IncludesFlaggedSongs()
    {
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("a"), S("dup"), S("dup"), S("z"))));
        var vm = new LibraryViewModel(_ => { });
        vm.ToggleFolder("M/P");
        var a = lib.Songs.First(s => s.Parsed.Primary == "a").Key;
        var z = lib.Songs.First(s => s.Parsed.Primary == "z").Key;
        vm.ToggleSelected(a, false);
        vm.SelectRange(lib, z);
        Assert.All(lib.Songs, s => Assert.Contains(s.Key, vm.Selected));
        Assert.Contains(lib.Songs, s => s.Flags.HasFlag(SongFlag.DuplicateName));
    }

    [Fact] // [EDGE-shift-select-mini-mode-13]
    public void ShiftClick_NewLibraryInstance_AnchorByValue()
    {
        var (vm, lib, _) = Rig("P");
        vm.ToggleSelected(K(lib, "B"), false);
        var rebuilt = Library();
        Assert.NotSame(lib, rebuilt);
        vm.SelectRange(rebuilt, K(rebuilt, "D"));
        Assert.Equal(new[] { "B", "C", "D" }, Sel(vm, rebuilt));

        (vm, lib, _) = Rig("P");                 // the anchor song gone from the new library
        vm.ToggleSelected(K(lib, "B"), false);
        var without = Lib(Mod("M", G("M", "P", OffOpt(), S("A - x (120 BPM)"), S("C - x (122 BPM)"), S("D - x (123 BPM)"))));
        vm.SelectRange(without, K(without, "D"));
        Assert.Equal(new[] { "D" }, Sel(vm, without));
    }

    [Fact] // [AC-shift-select-mini-mode-3]
    public void ShiftClick_SongNotShown_AddsItAndBecomesAnchor()
    {
        var (vm, lib, _) = Rig("P");             // Q closed: F isn't a shown row
        vm.ToggleSelected(K(lib, "A"), false);
        vm.SelectRange(lib, K(lib, "F"));
        Assert.Equal(new[] { "A", "F" }, Sel(vm, lib));
        vm.ToggleFolder("M/Q");
        vm.SelectRange(lib, K(lib, "G"));        // ranges from F: the anchor was set
        Assert.Equal(new[] { "A", "F", "G" }, Sel(vm, lib));
    }

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    [Fact] // [AC-shift-select-mini-mode-2][EDGE-shift-select-mini-mode-8][EDGE-shift-select-mini-mode-11]
    public void DrawSongRow_ShiftRanges_CtrlToggles_InsideDragGuard()
    {
        var src = Src("MainWindow.cs");
        int row = Needle.At(src, "private void DrawSongRow");
        int guard = Needle.At(src, "ImGuiSelectableFlags.AllowItemOverlap) && !library.Dragging && !overPreview)", row);
        int dbl = Needle.At(src, "if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) library.Add(lib, song.Key);", guard);
        int shift = Needle.At(src, "else if (ImGui.GetIO().KeyShift) library.SelectRange(lib, song.Key);", dbl);
        int ctrl = Needle.At(src, "else library.ToggleSelected(song.Key, ImGui.GetIO().KeyCtrl);", shift);
        Assert.True(ctrl < Needle.At(src, "\n        }\n", guard), "inside the Selectable block");
        Assert.DoesNotContain("KeyCtrl || ImGui.GetIO().KeyShift", src);
    }

    // Each language's names for the Ctrl and Shift keys, as its json already uses them.
    public static TheoryData<string, string, string> KeyNames => new()
    {
        { "en", "Ctrl", "Shift" }, { "ja", "Ctrl", "Shift" }, { "ko", "Ctrl", "Shift" }, { "ru", "Ctrl", "Shift" }, { "zh", "Ctrl", "Shift" },
        { "de", "Strg", "Umschalt" }, { "fr", "Ctrl", "Maj" }, { "es", "Ctrl", "Mayús" },
    };

    // The texts before Shift-click selected a run, which a translation must not keep.
    private static readonly Dictionary<string, string> OldRowTips = new()
    {
        ["de"] = "Strg- oder Umschalt-Klick wählt mehrere aus.",
        ["fr"] = "Ctrl+clic ou Maj+clic pour en sélectionner plusieurs.",
        ["es"] = "Usa Ctrl o Mayús al hacer clic para seleccionar varias.",
        ["ja"] = "Ctrl+クリックかShift+クリックで複数選択。",
        ["ko"] = "Ctrl 또는 Shift를 누른 채 클릭하면 여러 곡을 고릅니다.",
        ["ru"] = "Щёлкай с Ctrl или Shift, чтобы выбрать несколько.",
        ["zh"] = "按住 Ctrl 或 Shift 点击可多选。",
        ["en"] = "Ctrl- or Shift-click to select several.",
    };

    private static readonly Dictionary<string, string> OldTourBits = new()
    {
        ["de"] = "Mit Strg- oder Umschalt-Klick wählst du mehrere aus",
        ["fr"] = "Ctrl+clic ou Maj+clic pour en sélectionner plusieurs",
        ["es"] = "Usa Ctrl o Mayús al hacer clic",
        ["ja"] = "Ctrl+クリックかShift+クリックで複数選択し",
        ["ko"] = "Ctrl 또는 Shift를 누른 채 클릭해",
        ["ru"] = "Щёлкай с Ctrl или Shift, чтобы выбрать несколько",
        ["zh"] = "按住 Ctrl 或 Shift 点击可多选",
        ["en"] = "Ctrl- or Shift-click to select several",
    };

    [Theory] // [AC-shift-select-mini-mode-4]
    [MemberData(nameof(KeyNames))]
    public void SongTexts_NameCtrlAndShiftInEveryLanguage(string lang, string ctrl, string shift)
    {
        var json = LocalizationTests.Load(lang);
        foreach (var key in new[] { "Main.SongRowTip", "Tour.SongsBody" })
        {
            string msg = json[key].Message;
            Assert.Contains(ctrl, msg);
            Assert.Contains(shift, msg);
        }
        Assert.DoesNotContain(OldRowTips[lang], json["Main.SongRowTip"].Message);
        Assert.DoesNotContain(OldTourBits[lang], json["Tour.SongsBody"].Message);
    }
}
