using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests.Gui;

/// <summary>A queue of songs a..e with cues, the Pickles pack and the mixed song mod ticked, and the panel's view models.</summary>
internal sealed class CueGuiRig
{
    public readonly List<EditCommand> Edits = new();
    public readonly QueueViewModel Queue;
    public readonly CuePanelViewModel Panel;
    public readonly CueModCatalog Catalog = Catalog(Pickles(), Mixed());
    public List<QueueRow> Rows;
    public CueValues Live;
    public PlaybackSnapshot Playback = PlaybackSnapshot.Initial;
    public int Version = 1;
    public bool Transport = true;

    public CueGuiRig(params Cue?[] cues)
    {
        Queue = new QueueViewModel(Edits.Add, _ => { });
        Panel = new CuePanelViewModel(Edits.Add, Queue);
        if (cues.Length == 0) cues = new Cue?[5];
        Rows = cues.Select((c, i) => Row(((char)('a' + i)).ToString(), c)).ToList();
        Live = Initial(Catalog, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }), ("Flamethrower", new[] { "Off" }), ("Snow", new[] { "Off" }))),
                       ("Mixed", On(("Dance Animations", Array.Empty<string>()))));
    }

    public static QueueRow Row(string name, Cue? cue, bool current = false) =>
        new(Guid.NewGuid(), new SongKey("Muzik", "Love", name), name, "", name, TimeSpan.FromMinutes(3), null, EntryStatus.Ok, null, current, false, Cue: cue);

    public CueView View(bool empty = false) => new(empty ? CueModCatalog.Empty : Catalog, Array.Empty<CueModChoice>(), true, true, Version,
                                                   Live, Live, new HashSet<(string, string)>());

    public ControllerSnapshot Snap(bool emptyCatalog = false) => ControllerSnapshot.Initial with
    {
        Queue = Rows,
        Playback = Playback,
        Cue = View(emptyCatalog),
        Status = Transport ? PicklesPlayback.Penumbra.PenumbraStatus.Available : PicklesPlayback.Penumbra.PenumbraStatus.Missing,
        Collection = PicklesPlayback.Penumbra.CollectionState.Ok,
    };

    public Guid Id(int i) => Rows[i].EntryId;

    /// <summary>Replaces row i's cue (a new row list, as the controller's snapshot would be).</summary>
    public void SetCue(int i, Cue? cue)
    {
        Rows = Rows.ToList();
        Rows[i] = Rows[i] with { Cue = cue };
        Version++;
    }

    public void Play(int i)
    {
        Rows = Rows.Select((r, k) => r with { IsCurrent = k == i }).ToList();
        Playback = PlaybackSnapshot.Initial with { State = PlaybackState.Playing, CurrentEntryId = Id(i) };
    }

    public EditCommand.EditCue LastEdit => Assert.IsType<EditCommand.EditCue>(Edits[^1]);
}

public class CuePanelTests
{
    private const string RunItDown = "PA: Run It Down";
    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    [Fact] // [AC-dances-vfx-3]
    public void Panel_EaseOut150ms_FullyOpenSkipsLibrary()
    {
        var r = new CueGuiRig();
        var p = r.Panel;
        Assert.Equal(TimeSpan.FromMilliseconds(150), CuePanelViewModel.Slide);
        p.Expand();
        p.Advance(0.075);
        Assert.Equal(0.5f, p.Progress, 3);
        Assert.True(p.Eased > 0.8f);   // ease-out: most of the way there at half time
        Assert.False(p.FullyOpen);
        Assert.Equal(40f + 360f * p.Eased, p.Height(40, 400), 3);
        p.Advance(0.1);
        Assert.True(p.FullyOpen);
        Assert.Equal(400f, p.Height(40, 400));
        p.Collapse();
        Assert.False(p.Open);
        p.Advance(0.2);
        Assert.Equal(0f, p.Progress);
        Assert.Equal(40f, p.Height(40, 400));
        var column = Src("MainWindow.cs");
        Assert.Contains("if (!cue.FullyOpen) DrawLibrary(s);", column);
        Assert.Contains("BeginTable(\"##songs\", 5, flags, new Vector2(0, -libraryReserve))", column);
        Assert.Contains("cuePanel.Draw(s, new Vector2(avail.X, height));", column);
        Assert.Contains("cue.Advance(ImGui.GetIO().DeltaTime);", column);
    }

    [Fact] // [AC-dances-vfx-3]
    public void Panel_BarSummaryText()
    {
        var r = new CueGuiRig(null, C(Set("Pickles", "Dances", RunItDown), Set("Pickles", "Flamethrower", "Red"), Set("Pickles", "Snow", "Heavy")), null);
        var p = r.Panel;
        Assert.Equal("for #1 a · no changes (inherits from earlier songs)", p.BarText(r.Snap()));   // nothing selected: the next song
        r.Queue.SelectOnly(r.Id(1));
        Assert.Equal("for #2 b · dance: PA: Run It Down · 2 VFX changes", p.BarText(r.Snap()));
        r.Queue.Click(r.Rows, r.Id(2), ctrl: true, shift: false);
        Assert.Equal("for 2 songs", p.BarText(r.Snap()));
        r.Rows = new List<QueueRow>();
        Assert.Equal(Strings.Cue.BarNoTarget, p.BarText(r.Snap()));
    }

    [Fact] // [AC-dances-vfx-3][EDGE-dances-vfx-29][EDGE-dances-vfx-56][EDGE-dances-vfx-66]
    public void Panel_Esc()
    {
        Assert.True(CuePanelViewModel.EscCollapses(open: true, mini: false, escPressed: true, windowFocused: true, itemActive: false, popupOpen: false));
        Assert.False(CuePanelViewModel.EscCollapses(false, false, true, true, false, false));   // closed: Esc closes the window
        Assert.False(CuePanelViewModel.EscCollapses(true, true, true, true, false, false));    // mini player: Dalamud's Esc
        Assert.False(CuePanelViewModel.EscCollapses(true, false, true, true, true, false));    // in the search box: leaves the box first
        Assert.False(CuePanelViewModel.EscCollapses(true, false, true, true, false, true));    // a popup: closes the popup only
        Assert.False(CuePanelViewModel.EscCollapses(true, false, true, false, false, false));  // another window has focus
        var src = Src("MainWindow.cs");
        Assert.Contains("RespectCloseHotkey = !(cue.Open && !mini.IsMini);", src);
        Assert.Contains("ImGui.IsKeyPressed(ImGuiKey.Escape, false)", src);
        Assert.Contains("ImGui.IsAnyItemActive()", src);
        Assert.Contains("ImGui.IsPopupOpen(\"\", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel)", src);
        var draw = src[src.IndexOf("public override void Draw()", StringComparison.Ordinal)..];
        Assert.True(draw.IndexOf("if (mini.IsMini) { DrawMini(s); return; }", StringComparison.Ordinal) < draw.IndexOf("CuePanelViewModel.EscCollapses(", StringComparison.Ordinal));
    }

    [Fact] // [AC-dances-vfx-4][EDGE-dances-vfx-27]
    public void QueueSelection_ClickCtrlShift_Pruned_ClearedOnCollapse_FallsBack()
    {
        var r = new CueGuiRig();
        var q = r.Queue;
        r.Panel.Expand();
        q.Click(r.Rows, r.Id(1), false, false);
        Assert.Equal(new[] { r.Id(1) }, q.Selection);
        q.Click(r.Rows, r.Id(3), ctrl: true, shift: false);
        Assert.Equal(2, q.Selection.Count);
        q.Click(r.Rows, r.Id(3), ctrl: true, shift: false);   // Ctrl toggles off
        Assert.Equal(new[] { r.Id(1) }, q.Selection);
        q.Click(r.Rows, r.Id(4), ctrl: false, shift: true);   // the range from the last click (#4, even toggled off)
        Assert.Equal(new[] { r.Id(3), r.Id(4) }, r.Rows.Where(x => q.Selection.Contains(x.EntryId)).Select(x => x.EntryId));
        q.Click(r.Rows, r.Id(1), false, false);
        q.Click(r.Rows, r.Id(4), ctrl: false, shift: true);
        Assert.Equal(new[] { r.Id(1), r.Id(2), r.Id(3), r.Id(4) }, r.Rows.Where(x => q.Selection.Contains(x.EntryId)).Select(x => x.EntryId));
        // Removed rows drop out, and with none left the target is the next song again.
        r.Rows = r.Rows.Take(1).ToList();
        Assert.Equal(new[] { r.Id(0) }, r.Panel.Targets(r.Snap()).Select(t => t.Row.EntryId));
        Assert.Empty(q.Selection);
        q.SelectOnly(r.Id(0));
        r.Panel.Collapse();
        Assert.Empty(q.Selection);
        // The click only selects while the panel is open; double-click still plays and drag still reorders.
        var row = Src("MainWindow.cs");
        Assert.Contains("else if (clicked && cue.Open && queue.Dragging == null) queue.Click(s.Queue, row.EntryId, ImGui.GetIO().KeyCtrl, ImGui.GetIO().KeyShift);", row);
        Assert.Contains("if (transport && row.Status == EntryStatus.Ok) queue.Play(s, row.EntryId);   // double-click skips to this song", row);
        Assert.Contains("if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)) queue.BeginDrag(row.EntryId);", row);
    }

    [Fact] // [AC-dances-vfx-4]
    public void Panel_StepArrows()
    {
        var r = new CueGuiRig();
        var s = r.Snap();
        r.Panel.Step(s, +1);   // nothing picked: the next song is #1, so › goes to #2
        Assert.Equal(new[] { r.Id(1) }, r.Queue.Selection);
        r.Panel.Step(r.Snap(), -1);
        Assert.Equal(new[] { r.Id(0) }, r.Queue.Selection);
        r.Panel.Step(r.Snap(), -1);   // clamped at the top
        Assert.Equal(new[] { r.Id(0) }, r.Queue.Selection);
        r.Queue.SelectOnly(r.Id(4));
        r.Panel.Step(r.Snap(), +1);
        Assert.Equal(new[] { r.Id(4) }, r.Queue.Selection);
        Assert.Equal("Dances & VFX for #5 · e", r.Panel.Header(r.Snap()));
        var src = Src("CuePanel.cs");
        Assert.Contains("if (ImGuiComponents.IconButton(FontAwesomeIcon.ChevronLeft)) vm.Step(s, -1);", src);
        Assert.Contains("if (ImGuiComponents.IconButton(FontAwesomeIcon.ChevronRight)) vm.Step(s, +1);", src);
        Assert.Contains("if (ImGuiComponents.IconButton(FontAwesomeIcon.ChevronDown)) vm.Collapse();", src);
    }

    private static IEnumerable<DanceRow> Of(IEnumerable<DanceRow> rows, string mod) => rows.Where(x => x.Kind != DanceRowKind.Heading && x.Key.Mod == mod);

    [Fact] // [AC-dances-vfx-5]
    public void DanceRows_SearchCreator_NoChangeTextFromFold_NoOffSource_MultiCheckboxes()
    {
        var r = new CueGuiRig(C(Set("Pickles", "Dances", RunItDown)), null, null);
        r.Queue.SelectOnly(r.Id(2));
        var s = r.Snap();
        var rows = r.Panel.DanceRows(s);
        var pickles = Of(rows, "Pickles").ToList();
        Assert.All(pickles, x => Assert.Contains("no Off option", x.Source));
        Assert.All(pickles, x => Assert.StartsWith("DJ Pickles Base Mod Pack › Dances", x.Source));
        Assert.Contains(pickles, o => o.Creator == "PA" && o.Short == "Run It Down");
        var mixed = Of(rows, "Mixed").ToList();
        Assert.All(mixed, x => Assert.Equal(GroupType.Multi, x.Type));
        Assert.All(mixed, x => Assert.Contains("pick any number", x.Tip));
        // No change: what #1 left on.
        Assert.True(r.Panel.NoDanceChange(s, out bool m) && !m);
        Assert.Equal("keeps PA: Run It Down, set at #1", r.Panel.NoChangeText(s));
        r.Queue.SelectOnly(r.Id(0));
        Assert.Equal("keeps NoiraXIV: Maitake (what is on at Play)", r.Panel.NoChangeText(r.Snap()));
        // Search: the creator matches too.
        r.Panel.Search = "Nyameru";
        var found = r.Panel.DanceRows(r.Snap());
        Assert.Equal(new[] { "[Nyameru] Shuffle Slow" }, found.Select(o => o.Key.Option));
        r.Panel.Search = "nothing like it";
        Assert.Empty(r.Panel.DanceRows(r.Snap()));
        // A Multi group's checkbox posts the group's whole new value, as one ToggleDance.
        r.Panel.Search = "";
        var spin = Of(r.Panel.DanceRows(r.Snap()), "Mixed").Single(x => x.Key.Option == "Spin");
        r.Panel.PickRow(r.Snap(), spin);
        var toggle = Assert.IsType<EditCommand.ToggleDance>(r.Edits[^1]);
        Assert.Equal(new[] { "Spin" }, Assert.Single(toggle.Edits).Change.Options);
        Assert.Equal(new DanceKey("Mixed", "Dance Animations", "Spin"), toggle.Used);
        var src = Src("CuePanel.cs");
        Assert.Contains("clicked = ImGui.Checkbox(label + \"##o\", ref on);", src);
        Assert.Contains("else clicked = ImGui.RadioButton(label + \"##o\", row.Selected);", src);
        Assert.Contains("if (clicked) vm.PickRow(s, row);", src);
        Assert.Contains("if (ImGui.RadioButton(Strings.Cue.NoChangeRadio, none && !mixedNone)) vm.ClearDances(s);", src);
    }

    [Fact] // [AC-dances-vfx-5]
    public void DanceRows_SingleGroupWithOff_OffIsAPickableRow()
    {
        var r = new CueGuiRig(C(Set("Idle", "Idle", "Lean")), null);
        var idle = new CueMod("Idle", "Idle pack", false, new[]
        {
            Group("Idle", "Idle", CueRole.Dance, GroupType.Single, Empty("Off"), Dance("Lean"), Dance("Sway")),
        });
        var catalog = Catalog(Pickles(), Mixed(), idle);
        var live = Initial(catalog);
        var s = r.Snap() with { Cue = r.View() with { Catalog = catalog, Live = live, Initial = live } };
        r.Queue.SelectOnly(r.Id(1));
        var rows = Of(r.Panel.DanceRows(s), "Idle").ToList();
        Assert.Equal(new[] { "Lean", "Sway", "Off" }, rows.Select(o => o.Key.Option));   // Off in the Turn off section, last
        Assert.All(rows, x => Assert.DoesNotContain("no Off option", x.Source));
        var off = rows.Single(x => x.Kind == DanceRowKind.Off);
        r.Panel.PickRow(s, off);   // #2 turns off what #1 set
        Assert.Equal(new[] { "Off" }, Assert.IsType<CueEdit.Set>(r.LastEdit.Edit).Change.Options);
        Assert.Equal(new[] { r.Id(1) }, r.LastEdit.EntryIds);
    }

    [Fact] // [AC-dances-vfx-5]
    public void DanceRows_MultiShowsInheritedTicks_ToggleEditsEachSongsOwnValue()
    {
        var r = new CueGuiRig(null, C(Set("Mixed", "Dance Animations", "Spin")), null);
        r.Live = Initial(r.Catalog, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))), ("Mixed", On(("Dance Animations", new[] { "Hips" }))));
        r.Panel.Expand();
        r.Queue.Click(r.Rows, r.Id(0), false, false);
        var rows = Of(r.Panel.DanceRows(r.Snap()), "Mixed").ToList();
        Assert.Equal(new[] { "Hips" }, rows.Where(o => o.Selected).Select(o => o.Key.Option));   // on at the song, though #1 sets nothing
        r.Panel.PickRow(r.Snap(), rows.Single(x => x.Key.Option == "Spin"));
        var one = Assert.IsType<EditCommand.ToggleDance>(r.Edits[^1]);
        Assert.Equal(new[] { "Hips", "Spin" }, Assert.Single(one.Edits).Change.Options);   // what the boxes showed, plus Spin
        // Two songs with different values: each keeps its own other boxes.
        r.Edits.Clear();
        r.Queue.Click(r.Rows, r.Id(1), true, false);
        var hips = Of(r.Panel.DanceRows(r.Snap()), "Mixed").Single(x => x.Key.Option == "Hips");
        Assert.True(hips.Mixed);
        r.Panel.ToggleMulti(r.Snap(), Of(r.Panel.DanceRows(r.Snap()), "Mixed").First().Group!, "Hips", false);
        var both = Assert.IsType<EditCommand.ToggleDance>(Assert.Single(r.Edits));
        var byEntry = both.Edits.ToDictionary(e => e.EntryId, e => e.Change.Options);
        Assert.Empty(byEntry[r.Id(0)]);
        Assert.Equal(new[] { "Spin" }, byEntry[r.Id(1)]);
        Assert.Null(both.Used);   // ticked off: not a use
    }

    [Fact] // [AC-dances-vfx-5][EDGE-dances-vfx-21]
    public void DanceRows_Mixed_PickPostsToAll()
    {
        var r = new CueGuiRig(C(Set("Pickles", "Dances", RunItDown)), C(Set("Pickles", "Dances", "NoiraXIV: Maitake")), null);
        r.Panel.Expand();
        r.Queue.Click(r.Rows, r.Id(0), false, false);
        r.Queue.Click(r.Rows, r.Id(1), true, false);
        var s = r.Snap();
        var rows = Of(r.Panel.DanceRows(s), "Pickles").ToList();
        Assert.Contains(rows, x => x.Mixed);
        Assert.DoesNotContain(rows, o => o.Selected);
        Assert.Equal("Dance · Mixed", r.Panel.DanceTabText(s));
        r.Panel.PickRow(s, rows.Single(x => x.Key.Option == "[Nyameru] Shuffle Slow"));
        var pick = Assert.IsType<EditCommand.PickDance>(r.Edits[^1]);
        Assert.Equal(new[] { r.Id(0), r.Id(1) }, pick.EntryIds);
        Assert.True(pick.Replace);
        r.Queue.Click(r.Rows, r.Id(2), true, false);   // one without a dance: No change is mixed too
        Assert.False(r.Panel.NoDanceChange(r.Snap(), out bool mixedNone));
        Assert.True(mixedNone);
    }

    [Fact] // [AC-dances-vfx-6][EDGE-dances-vfx-46]
    public void VfxRows_ComboTagsChips_ConcreteInherited_UpdatesAfterEarlierCueRemoved()
    {
        var r = new CueGuiRig(C(Set("Pickles", "Flamethrower", "Red")), C(Set("Pickles", "Snow", "Heavy")), null);
        r.Queue.SelectOnly(r.Id(1));
        var rows = r.Panel.VfxRows(r.Snap());
        var flame = rows.Single(x => x.Group.Name == "Flamethrower");
        Assert.Equal("No change · Red", flame.Shown);
        Assert.Equal(1, flame.From);
        Assert.True(flame.On);
        var snow = rows.Single(x => x.Group.Name == "Snow");
        Assert.True(snow.SetHere);
        Assert.Equal("Heavy", snow.Shown);
        Assert.Equal("VFX · 1 changes", r.Panel.VfxTabText(r.Snap()));
        Assert.Equal(new[] { "Snow" }, CuePanelViewModel.Filter(rows, VfxChip.Changed).Select(x => x.Group.Name));
        Assert.Equal(new[] { "Flamethrower", "Snow" }, CuePanelViewModel.Filter(rows, VfxChip.On).Select(x => x.Group.Name).OrderBy(x => x));
        Assert.Equal(rows.Count, CuePanelViewModel.Filter(rows, VfxChip.All).Count());
        // #1's cue removed: the inherited value is the concrete one at Play again.
        r.SetCue(0, null);
        flame = r.Panel.VfxRows(r.Snap()).Single(x => x.Group.Name == "Flamethrower");
        Assert.Equal("No change · Off", flame.Shown);
        Assert.Null(flame.From);
        Assert.False(flame.On);
        var src = Src("CuePanel.cs");
        Assert.Contains("if (ImGuiComponents.IconButton(1, FontAwesomeIcon.Times)) vm.ClearGroup(s, row.Group);", src);
        Assert.Contains("else if (row.From is { } k) ImGui.TextColored(p.TextDim, string.Format(Strings.Cue.FromFmt, k));", src);
        Assert.Contains("if (ImGui.Selectable(Strings.Cue.NoChangeItem, !row.SetHere && !row.Mixed)) vm.ClearGroup(s, g);", src);
    }

    [Fact] // [EDGE-dances-vfx-72]
    public void PanelRows_SongModOff_WarningTooltip()
    {
        var r = new CueGuiRig(C(Set("Mixed", "VFX Options", "Lasers")), null);
        r.Live = Initial(r.Catalog, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))), ("Mixed", new ModState(false, new Dictionary<string, IReadOnlyList<string>>())));
        r.Queue.SelectOnly(r.Id(0));
        var row = r.Panel.VfxRows(r.Snap()).Single(x => x.Group.Name == "VFX Options");
        Assert.Equal(Strings.Cue.ProblemModOff, row.Warn);
        var line = Assert.Single(CueText.Lines(r.Rows[0].Cue, r.Catalog, r.Live));
        Assert.True(line.Warn);
        Assert.Contains("its mod is off", line.Tooltip);
        Assert.Contains("if (ImGui.IsItemHovered() && (nameCut || row.Warn != null)) ImGui.SetTooltip(row.Warn != null ? name + \"\\n\" + row.Warn : name);", Src("CuePanel.cs"));
    }

    [Fact] // [AC-dances-vfx-7][EDGE-dances-vfx-21]
    public void Footer_Copy_PasteReplacesAll_ClearSong_ApplyNowRuleAndRestartHint()
    {
        var cue = C(Set("Pickles", "Flamethrower", "Red"));
        var r = new CueGuiRig(cue, null, null);
        var p = r.Panel;
        p.Expand();
        r.Queue.SelectOnly(r.Id(0));
        p.Copy(r.Snap());
        Assert.Same(cue, p.Clipboard);
        r.Queue.Click(r.Rows, r.Id(2), false, true);
        Assert.False(CuePanelViewModel.CanCopy(p.Targets(r.Snap())));
        p.Paste(r.Snap());
        Assert.Equal(new[] { r.Id(0), r.Id(1), r.Id(2) }, r.LastEdit.EntryIds);
        Assert.Same(cue, Assert.IsType<CueEdit.Replace>(r.LastEdit.Edit).Cue);
        p.ClearSong(r.Snap());
        Assert.IsType<CueEdit.ClearAll>(r.LastEdit.Edit);
        // Apply now: one target, the playing song, transport OK.
        r.Queue.SelectOnly(r.Id(1));
        Assert.False(p.CanApplyNow(r.Snap()));
        r.Play(1);
        Assert.True(p.CanApplyNow(r.Snap()));
        p.ApplyNow(r.Snap());
        Assert.Equal(new EditCommand.ApplyCueNow(r.Id(1)), r.Edits[^1]);
        r.Transport = false;
        Assert.False(p.CanApplyNow(r.Snap()));
        r.Transport = true;
        r.Queue.Click(r.Rows, r.Id(2), true, false);
        Assert.False(p.CanApplyNow(r.Snap()));
        Assert.Contains("starts again", Strings.Cue.ApplyNowTip);
        Assert.Equal("playing song only", Strings.Cue.ApplyNowPlayingOnly);
        Assert.Contains("ImGui.TextColored(p.TextDim, can ? CuePanelViewModel.ApplyNowTip(s) : Strings.Cue.ApplyNowPlayingOnly);", Src("CuePanel.cs"));
    }

    [Fact] // [EDGE-dances-vfx-22][EDGE-dances-vfx-23]
    public void Panel_EmptyStates()
    {
        var r = new CueGuiRig();
        Assert.False(r.Panel.CanEdit(r.Snap(emptyCatalog: true)));
        r.Rows = new List<QueueRow>();
        Assert.Empty(r.Panel.Targets(r.Snap()));
        Assert.False(r.Panel.CanEdit(r.Snap()));
        r.Panel.ClearSong(r.Snap());
        Assert.Empty(r.Edits);   // nothing to edit: nothing posted
        var panel = Src("CuePanel.cs");
        Assert.Contains("ImGui.TextColored(p.TextDim, Strings.Cue.EmptyNoMods);", panel);
        Assert.Contains("if (ImGui.Button(Strings.Cue.OpenSettingsButton)) openSettings();", panel);
        Assert.Contains("ImGui.TextColored(p.TextDim, Strings.Cue.EmptyQueue);", panel);
        var window = Src("MainWindow.cs");
        Assert.Contains("if (s.Cue is not { } cv || cv.Catalog.IsEmpty) return;   // no dance & VFX mods: the queue looks as it always did", window);
        Assert.Contains("if (view != null && !view.Catalog.IsEmpty && queue.ShowChanges && row.Cue != null)", window);
    }

    [Fact] // [AC-dances-vfx-8][EDGE-dances-vfx-25]
    public void CueDrag_DropPostsEditCue_SelectsRow_SelectedAll_NoQueueEntryAdded_PreviewText()
    {
        var r = new CueGuiRig(C(Set("Pickles", "Dances", "NoiraXIV: Maitake")), null, null);
        var p = r.Panel;
        var dances = r.Catalog.Find("Pickles", "Dances")!;
        p.BeginDrag(dances, new[] { RunItDown });
        Assert.Equal("Dance: PA: Run It Down (replaces NoiraXIV: Maitake) · drop to set", p.Preview(r.Snap(), r.Id(1)));
        Assert.Equal("Dance: PA: Run It Down (replaces NoiraXIV: Maitake) · drop to set", p.Preview(r.Snap(), r.Id(0)));
        p.Drop(r.Snap(), r.Id(1));
        Assert.Equal(new[] { r.Id(1) }, r.LastEdit.EntryIds);
        Assert.Equal(new CueChange("Pickles", "Dances", new[] { RunItDown }).Key, Assert.IsType<CueEdit.Set>(r.LastEdit.Edit).Change.Key);
        Assert.Equal(new[] { r.Id(1) }, r.Queue.Selection);   // the song becomes the selection
        Assert.Null(p.Dragging);
        Assert.DoesNotContain(r.Edits, e => e is EditCommand.AddToQueue or EditCommand.InsertBefore);
        // Onto a selected row: every selected song.
        r.Queue.Click(r.Rows, r.Id(2), true, false);
        p.BeginDrag(r.Catalog.Find("Pickles", "Flamethrower")!, new[] { "Red" });
        Assert.Equal("VFX: Flamethrower: Red (replaces Off) · drop to set", p.Preview(r.Snap(), r.Id(2)));
        p.Drop(r.Snap(), r.Id(2));
        Assert.Equal(new[] { r.Id(1), r.Id(2) }, r.LastEdit.EntryIds);
        // Onto an unselected row: only that one, which becomes the selection.
        p.BeginDrag(dances, new[] { RunItDown });
        p.Drop(r.Snap(), r.Id(0));
        Assert.Equal(new[] { r.Id(0) }, r.LastEdit.EntryIds);
        Assert.Equal(new[] { r.Id(0) }, r.Queue.Selection);
    }

    [Fact] // [EDGE-dances-vfx-24]
    public void CueDrag_OffRowsOrCancelled_NoEdit()
    {
        var r = new CueGuiRig();
        var p = r.Panel;
        p.BeginDrag(r.Catalog.Find("Pickles", "Dances")!, new[] { RunItDown });
        p.Drop(r.Snap(), Guid.NewGuid());   // not a queue song
        Assert.Empty(r.Edits);
        p.BeginDrag(r.Catalog.Find("Pickles", "Dances")!, new[] { RunItDown });
        p.CancelDrag();
        p.Drop(r.Snap(), r.Id(0));
        Assert.Empty(r.Edits);
        var draw = Src("MainWindow.cs");
        Assert.Contains("else cue.CancelDrag();   // released off the songs: nothing changes", draw);
        Assert.Contains("if (ImGui.GetFrameCount() != lastDrawFrame + 1) cue.CancelDrag();", draw);
        Assert.Contains("cue.CancelDrag();", draw[draw.IndexOf("public override void OnClose()", StringComparison.Ordinal)..]);
    }
}
