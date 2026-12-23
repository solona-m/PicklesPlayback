using System.Text.RegularExpressions;
using PicklesPlayback.Gui;
using PicklesPlayback.Tests.Support;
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
        int table = Needle.At(src, "BeginTable(\"##queue\", 6");
        var flags = src[src.LastIndexOf("var flags", table, StringComparison.Ordinal)..table];
        foreach (var f in new[] { "Sortable", "SortTristate", "NoSavedSettings", "Resizable", "BordersInnerV", "NoBordersInBody" })
            Assert.Contains("ImGuiTableFlags." + f, flags);   // [AC-columns-names-drag-1][EDGE-columns-names-drag-23]
        Assert.Contains("TableSetupColumn(\"##actions\", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort, 110);", src);
        Assert.DoesNotContain("NoResize", src[table..Needle.At(src, "TableHeadersRow", table)]);   // no runaway Length| grip
        int song = Needle.At(src, "TableSetupColumn(m.ColSong", table);
        int key = Needle.At(src, "TableSetupColumn(m.ColKey", table);
        int bpm = Needle.At(src, "TableSetupColumn(m.ColBpm, ImGuiTableColumnFlags.WidthFixed, ColumnWidth(m.ColBpm, \"000\"), (uint)SongSort.Bpm)", table);
        int len = Needle.At(src, "TableSetupColumn(m.ColLength", table);
        int act = Needle.At(src, "TableSetupColumn(\"##actions\", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort", table);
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
        int table = Needle.At(src, "BeginTable(\"##queue\"");
        int end = Needle.At(src, "ImGui.EndTable();", table);
        Assert.True(Needle.At(src, "DrawQueueMenu(s);", table) > end);
        var menu = Method(src, "private void DrawQueueMenu");
        Assert.True(Needle.At(menu, "TakeMenuRequest()") < Needle.At(menu, "OpenPopup(\"##qmenu\")"));
        Assert.Contains("BeginPopup(\"##qmenu\")", menu);
        Assert.Contains("ImGui.MenuItem(Strings.Main.DeleteItem,", menu);              // English: EnglishPins
        Assert.Contains("ImGui.MenuItem(Strings.Main.FilterCompatibleItem,", menu);    // English: EnglishPins
    }

    [Fact] // [AC-playback-plugin-26]
    public void LibraryMenu_DrawnAfterClipperAndTable()
    {
        var src = Src("MainWindow.cs");
        int clip = Needle.At(src, "clipper.Destroy();");
        int end = Needle.At(src, "ImGui.EndTable();", clip);
        int menu = Needle.At(src, "DrawLibraryMenu(s);", clip);
        Assert.True(clip > 0 && clip < end && end < menu);
        var body = Method(src, "private void DrawLibraryMenu");
        Assert.Contains("OpenPopup(\"##libmenu\")", body);
        Assert.Contains("BeginPopup(\"##libmenu\")", body);
        Assert.Contains("LibraryViewModel.MenuLabel(Strings.Library.QueueAtEnd, n) + \"###queueatend\"", body);   // English: EnglishPins
        Assert.Contains("LibraryViewModel.MenuLabel(Strings.Library.QueueNext, n) + \"###queuenext\"", body);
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
        Assert.Contains("if (!overPreview && ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(new LibraryRow(", src);
        Assert.Contains("if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) library.Add(lib, song.Key);", src);
        // A folder header doesn't queue on double-click: only its right-click menu does.
        var folderRow = Method(src, "private void DrawFolderRow");
        Assert.DoesNotContain("AddFolder", folderRow);
        Assert.DoesNotContain("IsMouseDoubleClicked", folderRow);
        Assert.DoesNotContain("AllowDoubleClick", folderRow);
    }

    [Fact] // [AC-playback-plugin-24][AC-playback-plugin-26]
    public void RowTooltips_SayRightClickForMore()
    {
        // Library folder and song rows; that both end "Right-click for more." is pinned in EnglishPins.
        var src = Src("MainWindow.cs");
        Assert.Contains("ImGui.SetTooltip(Strings.Main.FolderRowTip);", Method(src, "private void DrawFolderRow"));
        Assert.Contains("ImGui.SetTooltip(reason ?? Strings.Main.SongRowTip);", Method(src, "private void DrawSongRow"));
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
        int table = Needle.At(src, "BeginTable(\"##songs\", 5");
        var flags = src[src.LastIndexOf("var flags", table, StringComparison.Ordinal)..table];
        foreach (var f in new[] { "NoSavedSettings", "Resizable", "BordersInnerV", "NoBordersInBody", "SizingStretchProp", "Sortable" })
            Assert.Contains("ImGuiTableFlags." + f, flags);
        int headers = Needle.At(src, "TableHeadersRow", table);
        var setup = src[table..headers];
        Assert.Contains("TableSetupColumn(m.ColSong, ImGuiTableColumnFlags.WidthStretch", setup);
        Assert.Contains("const ImGuiTableColumnFlags Fixed = ImGuiTableColumnFlags.WidthFixed;", setup);
        foreach (var c in new[] { "ColKey", "ColBpm", "ColEnergy", "ColLength" }) Assert.Contains($"TableSetupColumn(m.{c}, Fixed, ColumnWidth(m.{c}, ", setup);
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
        int bpm = Needle.At(src, "ImGui.TextColored(p.TextDim, Strings.Main.FilterBpm);");
        int first = Needle.At(src, "Shiny.FilterDivider(p);", bpm);
        int emin = Needle.At(src, "\"##emin\"");
        int energy = Needle.At(src, "ImGui.TextColored(p.TextDim, Strings.Main.FilterEnergy);");
        int second = Needle.At(src, "Shiny.FilterDivider(p);", energy);
        int keys = Needle.At(src, "\"###keys\"");
        Assert.True(bpm > 0 && bpm < first && first < emin, "divider between BPM and energy");
        Assert.True(energy > emin && energy < second && second < keys, "divider between energy and keys");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(src, @"Shiny\.FilterDivider\(p\); ImGui\.SameLine\(\);").Count);
        var shiny = Src("Shiny.cs");
        var fn = shiny[Needle.At(shiny, "public static void FilterDivider")..];
        fn = fn[..fn.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.Contains("ImGui.Dummy(", fn);   // reserves its width, so SameLine items don't overlap it
    }

    [Fact] // [AC-playback-plugin-28][EDGE-playback-plugin-143]
    public void Transport_BelowSongInfo_NoTextTransportButtons()
    {
        var src = Src("MainWindow.cs");
        var now = Method(src, "private void DrawNowPlaying");
        int warn = now.IndexOf("vm.Warnings.Take(2)", StringComparison.Ordinal);
        int transport = now.IndexOf("DrawTransport(s, orb);", StringComparison.Ordinal);   // [AC-shift-select-mini-mode-6]
        int settings = now.IndexOf("openSettings()", StringComparison.Ordinal);
        Assert.True(warn > 0 && warn < transport && transport < settings);
        Assert.Contains("Math.Min(vm.Warnings.Count, 2)", now);
        var shared = Method(src, "private void DrawTransport(");
        foreach (var call in new[] { "Shiny.Transport(", "queue.Previous(s)", "queue.Next(s)", "queue.PressCenter(s)" }) Assert.Contains(call, shared);
        foreach (var icon in new[] { "StepBackward", "StepForward" }) Assert.DoesNotContain(icon, src);
        Assert.Single(Regex.Matches(src, @"FontAwesomeIcon\.Stop\b"));   // only while a stopped queue left a song on [AC-cue-issues-2]
        Assert.True(Needle.At(shared, "if (!QueueViewModel.ShowStop(s)) return;") < Needle.At(shared, "FontAwesomeIcon.Stop"));
        Assert.DoesNotContain("FontAwesomeIcon.Play", now);
    }

    [Fact] // [AC-playback-plugin-28]
    public void ShinyTransport_InvisibleButtonsWithTooltips_DrawListOnly()
    {
        var shiny = Src("Shiny.cs");
        var t = shiny[Needle.At(shiny, "public static TransportHit Transport(")..];
        t = t[..Needle.At(t, "\n    }\n")];
        foreach (var s in new[] { "Hit(\"##prev\"", "Hit(\"##next\"", "Hit(\"##center\"", "Strings.NowPlaying.PrevTip", "Strings.NowPlaying.NextTip", "Strings.NowPlaying.StopTip : Strings.NowPlaying.PlayTip",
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
            int table = Needle.At(src, $"BeginTable(\"{t}\"");
            int bpm = Needle.At(src, "TableSetupColumn(m.ColBpm", table);
            int energy = Needle.At(src, "TableSetupColumn(m.ColEnergy", table);
            int len = Needle.At(src, "TableSetupColumn(m.ColLength", table);
            Assert.True(bpm < energy && energy < len, t);
            Assert.Contains("ColumnWidth(m.ColEnergy, \"10\"), (uint)SongSort.Energy)", src[energy..len]);
        }
        var lib = Method(src, "private void DrawLibrary(");
        Assert.True(Needle.At(lib, "library.UseOverrides(s.Energies);") < Needle.At(lib, "library.Rows(s.Library)"));
        int bpmmax = Needle.At(lib, "\"##bpmmax\""), emin = Needle.At(lib, "\"##emin\""), emax = Needle.At(lib, "\"##emax\"");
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
        Assert.Contains("EnergyMenu(LibraryViewModel.MenuLabel(Strings.Library.EnergyVerb, n), library.MenuHasOverride(s.Library))", Method(src, "private void DrawLibraryMenu("));
        Assert.Contains("for (int e = 1; e <= 10; e++)", menu);
        Assert.Contains("ImGui.MenuItem(Strings.Main.ClearMyEnergyItem, \"\", false, hasOverride)", menu);
        Assert.Contains("library.SetMenuEnergy(s.Library, pick.Energy)", Method(src, "private void DrawLibraryMenu("));
        Assert.Contains("EnergyMenu(Strings.Main.QueueEnergy, row.EnergyOverridden) is { } pick) { queue.SetEnergy(row, pick.Energy);", Method(src, "private void DrawQueueMenu("));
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
        int lastEnd = Needle.Last(now, "ImGui.EndChild();");
        Assert.True(Needle.At(now, "MarkItem(TourTarget.NowPlaying);", lastEnd) > lastEnd);
        int cog = Needle.At(now, "IconButtonWithText(FontAwesomeIcon.Cog, Strings.Main.Settings)");
        int mark = Needle.At(now, "MarkItem(TourTarget.Settings);");
        Assert.True(cog > 0 && mark > cog && mark < Needle.At(now, "settingsWidth ="));
    }

    [Fact] // [AC-feature-tour-2]
    public void Marks_SongsAndQueue_SpanRowAndEnergyLine()
    {
        var src = Src("MainWindow.cs");
        var lib = Method(src, "private void DrawLibrary(");
        int songsTop = Needle.At(lib, "var songsTop = ImGui.GetCursorScreenPos();");
        Assert.True(songsTop > 0 && songsTop < Needle.At(lib, "Strings.Main.SongCountFmt"));
        int songsEnd = Needle.Last(lib, "ImGui.EndTable();");
        int songsMark = Needle.At(lib, "tour.Mark(TourTarget.Songs, songsTop, ImGui.GetItemRectMax());");
        Assert.True(songsMark > songsEnd && songsMark < Needle.At(lib, "DrawLibraryMenu(s);"));
        int filtersTop = Needle.At(lib, "var filtersTop = ImGui.GetCursorScreenPos();");
        Assert.True(filtersTop > 0 && filtersTop < Needle.At(lib, "\"##name\""));
        Assert.True(Needle.At(lib, "tour.Mark(TourTarget.Filters, filtersTop") > Needle.At(lib, "ImGui.Button(Strings.Main.ClearFiltersButton)"));

        var q = Method(src, "private void DrawQueue(");
        int queueTop = Needle.At(q, "var queueTop = ImGui.GetCursorScreenPos();");
        Assert.True(queueTop > 0 && queueTop < Needle.At(q, "Shiny.EnergyLine("));
        int table = Needle.At(q, "BeginTable(\"##queue\"");
        var block = q[table..Needle.At(q, "DrawQueueMenu(s);")];
        int qMark = Needle.At(block, "tour.Mark(TourTarget.Queue, queueTop, ImGui.GetItemRectMax());");
        Assert.True(qMark > Needle.Last(block, "ImGui.EndTable();"));
        Assert.True(block.LastIndexOf('}') > qMark);
        int savedTop = Needle.At(q, "var savedTop = ImGui.GetCursorScreenPos();");
        int saved = Needle.At(q, "DrawSavedQueues(s);");
        Assert.True(savedTop > 0 && savedTop < saved && Needle.At(q, "tour.Mark(TourTarget.SavedQueues, savedTop") > saved);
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
        Assert.Contains("if (ImGui.Button(Strings.Tour.SkipButton)) tour.Skip();", tour);
        Assert.Contains("if (ImGui.Button(tour.NextLabel + \"###tournext\")) tour.Next();", tour);
        int dis = Needle.At(tour, "ImGui.BeginDisabled(!tour.CanGoBack);");
        int back = Needle.At(tour, "if (ImGui.Button(Strings.Tour.BackButton)) tour.Back();");
        Assert.True(back > dis && Needle.At(tour, "ImGui.EndDisabled();", back) > back);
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
        int begin = Needle.At(tour, "BeginChild(\"##tour\"");
        int end = Needle.Last(tour, "ImGui.EndChild();");
        foreach (var b in new[] { "Strings.Tour.BackButton", "tour.NextLabel + \"###tournext\"", "Strings.Tour.SkipButton" })
        {
            int i = Needle.At(tour, "ImGui.Button(" + b);
            Assert.True(i > begin && i < end, b);
        }
    }
}
