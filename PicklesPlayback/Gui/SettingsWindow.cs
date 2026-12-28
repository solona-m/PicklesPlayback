using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.Interface.Utility.Raii;
using PicklesPlayback.Emotes;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;
using PicklesPlayback.PlayerSync;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

internal sealed class SettingsWindow : Window
{
    private readonly Func<ControllerSnapshot> snapshot;
    private readonly SettingsViewModel vm;
    private readonly ThemePalette p = PickleTheme.Palette;
    private ThemeScope? scope;
    private readonly Action showTour;
    private readonly FileDialogManager fileDialog = new();
    private readonly LogSaveViewModel logVm;
    private readonly Version runtime;
    private readonly bool playerSyncAvailable;

    /// <summary>The DJ mod updates section; set by the plugin after construction.</summary>
    public ModUpdateViewModel? ModUpdate { get; set; }

    public SettingsWindow(Func<ControllerSnapshot> snapshot, Action<EditCommand> post, Func<string, DateTimeOffset, LogSaveResult> saveLog,
                          Action showTour, Version runtime)
        : base(Strings.Settings.Title + "###PicklesPlaybackSettings")
    {
        this.snapshot = snapshot;
        this.showTour = showTour;
        this.runtime = runtime;
        playerSyncAvailable = PlayerSyncTokenRefresh.RuntimeSupported(runtime);
        vm = new SettingsViewModel(post);
        logVm = new LogSaveViewModel(saveLog, () => DateTimeOffset.Now,
                                     (title, start, picked) => fileDialog.OpenFolderDialog(title, picked, start, false),
                                     Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 300), MaximumSize = new Vector2(1600, 1600) };
        Size = new Vector2(520, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    private int titleGeneration = -1;

    public override void PreDraw()
    {
        if (titleGeneration != Strings.Generation)   // a language change: once, not every frame
        {
            WindowName = Strings.Settings.Title + "###PicklesPlaybackSettings";
            titleGeneration = Strings.Generation;
        }
        scope = new ThemeScope(p);
    }

    public override void OnOpen() => vm.WindowOpened();

    /// <summary>What "Open settings" and /pickles config do: opens it, or brings it to the front, on the Mods tab. Never closes it.</summary>
    public void Open()
    {
        if (!IsOpen) { IsOpen = true; return; }   // OnOpen asks for the Mods tab
        vm.ShowModsTab();
        BringToFront();
    }

    public override void OnClose()
    {
        vm.WindowClosed();
        logVm.WindowClosed();
        fileDialog.Reset();
    }

    public override void PostDraw()
    {
        fileDialog.Draw();   // inside the theme scope, so the picker is themed too
        scope?.Dispose();
        scope = null;
    }

    private void DrawModUpdate(ModUpdateViewModel m)
    {
        var t = Strings.ModUpdate;
        Shiny.SectionHeading(p, t.Head, t.Help);
        var (status, warn) = m.StatusText();
        Wrapped(warn ? p.Warn : p.Text, status);
        if (m.ReviewText is { } review) Wrapped(p.Warn, review);
        if (m.OldWingsText is { } oldWings) Wrapped(p.Warn, oldWings);
        if (m.ShowRemoveOldWings)
        {
            if (ImGui.Button(Strings.ModUpdate.OldWingsButton)) m.RemoveOldWings();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(m.RemoveOldWingsTip);
        }
        if (m.OldWingsKeptText is { } oldKept) Wrapped(p.TextDim, oldKept);
        bool auto = m.Auto;
        if (ImGui.Checkbox(Strings.ModUpdate.AutoCheck, ref auto)) m.ToggleAuto();
        using (ImRaii.Disabled(!m.CheckNowEnabled))
            if (ImGui.Button(Strings.ModUpdate.CheckNowButton)) m.CheckNow();
        if (m.ShowUpdateNow)
        {
            ImGui.SameLine();
            if (ImGui.Button(Strings.ModUpdate.UpdateNowButton)) m.UpdateNow();
            if (m.UpdateNowWarning is { } w) Wrapped(p.Warn, w);
        }
        foreach (var copy in m.Copies)
            if (ImGui.Selectable(copy + "##modupdate-copy-" + copy)) m.ChooseCopy(copy);
        if (m.Copies.Count > 0) Wrapped(p.TextDim, t.CopyPrompt);
    }

    // Help and warning lines wrap at the window edge.
    private static void Wrapped(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    private void DrawOnPlay(ControllerSnapshot s)
    {
        var e = s.PlayEmote ?? PlayEmoteView.Initial;
        Shiny.SectionHeading(p, Strings.Settings.HeadOnPlay);
        bool on = e.Enabled;
        if (ImGui.Checkbox(Strings.Settings.EmoteOnPlayCheck, ref on)) vm.ToggleEmote(s);
        Shiny.HelpMarker(p, Messages.EmoteHelp);
        using (ImRaii.Disabled(!e.Enabled))
            DrawEmoteCombo(Strings.Settings.EmoteCombo, "##emotesearch", e, vm.EmoteFilter, f => vm.EmoteFilter = f, vm.PickEmote);
        foreach (var hint in SettingsViewModel.EmoteHints(e)) Wrapped(p.Warn, hint);
    }

    private void DrawOnStop(ControllerSnapshot s)
    {
        var e = s.StopEmote ?? PlayEmoteView.Initial;
        Shiny.SectionHeading(p, Strings.Settings.HeadOnStop);
        bool on = e.Enabled;
        if (ImGui.Checkbox(Strings.Settings.StopEmoteCheck, ref on)) vm.ToggleStopEmote(s);
        Shiny.HelpMarker(p, Messages.StopEmoteHelp);
        using (ImRaii.Disabled(!e.Enabled))
            DrawEmoteCombo(Strings.Settings.StopEmoteCombo, "##stopemotesearch", e, vm.StopEmoteFilter, f => vm.StopEmoteFilter = f, vm.PickStopEmote);
        foreach (var hint in SettingsViewModel.StopEmoteHints(e, s.PlayEmote)) Wrapped(p.Warn, hint);
    }

    private void DrawExpression(ControllerSnapshot s)
    {
        var e = s.ExpressionEmote ?? PlayEmoteView.Initial;
        Shiny.SectionHeading(p, Strings.Settings.HeadExpression);
        bool on = e.Enabled;
        if (ImGui.Checkbox(Strings.Settings.ExpressionEmoteCheck, ref on)) vm.ToggleExpression(s);
        Shiny.HelpMarker(p, Messages.ExpressionEmoteHelp);
        using (ImRaii.Disabled(!e.Enabled))
            DrawEmoteCombo(Strings.Settings.ExpressionCombo, "##expressionsearch", e, vm.ExpressionFilter, f => vm.ExpressionFilter = f, vm.PickExpression,
                           expressionList: true);
        foreach (var hint in SettingsViewModel.ExpressionHints(e)) Wrapped(p.Warn, hint);
    }

    private void DrawHonorific(ControllerSnapshot s)
    {
        Shiny.SectionHeading(p, Strings.Settings.HeadHonorific);
        bool on = s.HonorificTitleEnabled;
        if (ImGui.Checkbox(Strings.Settings.HonorificTitleCheck, ref on)) vm.ToggleHonorificTitle(s);
        Shiny.HelpMarker(p, Strings.Settings.HonorificHelp);
        using (ImRaii.Disabled(!s.HonorificTitleEnabled))
        {
            bool above = s.HonorificTitleAbove;
            if (ImGui.Checkbox(Strings.Settings.HonorificAboveCheck, ref above)) vm.ToggleHonorificAbove(s);
        }
        if (SettingsViewModel.HonorificHint(s) is { } hint) Wrapped(hint.Warn ? p.Warn : p.TextDim, hint.Text);
    }

    private void DrawTitleVfx(ControllerSnapshot s)
    {
        Shiny.SectionHeading(p, Strings.Settings.HeadTitleVfx);
        bool on = s.TitleVfxEnabled;
        if (ImGui.Checkbox(Strings.Settings.TitleVfxCheck, ref on)) vm.ToggleTitleVfx(s);
        Shiny.HelpMarker(p, Strings.Settings.TitleVfxHelp);
        if (SettingsViewModel.TitleVfxHint(s) is { } hint) Wrapped(p.Warn, hint);
    }

    private void DrawSongSwap(ControllerSnapshot s)
    {
        Shiny.SectionHeading(p, Strings.Settings.HeadExperimental);
        bool on = s.SongSwapEnabled;
        if (ImGui.Checkbox(Strings.Settings.SongSwapCheck, ref on)) vm.ToggleSongSwap(s);
        Shiny.HelpMarker(p, Strings.Settings.SongSwapHelp);
        if (SettingsViewModel.SongSwapHint(s) is { } hint) Wrapped(p.Warn, hint);
        DrawCueSwap(s);
    }

    // Player Sync's token refresh (docs/design/player-sync-token-refresh.md): greyed out and unticked on an unchecked runtime.
    private void DrawPlayerSync(ControllerSnapshot s)
    {
        Shiny.SectionHeading(p, Strings.Settings.HeadPlayerSync);
        bool on = SettingsViewModel.RenewPlayerSyncTicked(s, playerSyncAvailable);
        using (ImRaii.Disabled(!playerSyncAvailable))
            if (ImGui.Checkbox(Strings.Settings.RenewPlayerSyncCheck, ref on)) vm.ToggleRenewPlayerSyncToken(s);
        Shiny.HelpMarker(p, Strings.Settings.RenewPlayerSyncHelp);
        if (SettingsViewModel.RenewPlayerSyncHint(runtime) is { } hint) Wrapped(p.Warn, hint);
    }

    // Dances and VFX without a redraw: nested under the song swap, which it needs (docs/design/dance-vfx-swap.md).
    private void DrawCueSwap(ControllerSnapshot s)
    {
        ImGui.Indent();
        using (ImRaii.Disabled(!s.SongSwapEnabled))
        {
            bool on = s.CueSwapEnabled;
            if (ImGui.Checkbox(Strings.Settings.CueSwapCheck, ref on)) vm.ToggleCueSwap(s);
            Shiny.HelpMarker(p, Strings.Settings.CueSwapHelp);
            var e = s.CueSwapEmote ?? PlayEmoteView.Initial with { Enabled = false };
            using (ImRaii.Disabled(!s.CueSwapEnabled))
            {
                if (ImGui.RadioButton(Strings.Settings.CueSwapLoopRadio, s.CueSwapMode == DanceRerunMode.RestartLoop)) vm.PickCueSwapMode(DanceRerunMode.RestartLoop);
                if (ImGui.RadioButton(Strings.Settings.CueSwapChosenRadio, s.CueSwapMode == DanceRerunMode.ChosenEmote)) vm.PickCueSwapMode(DanceRerunMode.ChosenEmote);
                using (ImRaii.Disabled(s.CueSwapMode != DanceRerunMode.ChosenEmote))
                    DrawEmoteCombo(Strings.Settings.CueSwapEmoteCombo, "##cueswapemotesearch", e, vm.CueSwapEmoteFilter, f => vm.CueSwapEmoteFilter = f, vm.PickCueSwapEmote);
            }
            foreach (var hint in SettingsViewModel.CueSwapEmoteHints(e, s.CueSwapEmoteLoops)) Wrapped(p.Warn, hint);
        }
        ImGui.Unindent();
    }

    // Each picker passes its own ImGui ids, so the pickers never share open or search state.
    private void DrawEmoteCombo(string comboLabel, string searchId, PlayEmoteView e, string filter, Action<string> setFilter, Action<ushort> pick,
                                bool expressionList = false)
    {
        ImGui.SetNextItemWidth(ImGui.CalcTextSize("Step Dance (/stepdance)").X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2 + 8);
        if (!ImGui.BeginCombo(comboLabel, SettingsViewModel.EmotePreview(e, expressionList))) return;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint(searchId, Strings.Settings.Search, ref filter, 64)) setFilter(filter);
        var shown = SettingsViewModel.FilterEmotes(e.Choices, filter);
        if (shown.Count == 0) ImGui.TextColored(p.TextDim, expressionList ? Strings.Settings.NoExpressionMatches : Strings.Settings.NoEmoteMatches);
        foreach (var c in shown)
            if (ImGui.Selectable(LibraryViewModel.Safe(c.Label) + "##" + c.Id, e.Effective?.Id == c.Id)) pick(c.Id);
        ImGui.EndCombo();
    }

    private Vector4 RoleColor(CueRole r) => r switch { CueRole.Dance => p.Highlight, CueRole.Vfx => p.AccentBright, _ => p.TextDim };

    // Dances & VFX: a dropdown of every mod, most dances and VFX first; the ticked ones listed under it with their groups' role combos.
    private void DrawCueMods(ControllerSnapshot s)
    {
        var cues = s.Cues;
        Shiny.SectionHeading(p, Strings.Cue.Head, Strings.Cue.SettingsHelp);
        if (cues.Choices.Count == 0) ImGui.TextColored(p.TextDim, s.Scanning ? Strings.Settings.LookingForSongMods : cues.FullScanDone ? Strings.Cue.NoneFound : Strings.Cue.NoneTicked);
        var refused = SettingsViewModel.CueModMessage(s);
        var ticked = SettingsViewModel.TickedCueMods(cues.Choices);
        var rows = SettingsViewModel.FilterCueMods(SettingsViewModel.CuePickerOrder(cues.Choices), vm.CueModFilter);
        DrawModPicker("##cuemods", "##cuemodsearch", "##cuemodlist", SettingsViewModel.PickerPreview(ticked.Count, cues.Choices.Count),
                      cues.Choices.Count == 0, vm.CueModFilter, f => vm.CueModFilter = f, refused,
                      cues.FullScanDone ? null : Strings.Cue.NoFullScan, () => ImGui.Button(Strings.Cue.RescanButton), rows.Count, i =>
        {
            var m = rows[i];
            ImGui.PushID(m.Directory);
            DrawCountCell(SettingsViewModel.CueCountCell(m), m.Missing);
            bool on = m.Ticked;
            if (ImGui.Checkbox(LibraryViewModel.Label(LibraryViewModel.Safe(m.Name)) + "###tick", ref on)) vm.ToggleCueMod(s, m.Directory);
            var note = SettingsViewModel.CueModNote(m, withCount: false);
            if (note.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(m.Missing ? p.Warn : p.TextDim, note);
            }
            ImGui.PopID();
        });
        if (ticked.Count == 0 && cues.Choices.Count > 0) ImGui.TextColored(p.TextDim, Strings.Cue.NoneTicked);
        ImGui.PushID("cueticked");
        foreach (var m in ticked)
        {
            ImGui.PushID(m.Directory);
            bool on = true;
            if (ImGui.Checkbox(LibraryViewModel.Label(LibraryViewModel.Safe(m.Name)) + "###tick", ref on)) vm.ToggleCueMod(s, m.Directory);
            var note = SettingsViewModel.CueModNote(m);
            if (note.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(m.Missing ? p.Warn : p.TextDim, note);
            }
            DrawCueGroups(m);
            ImGui.PopID();
        }
        ImGui.PopID();
        if (refused != null) Wrapped(p.Warn, refused);
        if (ImGui.Button(Strings.Cue.RescanButton)) vm.Rescan(full: true);
        Wrapped(p.TextDim, cues.FullScanDone ? Strings.Cue.SuggestHint : Strings.Cue.NoFullScan);
        bool rerun = cues.RerunEmote;
        if (ImGui.Checkbox(Strings.Cue.RerunEmoteCheck, ref rerun)) vm.ToggleCueRerun(s);
    }

    private void DrawCueGroups(CueModChoice m)
    {
        ImGui.Indent();
        float comboWidth = ImGui.CalcTextSize(Strings.Cue.RoleLeave).X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2 + 8;
        for (int g = 0; g < m.Groups.Count; g++)
        {
            var group = m.Groups[g];
            ImGui.PushID(g);
            ImGui.SetNextItemWidth(comboWidth);
            using (ImRaii.Disabled(group.Locked))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, RoleColor(group.Role));
                bool open = ImGui.BeginCombo("###role" + g, SettingsViewModel.RoleName(group.Role));
                ImGui.PopStyleColor();
                if (open)
                {
                    foreach (var r in new[] { CueRole.Dance, CueRole.Vfx, CueRole.LeaveAlone })
                        if (ImGui.Selectable(SettingsViewModel.RoleName(r) + "###r" + (int)r, group.Role == r)) vm.PickRole(group, r);
                    ImGui.EndCombo();
                }
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(LibraryViewModel.Safe(group.Name));
            ImGui.SameLine();
            ImGui.TextColored(p.TextDim, SettingsViewModel.CueGroupInfo(group) + (group.Guessed && !group.Locked ? " " + Strings.Cue.Guessed : ""));
            ImGui.PopID();
        }
        ImGui.Unindent();
    }

    // One mod dropdown (Song mods, Dances & VFX): a search box, the refusal and the no-full-scan hint, then checkbox rows.
    // The popup's height is capped from its parts, so only the row list scrolls and the search box stays at the top.
    private void DrawModPicker(string comboLabel, string searchId, string listId, string preview, bool disabled, string filter, Action<string> setFilter,
                               string? refusal, string? noScanHint, Func<bool>? rescanButton, int rows, Action<int> drawRow)
    {
        float width = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(width);
        var style = ImGui.GetStyle();
        float rowH = ImGui.GetFrameHeightWithSpacing();
        float listH = rows == 0 ? ImGui.GetTextLineHeight() : SettingsViewModel.PickerListHeight(rows, rowH);
        float wrap = width - 2 * style.WindowPadding.X;
        float textH = WrappedHeight(refusal, wrap) + WrappedHeight(noScanHint, wrap);
        float buttonH = noScanHint != null ? rowH : 0;
        float maxH = SettingsViewModel.PickerPopupMaxHeight(rowH, textH, buttonH, listH, style.WindowPadding.Y, rowH);
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(float.MaxValue, maxH));
        using var disabledScope = ImRaii.Disabled(disabled);   // spans the whole combo: never ends inside the popup
        if (!ImGui.BeginCombo(comboLabel, preview))
        {
            if (filter.Length > 0) setFilter("");
            return;
        }
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint(searchId, Strings.Settings.Search, ref filter, 64)) setFilter(filter);
        if (noScanHint != null)
        {
            Wrapped(p.TextDim, noScanHint);
            if (rescanButton?.Invoke() == true) vm.Rescan(full: true);
        }
        if (rows == 0) ImGui.TextColored(p.TextDim, Strings.Settings.NoModMatches);
        else
        {
            ImGui.BeginChild(listId, new Vector2(0, listH));
            for (int i = 0; i < rows; i++) drawRow(i);
            ImGui.EndChild();
        }
        // Under the rows: a refusal that comes and goes with each tick never moves a row under the cursor.
        if (refusal != null) Wrapped(p.Warn, refusal);
        ImGui.EndCombo();
    }

    // A fixed-width count before a dropdown row's checkbox, so a long name never hides it; null leaves it blank.
    private void DrawCountCell(int? n, bool warn)
    {
        ImGui.AlignTextToFramePadding();
        float width = ImGui.CalcTextSize("0000").X;
        float x = ImGui.GetCursorPosX();
        if (n is { } count) ImGui.TextColored(warn ? p.Warn : p.TextDim, count.ToString());
        else ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight()));   // an item on this row, so the checkbox stays on it
        ImGui.SameLine(x + width + ImGui.GetStyle().ItemSpacing.X);
    }

    private static float WrappedHeight(string? text, float wrapWidth) =>
        text == null ? 0 : ImGui.CalcTextSize(text, false, wrapWidth).Y + ImGui.GetStyle().ItemSpacing.Y;

    public override void Draw()
    {
        var s = snapshot();
        vm.Sync(s);
        Shiny.GradientHeader(p, Strings.Settings.Header, "", 28);

        if (ImGui.BeginTabBar("##settingstabs"))
        {
            bool mods = vm.TakeModsTabRequest();   // inside the bar's if: a frame the bar doesn't draw keeps the request
            if (ImGui.BeginTabItem(Strings.Settings.ModsTabItem, mods ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                TabBody(DrawModsTab, s);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(Strings.Settings.PlaybackTabItem))
            {
                TabBody(DrawPlaybackTab, s);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(Strings.Settings.CharacterTabItem))
            {
                TabBody(DrawCharacterTab, s);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(Strings.Settings.AdvancedTabItem))
            {
                TabBody(DrawAdvancedTab, s);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(Strings.Tour.HelpTabItem))
            {
                TabBody(DrawHelpTab, s);
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
    }

    // Only the tab's content scrolls; the header and the tab row stay. Each tab item pushes its id, so each tab keeps its own scroll.
    private static void TabBody(Action<ControllerSnapshot> draw, ControllerSnapshot s)
    {
        if (ImGui.BeginChild("##settingsbody", Vector2.Zero, false, ImGuiWindowFlags.AlwaysUseWindowPadding)) draw(s);
        ImGui.EndChild();
    }

    private void DrawModsTab(ControllerSnapshot s)
    {
        Shiny.SectionHeading(p, Strings.Settings.HeadSongMods);
        Wrapped(p.TextDim, s.SongModsChosen ? Strings.Settings.YourChoice : Strings.Settings.PickedAuto);
        foreach (var (text, warn) in SettingsViewModel.FollowingText(s)) Wrapped(warn ? p.Warn : p.TextDim, LibraryViewModel.Safe(text));
        if (s.SongMods.Count == 0) ImGui.TextColored(p.TextDim, s.Scanning ? Strings.Settings.LookingForSongMods : Strings.Settings.NoSongModFound);
        var refused = SettingsViewModel.SongModMessage(s);
        var songRows = SettingsViewModel.FilterSongMods(SettingsViewModel.SongPickerOrder(s.SongMods), vm.SongModFilter);
        int chosen = s.SongMods.Count(m => m.Selected);
        DrawModPicker("##songmods", "##songmodsearch", "##songmodlist", SettingsViewModel.PickerPreview(chosen, s.SongMods.Count),
                      s.SongMods.Count == 0, vm.SongModFilter, f => vm.SongModFilter = f, refused,
                      s.Cues.FullScanDone ? null : Strings.Cue.NoFullScan, () => ImGui.Button(Strings.Settings.RescanButton), songRows.Count, i =>
        {
            var m = songRows[i];
            ImGui.PushID(m.Directory);
            DrawCountCell(m.Songs, m.Missing);
            bool on = m.Selected;
            if (ImGui.Checkbox(LibraryViewModel.Label(LibraryViewModel.Safe(m.Missing ? string.Format(Strings.Settings.NotFoundFmt, m.Name) : m.Name)) + "###tick", ref on)) vm.ToggleSongMod(s, m.Directory);
            ImGui.PopID();
        });
        ImGui.PushID("songchosen");
        foreach (var m in SettingsViewModel.OrderSongMods(s.SongMods).Where(m => m.Selected))
        {
            ImGui.PushID(m.Directory);
            bool on = true;
            if (ImGui.Checkbox(LibraryViewModel.Label(LibraryViewModel.Safe(m.Missing ? string.Format(Strings.Settings.NotFoundFmt, m.Name) : string.Format(Strings.Settings.SongsFmt, m.Name, m.Songs))) + "###tick", ref on)) vm.ToggleSongMod(s, m.Directory);
            ImGui.PopID();
        }
        ImGui.PopID();
        if (refused != null) Wrapped(p.Warn, refused);
        if (ImGui.Button(Strings.Settings.RescanButton)) vm.Rescan(full: true);
        if (s.ScanProblems > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(p.Warn, string.Format(Strings.Settings.ScanProblemsFmt, s.ScanProblems));
        }

        ImGui.Spacing();
        DrawCueMods(s);

        if (ModUpdate != null)
        {
            ImGui.Spacing();
            DrawModUpdate(ModUpdate);
        }
    }

    private void DrawPlaybackTab(ControllerSnapshot s)
    {
        Shiny.SectionHeading(p, Strings.Settings.HeadSongSwitch);
        float delay = vm.Delay;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderFloat(Strings.Settings.DelaySlider, ref delay, 0f, Configuration.MaxDelaySeconds, "%.1f")) vm.DelayChanged(delay);
        if (ImGui.IsItemDeactivatedAfterEdit()) vm.DelayDeactivated(s);
        Shiny.HelpMarker(p, Messages.DelayHelp);   // after the commit line: the marker becomes the last item

        ImGui.Spacing();
        Shiny.SectionHeading(p, Strings.Settings.HeadFilterCompatible);
        bool auto = s.AutoFilterCompatible;
        if (ImGui.Checkbox(Strings.Settings.AutoFilterCompatibleCheck, ref auto)) vm.ToggleAutoFilterCompatible(s);
        Shiny.HelpMarker(p, Messages.AutoFilterCompatibleHelp);
        int range = vm.EnergyRange;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderInt(Strings.Settings.EnergyRangeSlider, ref range, 0, Configuration.MaxCompatibleEnergyRange, "%d", ImGuiSliderFlags.AlwaysClamp)) vm.EnergyRangeChanged(range);
        if (ImGui.IsItemDeactivatedAfterEdit()) vm.EnergyRangeDeactivated(s);
        Shiny.HelpMarker(p, Messages.CompatibleEnergyRangeHelp);
    }

    private void DrawCharacterTab(ControllerSnapshot s)
    {
        DrawOnPlay(s);

        ImGui.Spacing();
        DrawOnStop(s);

        ImGui.Spacing();
        DrawExpression(s);

        ImGui.Spacing();
        DrawHonorific(s);

        ImGui.Spacing();
        DrawTitleVfx(s);
    }

    private void DrawAdvancedTab(ControllerSnapshot s)
    {
        DrawSongSwap(s);

        ImGui.Spacing();
        DrawPlayerSync(s);
    }

    private void DrawHelpTab(ControllerSnapshot s)
    {
        // Not before songs load: a tour of empty panes would use up the real first one.
        bool ready = s.LibraryLoaded && s.Library.Songs.Count > 0;
        ImGui.BeginDisabled(!ready);
        if (ImGui.Button(Strings.Tour.ReplayButton)) showTour();
        ImGui.EndDisabled();
        if (!ready && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Messages.TourNeedsSongs);

        ImGui.BeginDisabled(logVm.Busy);
        if (ImGui.Button(Strings.Settings.SaveLogsButton)) logVm.Click();
        ImGui.EndDisabled();
        Shiny.HelpMarker(p, Strings.Settings.SaveLogsHelp);
        if (logVm.Status is { } status) Wrapped(status.Warn ? p.Warn : p.TextDim, status.Text);
    }
}
