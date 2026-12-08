using System.Text.RegularExpressions;
using PicklesPlayback.Gui;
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
        foreach (var f in new[] { "Sortable", "SortTristate", "NoSavedSettings", "Resizable", "BordersInnerV", "NoBordersInBody" })
            Assert.Contains("ImGuiTableFlags." + f, flags);   // [AC-columns-names-drag-1][EDGE-columns-names-drag-23]
        Assert.Contains("TableSetupColumn(\"##actions\", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort, 110);", src);
        Assert.DoesNotContain("NoResize", src[table..src.IndexOf("TableHeadersRow", table, StringComparison.Ordinal)]);   // no runaway Length| grip
        int song = src.IndexOf("TableSetupColumn(\"Song\"", table, StringComparison.Ordinal);
        int key = src.IndexOf("TableSetupColumn(\"Key\"", table, StringComparison.Ordinal);
        int bpm = src.IndexOf("TableSetupColumn(\"BPM\", ImGuiTableColumnFlags.WidthFixed, ColumnWidth(\"BPM\", \"000\"), (uint)SongSort.Bpm)", table, StringComparison.Ordinal);
        int len = src.IndexOf("TableSetupColumn(\"Length\"", table, StringComparison.Ordinal);
        int act = src.IndexOf("TableSetupColumn(\"##actions\", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort", table, StringComparison.Ordinal);
        Assert.True(song < key && key < bpm && bpm < len && len < act, "column order");
        var row = Method(src, "private void DrawQueueRow");
        Assert.Contains("if (row.Bpm is { } bpm) ImGui.TextColored(p.TextDim, bpm.ToString());", row);
        Assert.Contains("else ImGui.Dummy(", row);   // blank cells still take the right-click
        Assert.Equal(5, Regex.Matches(row, @"IsItemClicked\(ImGuiMouseButton\.Right\)\) QueueRightClick\(s, row\)").Count);   // [AC-compat-energy-playtime-5]
        Assert.DoesNotContain("queue.OpenMenu(", row);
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

    [Fact] // the clipper sizes the list from one row height: folder and song rows must match, or the last song is cut off
    public void LibraryRows_AllOneHeight_ClipperGivenIt()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("float rowHeight = Shiny.KeyChipHeight() + 2 * ImGui.GetStyle().CellPadding.Y;", src);
        Assert.Contains("clipper.Begin(folders.Count, rowHeight);", src);
        foreach (var m in new[] { "private void DrawFolderRow", "private void DrawSongRow" })
            Assert.Contains("ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);", Method(src, m));
        Assert.Contains("new Vector2(ImGui.CalcTextSize(text).X + 10, KeyChipHeight())", Method(Src("Shiny.cs"), "public static void KeyChip"));
    }

    [Fact] // [AC-playback-plugin-26][AC-playback-plugin-27]
    public void SongAndFolderRows_RightClickOpensMenu_DoubleClickAddsAtEnd()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(folder);", src);
        Assert.Contains("if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(new LibraryRow(", src);
        Assert.Contains("if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) library.Add(lib, song.Key);", src);
    }

    [Fact] // [AC-playback-plugin-24][AC-playback-plugin-26]
    public void RowTooltips_SayRightClickForMore()
    {
        Assert.Equal(2, Regex.Matches(Src("MainWindow.cs"), "Right-click for more\\.").Count);   // library folder and song rows
        Assert.EndsWith("Right-click for more.", QueueViewModel.RowHint(false));   // queue rows, setting off
    }

    [Fact] // [AC-playback-plugin-1]
    public void MainWindow_NoGradientTitleBand()
    {
        Assert.DoesNotContain("GradientHeader", Src("MainWindow.cs"));
    }

    [Fact] // [AC-playback-plugin-2][AC-playback-plugin-18][EDGE-playback-plugin-140][AC-columns-names-drag-1][EDGE-columns-names-drag-23]
    public void LibraryTable_ResizableHeaderOnly_FixedColumnsResizable()
    {
        var src = Src("MainWindow.cs");
        int table = src.IndexOf("BeginTable(\"##songs\", 5", StringComparison.Ordinal);
        var flags = src[src.LastIndexOf("var flags", table, StringComparison.Ordinal)..table];
        foreach (var f in new[] { "NoSavedSettings", "Resizable", "BordersInnerV", "NoBordersInBody", "SizingStretchProp", "Sortable" })
            Assert.Contains("ImGuiTableFlags." + f, flags);
        int headers = src.IndexOf("TableHeadersRow", table, StringComparison.Ordinal);
        var setup = src[table..headers];
        Assert.Contains("TableSetupColumn(\"Song\", ImGuiTableColumnFlags.WidthStretch", setup);
        Assert.Contains("const ImGuiTableColumnFlags Fixed = ImGuiTableColumnFlags.WidthFixed;", setup);
        foreach (var c in new[] { "Key", "BPM", "Energy", "Length" }) Assert.Contains($"TableSetupColumn(\"{c}\", Fixed, ColumnWidth(", setup);
        Assert.DoesNotContain("NoResize", setup);
    }

    [Fact] // [AC-playback-plugin-3][EDGE-playback-plugin-144]
    public void LibraryFilters_NoPlaylistCombo()
    {
        var src = Src("MainWindow.cs");
        Assert.DoesNotContain("\"##group\"", src);
        Assert.DoesNotContain("SetGroup(", src);
        Assert.DoesNotContain("All playlists", src);
    }

    [Fact]
    public void LibraryFilters_DividersBetweenBpmEnergyKeys()
    {
        var src = Src("MainWindow.cs");
        int bpm = src.IndexOf("ImGui.TextColored(p.TextDim, \"BPM\");", StringComparison.Ordinal);
        int first = src.IndexOf("Shiny.FilterDivider(p);", bpm, StringComparison.Ordinal);
        int emin = src.IndexOf("\"##emin\"", StringComparison.Ordinal);
        int energy = src.IndexOf("ImGui.TextColored(p.TextDim, \"Energy\");", StringComparison.Ordinal);
        int second = src.IndexOf("Shiny.FilterDivider(p);", energy, StringComparison.Ordinal);
        int keys = src.IndexOf("\"###keys\"", StringComparison.Ordinal);
        Assert.True(bpm > 0 && bpm < first && first < emin, "divider between BPM and energy");
        Assert.True(energy > emin && energy < second && second < keys, "divider between energy and keys");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(src, @"Shiny\.FilterDivider\(p\); ImGui\.SameLine\(\);").Count);
        var shiny = Src("Shiny.cs");
        var fn = shiny[shiny.IndexOf("public static void FilterDivider", StringComparison.Ordinal)..];
        fn = fn[..fn.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.Contains("ImGui.Dummy(", fn);   // reserves its width, so SameLine items don't overlap it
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

    // ------------------------------------------------------------------ feature tour

    [Fact] // [AC-feature-tour-1][AC-feature-tour-2][EDGE-feature-tour-24]
    public void MainWindow_MarksEveryTourTarget()
    {
        var src = Src("MainWindow.cs");
        foreach (var t in new[] { "NowPlaying", "Filters", "Songs", "Queue", "SavedQueues", "Settings" })
            Assert.Matches($@"(tour\.Mark|MarkItem)\(TourTarget\.{t}\b", src);
        var now = Method(src, "private void DrawNowPlaying(");
        Assert.Contains("{ ImGui.EndChild(); MarkItem(TourTarget.NowPlaying); return; }", now);
        int lastEnd = now.LastIndexOf("ImGui.EndChild();", StringComparison.Ordinal);
        Assert.True(now.IndexOf("MarkItem(TourTarget.NowPlaying);", lastEnd, StringComparison.Ordinal) > lastEnd);
        int cog = now.IndexOf("IconButtonWithText(FontAwesomeIcon.Cog, \"Settings\")", StringComparison.Ordinal);
        int mark = now.IndexOf("MarkItem(TourTarget.Settings);", StringComparison.Ordinal);
        Assert.True(cog > 0 && mark > cog && mark < now.IndexOf("settingsWidth =", StringComparison.Ordinal));
    }

    [Fact] // [AC-feature-tour-2]
    public void Marks_SongsAndQueue_SpanRowAndEnergyLine()
    {
        var src = Src("MainWindow.cs");
        var lib = Method(src, "private void DrawLibrary(");
        int songsTop = lib.IndexOf("var songsTop = ImGui.GetCursorScreenPos();", StringComparison.Ordinal);
        Assert.True(songsTop > 0 && songsTop < lib.IndexOf(" songs\")", StringComparison.Ordinal));
        int songsEnd = lib.LastIndexOf("ImGui.EndTable();", StringComparison.Ordinal);
        int songsMark = lib.IndexOf("tour.Mark(TourTarget.Songs, songsTop, ImGui.GetItemRectMax());", StringComparison.Ordinal);
        Assert.True(songsMark > songsEnd && songsMark < lib.IndexOf("DrawLibraryMenu(s);", StringComparison.Ordinal));
        int filtersTop = lib.IndexOf("var filtersTop = ImGui.GetCursorScreenPos();", StringComparison.Ordinal);
        Assert.True(filtersTop > 0 && filtersTop < lib.IndexOf("\"##name\"", StringComparison.Ordinal));
        Assert.True(lib.IndexOf("tour.Mark(TourTarget.Filters, filtersTop", StringComparison.Ordinal) > lib.IndexOf("ImGui.Button(\"Clear\")", StringComparison.Ordinal));

        var q = Method(src, "private void DrawQueue(");
        int queueTop = q.IndexOf("var queueTop = ImGui.GetCursorScreenPos();", StringComparison.Ordinal);
        Assert.True(queueTop > 0 && queueTop < q.IndexOf("Shiny.EnergyLine(", StringComparison.Ordinal));
        int table = q.IndexOf("BeginTable(\"##queue\"", StringComparison.Ordinal);
        var block = q[table..q.IndexOf("DrawQueueMenu(s);", StringComparison.Ordinal)];
        int qMark = block.IndexOf("tour.Mark(TourTarget.Queue, queueTop, ImGui.GetItemRectMax());", StringComparison.Ordinal);
        Assert.True(qMark > block.LastIndexOf("ImGui.EndTable();", StringComparison.Ordinal));
        Assert.True(block.LastIndexOf('}') > qMark);
        int savedTop = q.IndexOf("var savedTop = ImGui.GetCursorScreenPos();", StringComparison.Ordinal);
        int saved = q.IndexOf("DrawSavedQueues(s);", StringComparison.Ordinal);
        Assert.True(savedTop > 0 && savedTop < saved && q.IndexOf("tour.Mark(TourTarget.SavedQueues, savedTop", StringComparison.Ordinal) > saved);
    }

    [Fact] // [AC-feature-tour-1][EDGE-feature-tour-2][EDGE-feature-tour-3]
    public void Draw_SyncsTourBeforeContent()
    {
        var draw = Method(Src("MainWindow.cs"), "public override void Draw()");
        int sync = draw.IndexOf("tour.Sync(s.LibraryLoaded && s.Library.Songs.Count > 0, s.TourSeen);", StringComparison.Ordinal);
        int frame = draw.IndexOf("tour.BeginFrame();", StringComparison.Ordinal);
        int now = draw.IndexOf("DrawNowPlaying(s);", StringComparison.Ordinal);
        Assert.True(sync > 0 && frame > 0 && sync < now && frame < now);
    }

    [Fact] // [EDGE-feature-tour-12][EDGE-feature-tour-18]
    public void Draw_TourCardLast_NoEarlyReturnOnPanes()
    {
        var src = Src("MainWindow.cs");
        var draw = Method(src, "public override void Draw()");
        Assert.DoesNotMatch(@"BeginTable\(""##panes""[^;]*\)\)\s*return;", draw);
        int panesEnd = draw.LastIndexOf("ImGui.EndTable();", StringComparison.Ordinal);
        int card = draw.IndexOf("if (tour.Active) DrawTour();", StringComparison.Ordinal);
        Assert.True(card > panesEnd);
        Assert.Equal("}", draw[(card + "if (tour.Active) DrawTour();".Length)..].Trim());   // the last thing drawn
        var tour = Method(src, "private void DrawTour()");
        int fullMax = tour.IndexOf("var fullMax = fullMin + ImGui.GetWindowSize();", StringComparison.Ordinal);
        int begin = tour.IndexOf("BeginChild(\"##tour\"", StringComparison.Ordinal);
        Assert.True(fullMax > 0 && fullMax < begin);
        int push = tour.IndexOf("PushClipRect(fullMin, fullMax, false)", StringComparison.Ordinal);
        int spot = tour.IndexOf("Shiny.Spotlight(", StringComparison.Ordinal);
        int pop = tour.IndexOf("PopClipRect()", StringComparison.Ordinal);
        Assert.True(begin < push && push < spot && spot < pop);
        Assert.DoesNotContain("PushClipRect(winMin, winMax", src);
    }

    [Fact] // [AC-feature-tour-10]
    public void DrawTour_OpaqueBackground()
    {
        var tour = Method(Src("MainWindow.cs"), "private void DrawTour()");
        int push = tour.IndexOf("PushStyleColor(ImGuiCol.ChildBg, p.Surface with { W = 1f })", StringComparison.Ordinal);
        int begin = tour.IndexOf("BeginChild(\"##tour\"", StringComparison.Ordinal);
        int end = tour.LastIndexOf("ImGui.EndChild();", StringComparison.Ordinal);
        int pop = tour.LastIndexOf("ImGui.PopStyleColor();", StringComparison.Ordinal);
        Assert.True(push >= 0 && push < begin && end > begin && pop > end);
        // Drawn solid with a contrasting border, first thing inside the card, so the text sits on it.
        int card = tour.IndexOf("Shiny.TourCard(p, dl, cardMin, cardMin + ImGui.GetWindowSize());", StringComparison.Ordinal);
        Assert.True(card > begin && card < tour.IndexOf("tour.Counter", StringComparison.Ordinal));
        var shiny = Src("Shiny.cs");
        var fn = shiny[shiny.IndexOf("public static void TourCard(", StringComparison.Ordinal)..];
        fn = fn[..fn.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.Contains("U32(p.Surface with { W = 1f })", fn);
        Assert.Contains("U32(p.Highlight)", fn);
    }

    [Fact] // [EDGE-feature-tour-23][AC-feature-tour-9]
    public void DrawTour_UsesWindowContentRect_NoCursorRestore()
    {
        var tour = Method(Src("MainWindow.cs"), "private void DrawTour()");
        Assert.Contains("var winMin = fullMin + ImGui.GetWindowContentRegionMin();", tour);
        Assert.Contains("var winMax = fullMin + ImGui.GetWindowContentRegionMax();", tour);
        Assert.Contains("var fullMin = ImGui.GetWindowPos();", tour);
        Assert.DoesNotContain("GetContentRegionAvail", tour);
        Assert.Contains("TourLayout.Clamp(", tour);
        Assert.Contains("TourLayout.PlaceCard(", tour);
        Assert.Contains("TourLayout.CardWidth(ImGui.GetFontSize() * 24, winMin, winMax)", tour);
        Assert.Contains("TourLayout.CardHeight(tourCardHeight, winMin, winMax)", tour);
        Assert.Contains("var cardFlags = tourCardHeight > size.Y ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;", tour);
        Assert.Contains("BeginChild(\"##tour\", size, true, cardFlags)", tour);
        int end = tour.LastIndexOf("ImGui.EndChild();", StringComparison.Ordinal);
        Assert.DoesNotContain("SetCursorScreenPos", tour[end..]);
    }

    [Fact] // [EDGE-feature-tour-25]
    public void DrawTour_SeedsCardHeight()
    {
        var tour = Method(Src("MainWindow.cs"), "private void DrawTour()");
        int seed = tour.IndexOf("if (tourCardHeight <= 0 || tourCardStep != tour.Step)", StringComparison.Ordinal);
        int calc = tour.IndexOf("ImGui.CalcTextSize(tour.Current.Body", StringComparison.Ordinal);
        int begin = tour.IndexOf("BeginChild(\"##tour\"", StringComparison.Ordinal);
        Assert.True(seed >= 0 && calc > seed && calc < begin);
        // A new step gets a fresh child (scroll at the top).
        int id = tour.IndexOf("ImGui.PushID(tour.Step);", StringComparison.Ordinal);
        Assert.True(id >= 0 && id < begin && tour.IndexOf("ImGui.PopID();", begin, StringComparison.Ordinal) > begin);
    }

    [Fact] // [AC-feature-tour-4][AC-feature-tour-3][AC-feature-tour-2]
    public void DrawTour_ButtonsWiredToViewModel()
    {
        var tour = Method(Src("MainWindow.cs"), "private void DrawTour()");
        Assert.Contains("if (ImGui.Button(Messages.TourSkip)) tour.Skip();", tour);
        Assert.Contains("if (ImGui.Button(tour.NextLabel)) tour.Next();", tour);
        int dis = tour.IndexOf("ImGui.BeginDisabled(!tour.CanGoBack);", StringComparison.Ordinal);
        int back = tour.IndexOf("if (ImGui.Button(Messages.TourBack)) tour.Back();", StringComparison.Ordinal);
        Assert.True(dis >= 0 && back > dis && tour.IndexOf("ImGui.EndDisabled();", back, StringComparison.Ordinal) > back);
        Assert.Contains("tour.Counter", tour);
    }

    [Fact] // [AC-feature-tour-5][EDGE-feature-tour-17]
    public void MainWindow_OnCloseIsSkip()
    {
        var src = Src("MainWindow.cs");
        var close = Method(src, "public override void OnClose()");
        Assert.Contains("tour.WindowClosed();", close);
        Assert.Contains("library.CancelDrag();", close);   // [EDGE-columns-names-drag-13]
        var start = Method(src, "public void StartTour()");
        Assert.Contains("Collapsed = false;", start);
        Assert.Contains("CollapsedCondition = ImGuiCond.Always;", start);
        Assert.Contains("tour.Start();", start);
        Assert.Contains("Collapsed = null;", Method(src, "public override void Draw()"));   // [EDGE-feature-tour-17] replay expands a collapsed window once
    }

    [Fact] // [EDGE-feature-tour-19]
    public void TourButtons_InsideTourChild()
    {
        var tour = Method(Src("MainWindow.cs"), "private void DrawTour()");
        int begin = tour.IndexOf("BeginChild(\"##tour\"", StringComparison.Ordinal);
        int end = tour.LastIndexOf("ImGui.EndChild();", StringComparison.Ordinal);
        foreach (var b in new[] { "Messages.TourBack", "tour.NextLabel", "Messages.TourSkip" })
        {
            int i = tour.IndexOf("ImGui.Button(" + b, StringComparison.Ordinal);
            Assert.True(i > begin && i < end, b);
        }
    }
}
