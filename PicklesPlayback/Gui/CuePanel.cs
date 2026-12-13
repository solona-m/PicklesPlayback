using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

/// <summary>
/// The Dances &amp; VFX bar and panel, drawn in the library column after the library (over it while it slides up).
/// Everything it does goes through <see cref="CuePanelViewModel"/>.
/// </summary>
internal sealed class CuePanel(ThemePalette p, CuePanelViewModel vm, Action openSettings)
{
    /// <summary>The collapsed bar's height (40 px at the default font size).</summary>
    public static float BarHeight() => MathF.Round(ImGui.GetFontSize() * 40f / 17f);

    /// <summary>Draws the bar or the panel at the cursor, <paramref name="size"/> tall (the bar's height while collapsed).</summary>
    public void Draw(ControllerSnapshot s, Vector2 size)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, p.Surface with { W = 1f });
        bool shown = ImGui.BeginChild("##cuepanel", size, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();
        if (shown)
        {
            if (vm.Progress <= 0 && !vm.Open) DrawBar(s);
            else DrawPanel(s);
        }
        ImGui.EndChild();
    }

    private void DrawBar(ControllerSnapshot s)
    {
        var min = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        bool clicked = ImGui.InvisibleButton("##cuebar", size);
        bool hovered = ImGui.IsItemHovered();
        var max = min + size;
        Shiny.CueBar(p, min, max, hovered, false);
        float line = ImGui.GetTextLineHeight();
        var dl = ImGui.GetWindowDrawList();
        var at = new Vector2(min.X + 8, min.Y + (size.Y - line) / 2);
        ImGui.SetCursorScreenPos(at);
        Shiny.SparkleIcon(p.Highlight);
        string title = Strings.Cue.BarTitle;
        float x = at.X + line + 6;
        dl.AddText(new Vector2(x, at.Y), ImGui.GetColorU32(p.Highlight), title);
        x += ImGui.CalcTextSize(title).X + 10;
        string summary = vm.BarText(s);
        var (shownText, cut) = MiniMode.Ellipsize(summary, MathF.Max(0, max.X - size.Y - x), t => ImGui.CalcTextSize(t).X);
        dl.AddText(new Vector2(x, at.Y), ImGui.GetColorU32(p.TextDim), shownText);
        if (hovered) ImGui.SetTooltip(cut ? summary + "\n" + Strings.Cue.BarTip : Strings.Cue.BarTip);
        if (clicked) vm.Expand();
    }

    private void DrawPanel(ControllerSnapshot s)
    {
        var view = s.Cue ?? CueView.Empty;
        var style = ImGui.GetStyle();
        var winMin = ImGui.GetWindowPos();
        Shiny.CueBar(p, winMin, winMin + new Vector2(ImGui.GetWindowSize().X, BarHeight()), false, true);
        ImGui.SetCursorPos(new Vector2(style.WindowPadding.X, (BarHeight() - ImGui.GetFrameHeight()) / 2));

        // header: ‹ title › and the chevron
        bool any = s.Queue.Count > 0;
        ImGui.BeginDisabled(!any);
        ImGui.PushID("cue-prev");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.ChevronLeft)) vm.Step(s, -1);
        ImGui.PopID();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Cue.PrevTip);
        ImGui.SameLine();
        ImGui.PushID("cue-next");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.ChevronRight)) vm.Step(s, +1);
        ImGui.PopID();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Cue.NextTip);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Shiny.SparkleIcon(p.Highlight);
        ImGui.SameLine();
        float closeW = ImGui.GetFrameHeight() + style.FramePadding.X * 2;
        string header = vm.Header(s);
        var (headShown, headCut) = MiniMode.Ellipsize(header, MathF.Max(0, ImGui.GetContentRegionAvail().X - closeW - style.ItemSpacing.X), t => ImGui.CalcTextSize(t).X);
        ImGui.TextColored(p.Highlight, headShown);
        if (headCut && ImGui.IsItemHovered()) ImGui.SetTooltip(header);
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - closeW);
        ImGui.PushID("cue-collapse");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.ChevronDown)) vm.Collapse();
        ImGui.PopID();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Cue.CollapseTip);
        ImGui.SetCursorPosY(BarHeight() + style.ItemSpacing.Y);

        if (view.Catalog.IsEmpty)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(p.TextDim, Strings.Cue.EmptyNoMods);
            ImGui.PopTextWrapPos();
            if (ImGui.Button(Strings.Cue.OpenSettingsButton)) openSettings();
            return;
        }
        if (vm.Targets(s).Count == 0)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(p.TextDim, Strings.Cue.EmptyQueue);
            ImGui.PopTextWrapPos();
            return;
        }

        float footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetTextLineHeightWithSpacing() + style.ItemSpacing.Y;
        var request = vm.TakeTabRequest();
        if (ImGui.BeginTabBar("##cuetabs"))
        {
            if (ImGui.BeginTabItem(vm.DanceTabText(s) + "###cuetabdance", request == CueTab.Dance ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                vm.Tab = CueTab.Dance;
                if (ImGui.BeginChild("##cuedance", new Vector2(0, -footer))) DrawDanceTab(s);
                ImGui.EndChild();
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(vm.VfxTabText(s) + "###cuetabvfx", request == CueTab.Vfx ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                vm.Tab = CueTab.Vfx;
                if (ImGui.BeginChild("##cuevfx", new Vector2(0, -footer))) DrawVfxTab(s);
                ImGui.EndChild();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        DrawFooter(s);
    }

    // ------------------------------------------------------------------ dance tab

    private void DrawDanceTab(ControllerSnapshot s)
    {
        string search = vm.Search;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##cuesearch", Strings.Cue.SearchHint, ref search, 64)) vm.Search = search;

        bool none = vm.NoDanceChange(s, out bool mixedNone);
        if (ImGui.RadioButton(Strings.Cue.NoChangeRadio, none && !mixedNone)) vm.ClearDances(s);
        ImGui.SameLine();
        ImGui.TextColored(p.TextDim, mixedNone ? Strings.Cue.Mixed : vm.NoChangeText(s));

        var rows = vm.DanceRows(s);
        if (rows.Count == 0)
        {
            ImGui.TextColored(p.TextDim, vm.Search.Trim().Length > 0 ? Strings.Cue.NoMatches : Strings.Cue.NoDanceGroups);
            return;
        }
        for (int gi = 0; gi < rows.Count; gi++)
        {
            var row = rows[gi];
            ImGui.PushID(gi);
            ImGui.Spacing();
            ImGui.TextColored(row.Warn != null ? p.Warn : p.AccentBright, row.Heading);
            if (row.Warn != null && ImGui.IsItemHovered()) ImGui.SetTooltip(row.Warn);
            if (row.Mixed) { ImGui.SameLine(); ImGui.TextColored(p.Warn, Strings.Cue.Mixed); }
            for (int oi = 0; oi < row.Options.Count; oi++)
            {
                var o = row.Options[oi];
                ImGui.PushID(oi);
                Shiny.Grip(p, "##grip");
                bool gripDrag = ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4);
                if (ImGui.IsItemHovered() && vm.Dragging == null) ImGui.SetTooltip(Strings.Cue.GripTip);
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Text, o.Selected ? p.Highlight : p.Text);
                string label = LibraryViewModel.Label(LibraryViewModel.Safe(o.Short));
                if (row.Group.Type == GroupType.Multi)
                {
                    bool on = o.Selected;
                    if (ImGui.Checkbox(label + "##o", ref on)) vm.ToggleMulti(s, row.Group, o.Name, on);
                }
                else if (ImGui.RadioButton(label + "##o", o.Selected)) vm.Pick(s, row.Group, new[] { o.Name });
                ImGui.PopStyleColor();
                bool rowDrag = ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4);
                if (gripDrag || rowDrag) vm.BeginDrag(row.Group, new[] { o.Name });
                if (o.Creator != null)
                {
                    string creator = LibraryViewModel.Safe(o.Creator);
                    float w = ImGui.CalcTextSize(creator).X;
                    ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - w));
                    ImGui.TextColored(p.TextDim, creator);
                }
                ImGui.PopID();
            }
            ImGui.PopID();
        }
    }

    // ------------------------------------------------------------------ VFX tab

    private void DrawVfxTab(ControllerSnapshot s)
    {
        var rows = vm.VfxRows(s);
        if (rows.Count == 0) { ImGui.TextColored(p.TextDim, Strings.Cue.NoVfxGroups); return; }
        int changed = CuePanelViewModel.Filter(rows, VfxChip.Changed).Count(), on = CuePanelViewModel.Filter(rows, VfxChip.On).Count();
        Chip(VfxChip.All, string.Format(Strings.Cue.ChipAllFmt, rows.Count) + "###chipall");
        ImGui.SameLine();
        Chip(VfxChip.Changed, string.Format(Strings.Cue.ChipChangedFmt, changed) + "###chipchanged");
        ImGui.SameLine();
        Chip(VfxChip.On, string.Format(Strings.Cue.ChipOnFmt, on) + "###chipon");

        float nameW = ImGui.GetContentRegionAvail().X * 0.38f;
        string? lastMod = null;
        int i = 0;
        foreach (var row in CuePanelViewModel.Filter(rows, vm.Chip))
        {
            ImGui.PushID(i++);
            if (row.Group.Mod != lastMod)
            {
                lastMod = row.Group.Mod;
                ImGui.Spacing();
                ImGui.TextColored(p.TextDim, row.ModName);
            }
            Shiny.Grip(p, "##grip");
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)) vm.BeginDrag(row.Group, row.Value);
            if (ImGui.IsItemHovered() && vm.Dragging == null) ImGui.SetTooltip(Strings.Cue.GripTip);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var color = row.Warn != null ? p.Warn : row.SetHere ? p.AccentBright : p.Text;
            string name = LibraryViewModel.Safe(row.Group.Name);
            var (nameShown, nameCut) = MiniMode.Ellipsize(name, nameW, t => ImGui.CalcTextSize(t).X);
            ImGui.TextColored(color, nameShown);
            if (ImGui.IsItemHovered() && (nameCut || row.Warn != null)) ImGui.SetTooltip(row.Warn != null ? name + "\n" + row.Warn : name);
            ImGui.SameLine(ImGui.GetCursorStartPos().X + ImGui.GetFrameHeight() + nameW);
            float tagW = ImGui.CalcTextSize(Strings.Cue.SetHere).X + ImGui.GetFrameHeight() * 1.6f;
            ImGui.SetNextItemWidth(MathF.Max(60, ImGui.GetContentRegionAvail().X - tagW));
            ImGui.PushStyleColor(ImGuiCol.Text, row.SetHere ? p.AccentBright : p.TextDim);
            bool open = ImGui.BeginCombo("##vfx", LibraryViewModel.Label(row.Shown));
            ImGui.PopStyleColor();
            if (open)
            {
                DrawVfxChoices(s, row);
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            if (row.SetHere)
            {
                ImGui.TextColored(p.AccentBright, Strings.Cue.SetHere);
                ImGui.SameLine();
                if (ImGuiComponents.IconButton(1, FontAwesomeIcon.Times)) vm.ClearGroup(s, row.Group);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Cue.ClearOneTip);
            }
            else if (row.From is { } k) ImGui.TextColored(p.TextDim, string.Format(Strings.Cue.FromFmt, k));
            else ImGui.NewLine();
            ImGui.PopID();
        }
    }

    private void Chip(VfxChip chip, string label)
    {
        bool on = vm.Chip == chip;
        if (on) ImGui.PushStyleColor(ImGuiCol.Button, p.Accent);
        if (ImGui.SmallButton(label)) vm.Chip = chip;
        if (on) ImGui.PopStyleColor();
    }

    private void DrawVfxChoices(ControllerSnapshot s, VfxRow row)
    {
        var g = row.Group;
        if (ImGui.Selectable(Strings.Cue.NoChangeItem, !row.SetHere && !row.Mixed)) vm.ClearGroup(s, g);
        if (g.Type == GroupType.Multi)
        {
            ImGui.Separator();
            for (int i = 0; i < g.Options.Count; i++)
            {
                string o = g.Options[i].Name;
                bool on = row.Value.Contains(o);
                if (ImGui.Checkbox(LibraryViewModel.Label(LibraryViewModel.Safe(o)) + "##m" + i, ref on)) vm.ToggleMulti(s, g, o, on);
            }
            return;
        }
        for (int i = 0; i < g.Options.Count; i++)
        {
            string o = g.Options[i].Name;
            bool sel = row.SetHere && row.Value.Count == 1 && row.Value[0] == o;
            if (ImGui.Selectable(LibraryViewModel.Label(LibraryViewModel.Safe(o)) + "##s" + i, sel)) vm.Pick(s, g, new[] { o });
        }
    }

    // ------------------------------------------------------------------ footer

    private void DrawFooter(ControllerSnapshot s)
    {
        var t = vm.Targets(s);
        ImGui.Separator();
        ImGui.BeginDisabled(!CuePanelViewModel.CanCopy(t));
        if (ImGui.Button(Strings.Cue.CopyButton)) vm.Copy(s);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(CuePanelViewModel.CanCopy(t) ? Strings.Cue.CopyTip : Strings.Cue.CopyNeedsOne);
        ImGui.SameLine();
        ImGui.BeginDisabled(vm.Clipboard == null);
        if (ImGui.Button(Strings.Cue.PasteButton)) vm.Paste(s);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(vm.Clipboard == null ? Strings.Cue.PasteEmpty : Strings.Cue.PasteTip);
        ImGui.SameLine();
        if (ImGui.Button(Strings.Cue.ClearSongButton)) vm.ClearSong(s);
        ImGui.SameLine();
        bool can = vm.CanApplyNow(s);
        ImGui.BeginDisabled(!can);
        if (ImGui.Button(Strings.Cue.ApplyNowButton)) vm.ApplyNow(s);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(can ? CuePanelViewModel.ApplyNowTip(s) : Strings.Cue.ApplyNowPlayingOnly);
        ImGui.TextColored(p.TextDim, can ? CuePanelViewModel.ApplyNowTip(s) : Strings.Cue.ApplyNowPlayingOnly);
    }
}
