using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.Interface.Utility.Raii;
using PicklesPlayback.Emotes;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;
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

    public SettingsWindow(Func<ControllerSnapshot> snapshot, Action<EditCommand> post, Func<string, DateTimeOffset, LogSaveResult> saveLog,
                          Action showTour)
        : base(Strings.Settings.Title + "###PicklesPlaybackSettings")
    {
        this.snapshot = snapshot;
        this.showTour = showTour;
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
        using (ImRaii.Disabled(!e.Enabled))
            DrawEmoteCombo(Strings.Settings.EmoteCombo, "##emotesearch", e, vm.EmoteFilter, f => vm.EmoteFilter = f, vm.PickEmote);
        Wrapped(p.TextDim, Messages.EmoteHelp);
        foreach (var hint in SettingsViewModel.EmoteHints(e)) Wrapped(p.Warn, hint);
    }

    private void DrawOnStop(ControllerSnapshot s)
    {
        var e = s.StopEmote ?? PlayEmoteView.Initial;
        Shiny.SectionHeading(p, Strings.Settings.HeadOnStop);
        bool on = e.Enabled;
        if (ImGui.Checkbox(Strings.Settings.StopEmoteCheck, ref on)) vm.ToggleStopEmote(s);
        using (ImRaii.Disabled(!e.Enabled))
            DrawEmoteCombo(Strings.Settings.StopEmoteCombo, "##stopemotesearch", e, vm.StopEmoteFilter, f => vm.StopEmoteFilter = f, vm.PickStopEmote);
        Wrapped(p.TextDim, Messages.StopEmoteHelp);
        foreach (var hint in SettingsViewModel.StopEmoteHints(e, s.PlayEmote)) Wrapped(p.Warn, hint);
    }

    private void DrawExpression(ControllerSnapshot s)
    {
        var e = s.ExpressionEmote ?? PlayEmoteView.Initial;
        Shiny.SectionHeading(p, Strings.Settings.HeadExpression);
        bool on = e.Enabled;
        if (ImGui.Checkbox(Strings.Settings.ExpressionEmoteCheck, ref on)) vm.ToggleExpression(s);
        using (ImRaii.Disabled(!e.Enabled))
            DrawEmoteCombo(Strings.Settings.ExpressionCombo, "##expressionsearch", e, vm.ExpressionFilter, f => vm.ExpressionFilter = f, vm.PickExpression,
                           expressionList: true);
        Wrapped(p.TextDim, Messages.ExpressionEmoteHelp);
        foreach (var hint in SettingsViewModel.ExpressionHints(e)) Wrapped(p.Warn, hint);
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

    public override void Draw()
    {
        var s = snapshot();
        vm.Sync(s);
        Shiny.GradientHeader(p, Strings.Settings.Header, "", 28);

        Shiny.SectionHeading(p, Strings.Settings.HeadSongSwitch);
        float delay = vm.Delay;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderFloat(Strings.Settings.DelaySlider, ref delay, 0f, Configuration.MaxDelaySeconds, "%.1f")) vm.DelayChanged(delay);
        if (ImGui.IsItemDeactivatedAfterEdit()) vm.DelayDeactivated(s);
        Wrapped(p.TextDim, Messages.DelayHelp);

        ImGui.Spacing();
        DrawOnPlay(s);

        ImGui.Spacing();
        DrawOnStop(s);

        ImGui.Spacing();
        DrawExpression(s);

        ImGui.Spacing();
        Shiny.SectionHeading(p, Strings.Settings.HeadFilterCompatible);
        bool auto = s.AutoFilterCompatible;
        if (ImGui.Checkbox(Strings.Settings.AutoFilterCompatibleCheck, ref auto)) vm.ToggleAutoFilterCompatible(s);
        Wrapped(p.TextDim, Messages.AutoFilterCompatibleHelp);
        int range = vm.EnergyRange;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderInt(Strings.Settings.EnergyRangeSlider, ref range, 0, Configuration.MaxCompatibleEnergyRange, "%d", ImGuiSliderFlags.AlwaysClamp)) vm.EnergyRangeChanged(range);
        if (ImGui.IsItemDeactivatedAfterEdit()) vm.EnergyRangeDeactivated(s);
        Wrapped(p.TextDim, Messages.CompatibleEnergyRangeHelp);

        ImGui.Spacing();
        Shiny.SectionHeading(p, Strings.Settings.HeadSongMods);
        Wrapped(p.TextDim, s.SongModsChosen ? Strings.Settings.YourChoice : Strings.Settings.PickedAuto);
        foreach (var (text, warn) in SettingsViewModel.FollowingText(s)) Wrapped(warn ? p.Warn : p.TextDim, LibraryViewModel.Safe(text));
        if (s.SongMods.Count == 0) ImGui.TextColored(p.TextDim, s.Scanning ? Strings.Settings.LookingForSongMods : Strings.Settings.NoSongModFound);
        foreach (var m in SettingsViewModel.OrderSongMods(s.SongMods))
        {
            bool on = m.Selected;
            string label = LibraryViewModel.Label(m.Missing ? string.Format(Strings.Settings.NotFoundFmt, m.Name) : string.Format(Strings.Settings.SongsFmt, m.Name, m.Songs));
            if (ImGui.Checkbox(label + "##" + m.Directory, ref on)) vm.ToggleSongMod(s, m.Directory);
        }
        if (SettingsViewModel.SongModMessage(s) is { } refused) Wrapped(p.Warn, refused);
        if (ImGui.Button(Strings.Settings.RescanButton)) vm.Rescan(full: true);
        if (s.ScanProblems > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(p.Warn, string.Format(Strings.Settings.ScanProblemsFmt, s.ScanProblems));
        }

        ImGui.Spacing();
        Shiny.SectionHeading(p, Messages.TourHelpHeading);
        // Not before songs load: a tour of empty panes would use up the real first one.
        bool ready = s.LibraryLoaded && s.Library.Songs.Count > 0;
        ImGui.BeginDisabled(!ready);
        if (ImGui.Button(Strings.Tour.ReplayButton)) showTour();
        ImGui.EndDisabled();
        if (!ready && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Messages.TourNeedsSongs);

        ImGui.BeginDisabled(logVm.Busy);
        if (ImGui.Button(Strings.Settings.SaveLogsButton)) logVm.Click();
        ImGui.EndDisabled();
        Wrapped(p.TextDim, Strings.Settings.SaveLogsHelp);
        if (logVm.Status is { } status) Wrapped(status.Warn ? p.Warn : p.TextDim, status.Text);
    }
}
