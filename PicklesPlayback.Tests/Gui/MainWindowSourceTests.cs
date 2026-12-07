using System.Text.RegularExpressions;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Pins on MainWindow/Shiny layout that the view-model tests can't reach (ImGui needs a live frame).</summary>
public class MainWindowSourceTests
{
    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int next = src.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? src[start..] : src[start..next];
    }

    [Fact] // [AC-playback-plugin-19][AC-playback-plugin-24][EDGE-playback-plugin-113]
    public void QueueTable_TristateSort_NoSavedSettings_ActionsNoSort()
    {
        var src = Src("MainWindow.cs");
        int table = src.IndexOf("BeginTable(\"##queue\", 6", StringComparison.Ordinal);
        Assert.True(table > 0);
        var flags = src[src.LastIndexOf("var flags", table, StringComparison.Ordinal)..table];
        foreach (var f in new[] { "Sortable", "SortTristate", "NoSavedSettings" }) Assert.Contains("ImGuiTableFlags." + f, flags);
        int song = src.IndexOf("TableSetupColumn(\"Song\"", table, StringComparison.Ordinal);
        int key = src.IndexOf("TableSetupColumn(\"Key\"", table, StringComparison.Ordinal);
        int bpm = src.IndexOf("TableSetupColumn(\"BPM\", ImGuiTableColumnFlags.WidthFixed, ColumnWidth(\"BPM\", \"000\"), (uint)SongSort.Bpm)", table, StringComparison.Ordinal);
        int len = src.IndexOf("TableSetupColumn(\"Length\"", table, StringComparison.Ordinal);
        int act = src.IndexOf("TableSetupColumn(\"##actions\", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort", table, StringComparison.Ordinal);
        Assert.True(song < key && key < bpm && bpm < len && len < act, "column order");
        var row = Method(src, "private void DrawQueueRow");
        Assert.Contains("if (row.Bpm is { } bpm) ImGui.TextColored(p.TextDim, bpm.ToString());", row);
        Assert.Contains("else ImGui.Dummy(", row);   // blank cells still take the right-click
        Assert.Equal(5, Regex.Matches(row, @"IsItemClicked\(ImGuiMouseButton\.Right\)\) queue\.OpenMenu\(row\.EntryId\)").Count);
    }

    [Fact] // [AC-playback-plugin-24]
    public void QueueMenu_OpenedAndDrawnAfterEndTable()
    {
        var src = Src("MainWindow.cs");
        int table = src.IndexOf("BeginTable(\"##queue\"", StringComparison.Ordinal);
        int end = src.IndexOf("ImGui.EndTable();", table, StringComparison.Ordinal);
        Assert.True(src.IndexOf("DrawQueueMenu(s);", table, StringComparison.Ordinal) > end);
        var menu = Method(src, "private void DrawQueueMenu");
        Assert.True(menu.IndexOf("TakeMenuRequest()", StringComparison.Ordinal) < menu.IndexOf("OpenPopup(\"##qmenu\")", StringComparison.Ordinal));
        Assert.Contains("BeginPopup(\"##qmenu\")", menu);
        Assert.Contains("\"Delete\"", menu);
        Assert.Contains("\"Filter compatible\"", menu);
    }

    [Fact] // [AC-playback-plugin-26]
    public void LibraryMenu_DrawnAfterClipperAndTable()
    {
        var src = Src("MainWindow.cs");
        int clip = src.IndexOf("clipper.Destroy();", StringComparison.Ordinal);
        int end = src.IndexOf("ImGui.EndTable();", clip, StringComparison.Ordinal);
        int menu = src.IndexOf("DrawLibraryMenu(s);", clip, StringComparison.Ordinal);
        Assert.True(clip > 0 && clip < end && end < menu);
        var body = Method(src, "private void DrawLibraryMenu");
        Assert.Contains("OpenPopup(\"##libmenu\")", body);
        Assert.Contains("BeginPopup(\"##libmenu\")", body);
        Assert.Contains("\"Queue at end\"", body);
        Assert.Contains("\"Queue next\"", body);
    }

    [Fact] // [AC-playback-plugin-26][AC-playback-plugin-27]
    public void SongAndFolderRows_RightClickOpensMenu_DoubleClickAddsAtEnd()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(folder);", src);
        Assert.Contains("if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(new LibraryRow(", src);
        Assert.Contains("if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) library.Add(song.Key);", src);
    }

    [Fact] // [AC-playback-plugin-24][AC-playback-plugin-26]
    public void RowTooltips_SayRightClickForMore()
    {
        Assert.Equal(3, Regex.Matches(Src("MainWindow.cs"), "Right-click for more\\.").Count);
    }

    [Fact] // [AC-playback-plugin-1]
    public void MainWindow_NoGradientTitleBand()
    {
        Assert.DoesNotContain("GradientHeader", Src("MainWindow.cs"));
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-18][EDGE-playback-plugin-140]
    public void LibraryTable_NoSavedSettings_FixedNoResizeKeyBpmLength()
    {
        var src = Src("MainWindow.cs");
        int table = src.IndexOf("BeginTable(\"##songs\", 5", StringComparison.Ordinal);
        Assert.Contains("ImGuiTableFlags.NoSavedSettings", src[src.LastIndexOf("var flags", table, StringComparison.Ordinal)..table]);
        Assert.Contains("const ImGuiTableColumnFlags Fixed = ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize;", src);
        foreach (var c in new[] { "Key", "BPM", "Energy", "Length" }) Assert.Contains($"TableSetupColumn(\"{c}\", Fixed,", src);
    }

    [Fact] // [AC-playback-plugin-3][EDGE-playback-plugin-144]
    public void LibraryFilters_NoPlaylistCombo()
    {
        var src = Src("MainWindow.cs");
        Assert.DoesNotContain("\"##group\"", src);
        Assert.DoesNotContain("SetGroup(", src);
        Assert.DoesNotContain("All playlists", src);
    }

    [Fact] // [AC-playback-plugin-28][EDGE-playback-plugin-143]
    public void Transport_BelowSongInfo_NoTextTransportButtons()
    {
        var src = Src("MainWindow.cs");
        var now = Method(src, "private void DrawNowPlaying");
        int warn = now.IndexOf("vm.Warnings.Take(2)", StringComparison.Ordinal);
        int transport = now.IndexOf("Shiny.Transport(", StringComparison.Ordinal);
        int settings = now.IndexOf("openSettings()", StringComparison.Ordinal);
        Assert.True(warn > 0 && warn < transport && transport < settings);
        foreach (var call in new[] { "queue.Previous(s)", "queue.Next(s)", "queue.PressCenter(s)", "Math.Min(vm.Warnings.Count, 2)" }) Assert.Contains(call, now);
        foreach (var icon in new[] { "StepBackward", "StepForward", "FontAwesomeIcon.Stop" }) Assert.DoesNotContain(icon, src);
        Assert.DoesNotContain("FontAwesomeIcon.Play", now);
    }

    [Fact] // [AC-playback-plugin-28]
    public void ShinyTransport_InvisibleButtonsWithTooltips_DrawListOnly()
    {
        var shiny = Src("Shiny.cs");
        var t = shiny[shiny.IndexOf("public static TransportHit Transport(", StringComparison.Ordinal)..];
        t = t[..t.IndexOf("\n    }\n", StringComparison.Ordinal)];
        foreach (var s in new[] { "Hit(\"##prev\"", "Hit(\"##next\"", "Hit(\"##center\"", "\"Previous song\"", "\"Next song\"", "\"Stop\" : \"Play\"",
                                  "AllowWhenDisabled", "BeginDisabled(!enabled)", "return clicked && enabled" })
            Assert.Contains(s, t);
        Assert.DoesNotContain("ImGui.Button(", t);
        Assert.DoesNotContain("IconButtonWithText(", t);
    }

    [Fact] // [AC-energy-score-7]
    public void MainWindow_EnergyColumnsAndFilter()
    {
        var src = Src("MainWindow.cs");
        foreach (var t in new[] { "##songs", "##queue" })
        {
            int table = src.IndexOf($"BeginTable(\"{t}\"", StringComparison.Ordinal);
            int bpm = src.IndexOf("TableSetupColumn(\"BPM\"", table, StringComparison.Ordinal);
            int energy = src.IndexOf("TableSetupColumn(\"Energy\"", table, StringComparison.Ordinal);
            int len = src.IndexOf("TableSetupColumn(\"Length\"", table, StringComparison.Ordinal);
            Assert.True(bpm < energy && energy < len, t);
            Assert.Contains("ColumnWidth(\"Energy\", \"10\"), (uint)SongSort.Energy)", src[energy..len]);
        }
        var lib = Method(src, "private void DrawLibrary(");
        Assert.True(lib.IndexOf("library.UseOverrides(s.Energies);") < lib.IndexOf("library.Rows(s.Library)"));
        int bpmmax = lib.IndexOf("\"##bpmmax\""), emin = lib.IndexOf("\"##emin\""), emax = lib.IndexOf("\"##emax\"");
        Assert.True(bpmmax < emin && emin < emax);
        Assert.Contains("library.SetEnergy(emin, emax);", lib);
        // Folder rows step over every column: Song, Key, BPM, Energy, Length.
        Assert.Equal(5, Regex.Matches(Method(src, "private void DrawFolderRow("), @"ImGui\.TableNextColumn\(\);").Count);
    }

    [Fact] // [AC-energy-score-8]
    public void MainWindow_EnergyMenus()
    {
        var src = Src("MainWindow.cs");
        var menu = Method(src, "private static (int? Energy, bool Picked)? EnergyMenu(");
        Assert.Contains("ImGui.BeginMenu(label + \"###energy\")", menu);
        // A folder's menu says how many songs it changes, like "Queue at end (N songs)".
        Assert.Contains("EnergyMenu(LibraryViewModel.MenuLabel(\"Energy\", n), library.MenuHasOverride(s.Library))", Method(src, "private void DrawLibraryMenu("));
        Assert.Contains("for (int e = 1; e <= 10; e++)", menu);
        Assert.Contains("ImGui.MenuItem(\"Clear my energy\", \"\", false, hasOverride)", menu);
        Assert.Contains("library.SetMenuEnergy(s.Library, pick.Energy)", Method(src, "private void DrawLibraryMenu("));
        Assert.Contains("EnergyMenu(\"Energy\", row.EnergyOverridden) is { } pick) { queue.SetEnergy(row, pick.Energy);", Method(src, "private void DrawQueueMenu("));
    }

    [Fact] // [AC-energy-score-9]
    public void MainWindow_EnergyLineBeforeQueueTable()
    {
        var q = Method(Src("MainWindow.cs"), "private void DrawQueue(");
        int saved = q.IndexOf("DrawSavedQueues(s);"), msg = q.IndexOf("QueueViewModel.MessageText(s)"),
            line = q.IndexOf("Shiny.EnergyLine(p, queue.EnergyLayout(s, ImGui.GetContentRegionAvail().X, EnergyLineHeight), EnergyLineHeight);"), table = q.IndexOf("BeginTable(\"##queue\"");
        Assert.True(saved < msg && msg < line && line < table);
        var shiny = Src("Shiny.cs");
        Assert.Contains("public static void EnergyLine(ThemePalette p, EnergyShapeLayout layout, float height)", shiny);
        Assert.Contains("EnergyShape.Layout(energies, current, System.Numerics.Vector2.Zero, width, height)", Src("QueueViewModel.cs"));
        Assert.Contains("if (layout.IsHidden) return;", shiny);
    }
}
