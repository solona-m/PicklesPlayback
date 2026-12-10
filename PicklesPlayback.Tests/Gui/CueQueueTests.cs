using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The queue side: lines under songs, blocks, the menu, Now playing and Up next, and the source pins for the drawing.</summary>
[Collection("Localization switch")]   // one test reloads the string holders
public class CueQueueTests
{
    private const string RunItDown = "PA: Run It Down";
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
        return src[start..];
    }

    [Fact] // [AC-dances-vfx-9][EDGE-dances-vfx-30]
    public void CueText_Lines_TooltipWarnEllipsisSafe()
    {
        var r = new CueGuiRig();
        Assert.Empty(CueText.Lines(null, r.Catalog, r.Live));
        Assert.Empty(CueText.Lines(Cue.Empty, r.Catalog, r.Live));
        var cue = C(Set("Pickles", "Dances", RunItDown), Set("Pickles", "Snow", "Heavy"), Set("Mixed", "VFX Options", "Lasers", "Smoke"), Set("Pickles", "Lasers", "x"));
        var lines = CueText.Lines(cue, r.Catalog, r.Live);
        Assert.Equal(new[] { CueLineKind.Dance, CueLineKind.Vfx }, lines.Select(l => l.Kind));   // the dance line first
        Assert.Equal("Dance: PA: Run It Down", lines[0].Text);
        Assert.False(lines[0].Warn);
        Assert.Equal("VFX: Heavy · Lasers, Smoke · x", lines[1].Text);
        Assert.True(lines[1].Warn);   // "Lasers" in Pickles is gone
        Assert.Equal("Snow: Heavy\nVFX Options: Lasers, Smoke\nLasers: x (" + Strings.Cue.ProblemGroupGone + ")", lines[1].Tooltip);
        // A name with a path in it is cut to its last part, and "##" can't end the label.
        var hostile = CueText.Lines(C(Set("Pickles", "Flamethrower", "C:\\Users\\someone\\secret\\Red")), r.Catalog, r.Live);
        Assert.DoesNotContain("someone", hostile[0].Text);
        Assert.Equal("a# #b", LibraryViewModel.Label("a##b"));
        // Cut to fit, the whole text on hover.
        var (shown, cut) = MiniMode.Ellipsize(new string('x', 400), 50, t => t.Length);
        Assert.True(cut && shown.Length <= 50);
        var lineDraw = Method(Src("MainWindow.cs"), "private void DrawCueLines(");
        Assert.Contains("MiniMode.Ellipsize(line.Text, ImGui.GetContentRegionAvail().X", lineDraw);
        Assert.Contains("ImGui.Selectable(LibraryViewModel.Label(shown) + \"##line\", false)", lineDraw);
        Assert.Contains("ImGui.SetTooltip(line.Tooltip + \"\\n\" + Strings.Cue.LineTip);", lineDraw);
    }

    [Fact] // [AC-dances-vfx-9][EDGE-dances-vfx-38]
    public void CueSource_LinesExtraRowsSameId_ColorsNoPushFont_ToggleIcons()
    {
        var src = Src("MainWindow.cs");
        var lines = Method(src, "private void DrawCueLines(");
        Assert.Contains("ImGui.PushID(row.EntryId.GetHashCode());", lines);   // the song's own id scope
        Assert.Contains("ImGui.TableNextRow();", lines);
        Assert.Contains("ImGui.Indent(12);", lines);
        Assert.Contains("var color = line.Warn ? p.Warn : line.Kind == CueLineKind.Dance ? p.Highlight : p.AccentBright;", lines);   // Dill Flower, Gherkin
        Assert.Contains("if (ImGuiComponents.IconButton(5, FontAwesomeIcon.Times)) cue.ClearLine(row.EntryId, line.Kind, view.Catalog, row.Cue);", lines);
        Assert.DoesNotContain("PushFont", lines);
        Assert.DoesNotContain("AddToQueue", lines);
        // Show changes off: marks after the name, no extra rows.
        Assert.Contains("if (!queue.ShowChanges && s.Cue is { } cv && !cv.Catalog.IsEmpty) DrawCueIcons(cueLines.For(row.EntryId, row.Cue, cv));", Method(src, "private void DrawQueueRow("));
        Assert.Contains("if (ImGui.Checkbox(Strings.Cue.ShowChangesCheck, ref show)) queue.ShowChanges = show;", Method(src, "private void DrawCueQueueHeader("));
        Assert.True(new QueueViewModel(_ => { }, _ => { }).ShowChanges);   // on by default, session only
        foreach (var draw in new[] { "public static void DrawDance(", "public static void DrawSparkle(", "public static void Elbow(" })
            Assert.Contains("GetWindowDrawList()", Method(Src("Shiny.cs"), draw));
        // The song row itself keeps its five right-click cells and its id.
        Assert.Contains("ImGui.PushID(row.EntryId.GetHashCode());", Method(src, "private void DrawQueueRow("));
    }

    [Fact] // [AC-dances-vfx-9][EDGE-dances-vfx-39][EDGE-dances-vfx-40]
    public void QueueBlocks_InsertSlotAndBlockAt()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var blocks = new List<(Guid, float, float)> { (a, 100, 160), (b, 160, 180) };   // a has two cue lines under it
        Assert.Equal(a, QueueViewModel.BlockAt(blocks, 150));   // over a's line: a
        Assert.Equal(b, QueueViewModel.BlockAt(blocks, 170));
        Assert.Null(QueueViewModel.BlockAt(blocks, 90));
        Assert.Null(QueueViewModel.BlockAt(blocks, 200));
        // The library drop's slots use whole blocks, so a song never lands between a song and its lines.
        var spans = new List<(float Min, float Max)> { (100, 160), (160, 180) };
        Assert.Equal(1, QueueViewModel.InsertSlot(150, 90, spans.Select(x => (x.Min + x.Max) / 2).ToList()));
        Assert.Equal(159f, QueueViewModel.DropLineY(1, spans, 90));
        var q = new QueueViewModel(_ => { }, _ => { });
        q.Blocks.Add((a, 1, 2));
        q.BeginBlocks();
        Assert.Empty(q.Blocks);
        Assert.Equal(a, Assert.Single(q.LastBlocks).EntryId);
        var src = Src("MainWindow.cs");
        var lines = Method(src, "private void DrawCueLines(");
        Assert.Contains("queue.Blocks.Add((row.EntryId, rowTop, blockMax));", lines);
        Assert.Contains("if (library.Dragging && queue.RowSpans.Count > 0) queue.RowSpans[^1] = (queue.RowSpans[^1].Min, blockMax);", lines);
        Assert.Contains("if (queue.Dragging != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) queue.HoverDrop(index);", lines);   // a line counts as its song
        Assert.Contains("Shiny.DropLine(p, below ? bottom + 1 : ImGui.GetItemRectMin().Y - 1, x0, x1);", Method(src, "private void DrawQueueRow("));
    }

    [Fact] // [AC-dances-vfx-9]
    public void CueLineClick_OpensPanelOnSongAndTab()
    {
        var r = new CueGuiRig();
        r.Panel.OpenOn(r.Id(2), CueTab.Vfx);
        Assert.True(r.Panel.Open);
        Assert.Equal(new[] { r.Id(2) }, r.Queue.Selection);
        Assert.Equal(CueTab.Vfx, r.Panel.Tab);
        Assert.Equal(CueTab.Vfx, r.Panel.TakeTabRequest());
        Assert.Null(r.Panel.TakeTabRequest());   // once
        Assert.Contains("cue.OpenOn(row.EntryId, line.Kind == CueLineKind.Dance ? CueTab.Dance : CueTab.Vfx);", Src("MainWindow.cs"));
        Assert.Contains("request == CueTab.Vfx ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None", Src("CuePanel.cs"));
    }

    [Fact] // [AC-dances-vfx-10]
    public void QueueMenu_EditCopyPasteCue()
    {
        var cue = C(Set("Pickles", "Flamethrower", "Red"));
        var r = new CueGuiRig(cue, null, null);
        r.Panel.CopyRow(r.Rows[0]);
        Assert.Same(cue, r.Panel.Clipboard);
        Assert.Equal(new[] { r.Id(2) }, r.Queue.ActOn(r.Rows, r.Id(2)));   // not selected: just the clicked row
        r.Queue.SelectOnly(r.Id(1));
        r.Queue.Click(r.Rows, r.Id(2), true, false);
        Assert.Equal(new[] { r.Id(1), r.Id(2) }, r.Queue.ActOn(r.Rows, r.Id(2)));   // a selected row: every selected one
        r.Panel.PasteOn(r.Queue.ActOn(r.Rows, r.Id(2)));
        Assert.Equal(new[] { r.Id(1), r.Id(2) }, r.LastEdit.EntryIds);
        var menu = Method(Src("MainWindow.cs"), "private void DrawQueueMenu(");
        Assert.Contains("if (ImGui.MenuItem(Strings.Cue.EditItem)) { cue.OpenOn(row.EntryId, CueTab.Dance);", menu);
        Assert.Contains("if (ImGui.MenuItem(Strings.Cue.CopyCueItem)) { cue.CopyRow(row);", menu);
        Assert.Contains("if (ImGui.MenuItem(Strings.Cue.PasteCueItem, \"\", false, cue.Clipboard != null)) { cue.PasteOn(queue.ActOn(s.Queue, row.EntryId));", menu);
        Assert.Equal("Edit dances & VFX…###qcueedit", Strings.Cue.EditItem);
    }

    [Fact] // [AC-dances-vfx-15]
    public void CueText_NowPlaying_ConcreteValues()
    {
        var r = new CueGuiRig();
        Assert.Equal("Dance: NoiraXIV: Maitake · 0 VFX on", CueText.NowPlaying(r.Catalog, r.Live));
        r.Live = Initial(r.Catalog, ("Pickles", On(("Dances", new[] { RunItDown }), ("Flamethrower", new[] { "Red" }), ("Snow", new[] { "Heavy" }))),
                         ("Mixed", On(("Dance Animations", Array.Empty<string>()), ("VFX Options", new[] { "Lasers" }))));
        Assert.Equal("Dance: PA: Run It Down · 3 VFX on", CueText.NowPlaying(r.Catalog, r.Live));
        r.Live = Initial(r.Catalog, ("Pickles", new ModState(false, new Dictionary<string, IReadOnlyList<string>> { ["Flamethrower"] = new[] { "Red" } })));
        Assert.Null(CueText.NowPlaying(r.Catalog, r.Live));   // the mod is off: nothing on
        Assert.Null(CueText.NowPlaying(CueModCatalog.Empty, r.Live));
        Assert.Contains("if (s.Cue is { } cv && QueueViewModel.IsActive(s) && CueText.NowPlaying(cv.Catalog, cv.Live) is { } dance)", Method(Src("MainWindow.cs"), "private void DrawNowPlaying("));
    }

    [Fact] // [AC-dances-vfx-15]
    public void UpNextText_DanceSuffix_FullTimeRowAndMini()
    {
        var r = new CueGuiRig(null, C(Set("Pickles", "Dances", RunItDown)), C(Set("Pickles", "Dances", "NoiraXIV: Maitake")));
        r.Play(0);
        Assert.Equal("Up next: b · dance changes to PA: Run It Down", r.Queue.UpNextText(r.Snap()));
        // b plays: its dance is on now, and c changes it back.
        r.Play(1);
        r.Live = Initial(r.Catalog, ("Pickles", On(("Dances", new[] { RunItDown }))));
        r.Version++;
        Assert.Equal("Up next: c · dance changes to NoiraXIV: Maitake", r.Queue.UpNextText(r.Snap()));
        // The dance on already: no suffix.
        r.Live = Initial(r.Catalog, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))));
        r.Version++;
        Assert.Equal("Up next: c", r.Queue.UpNextText(r.Snap()));
        var src = Src("MainWindow.cs");
        Assert.Contains("if (queue.UpNextText(s) is { } upNext) RightText(upNext, p.TextDim);", Method(src, "private void DrawNowPlaying("));
        Assert.Contains("string? upNext = queue.UpNextText(s);", Method(src, "private void DrawMini("));
    }

    [Fact] // [AC-dances-vfx-8]
    public void CueSource_DropHighlightDragCardAutoScroll()
    {
        var src = Src("MainWindow.cs");
        var queue = Method(src, "private void DrawQueue(");
        Assert.Contains("cueHover = cueDrag && overQueue ? QueueViewModel.BlockAt(queue.LastBlocks, mouseY) : null;", queue);
        Assert.Contains("cueDropTarget = QueueViewModel.BlockAt(queue.Blocks, mouseY);", queue);
        Assert.Contains("QueueViewModel.AutoScrollDelta(mouseY, bodyTop,", queue);
        Assert.Contains("if (cueHover == row.EntryId) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Shiny.DropHighlight(p));", Method(src, "private void DrawQueueRow("));
        Assert.Contains("Shiny.DragCard(p, held.Label);", src);
        Assert.Contains("if (cueDropTarget is { } target) cue.Drop(s, target);", src);
        Assert.Contains("public static uint DropHighlight(ThemePalette p) => U32(p.Highlight with { W = 0.28f });", Src("Shiny.cs"));   // Dill Flower
        Assert.Contains("ImGui.TextColored(cue.Dragging != null ? p.Highlight : p.TextDim, cue.Dragging != null ? Strings.Cue.QueueDragHint : Strings.Cue.QueueHint);", src);
        var panel = Src("CuePanel.cs");
        Assert.Contains("if (gripDrag || rowDrag) vm.BeginDrag(row.Group, new[] { o.Name });", panel);
        Assert.Contains("if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)) vm.BeginDrag(row.Group, row.Value);", panel);
    }

    [Fact] // [EDGE-dances-vfx-26]
    public void Panel_OpenCancelsLibraryDrag_TourCollapses()
    {
        var src = Src("MainWindow.cs");
        var draw = Method(src, "public override void Draw()");
        Assert.Contains("if (cue.Open) library.CancelDrag();   // the library is covered: no drag from it", draw);
        Assert.Contains("if (tour.Active && cue.Open) cue.Collapse();", draw);
        Assert.Contains("cue.Collapse();   // the tour points at the library", Method(src, "public void StartTour()"));
    }

    [Fact] // [EDGE-dances-vfx-36]
    public void CueText_CacheRebuildsOnGeneration()
    {
        var r = new CueGuiRig();
        var cache = new CueLineCache();
        var cue = C(Set("Pickles", "Dances", RunItDown));
        var view = r.View();
        var first = cache.For(r.Id(0), cue, view);
        Assert.Same(first, cache.For(r.Id(0), cue, view));
        Assert.NotSame(first, cache.For(r.Id(0), C(Set("Pickles", "Dances", RunItDown)), view));   // a new cue
        var second = cache.For(r.Id(0), cue, view);
        Assert.NotSame(second, cache.For(r.Id(0), cue, view with { Version = view.Version + 1 }));
        var third = cache.For(r.Id(0), cue, view);
        Strings.Reload();   // a language switch
        Assert.NotSame(third, cache.For(r.Id(0), cue, view));
    }
}
