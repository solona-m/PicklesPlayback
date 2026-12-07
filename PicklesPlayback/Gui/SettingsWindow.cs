using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

internal sealed class SettingsWindow : Window
{
    private readonly Func<ControllerSnapshot> snapshot;
    private readonly SettingsViewModel vm;
    private readonly ThemePalette p = PickleTheme.Palette;
    private ThemeScope? scope;

    public SettingsWindow(Func<ControllerSnapshot> snapshot, Action<EditCommand> post)
        : base("Cue-cumber settings###PicklesPlaybackSettings")
    {
        this.snapshot = snapshot;
        vm = new SettingsViewModel(post);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 300), MaximumSize = new Vector2(1600, 1600) };
        Size = new Vector2(520, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreDraw() => scope = new ThemeScope(p);

    public override void PostDraw()
    {
        scope?.Dispose();
        scope = null;
    }

    public override void Draw()
    {
        var s = snapshot();
        vm.Sync(s);
        Shiny.GradientHeader(p, "Settings", "", 28);

        ImGui.TextColored(p.AccentBright, "Song switch");
        float delay = vm.Delay;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderFloat("Autoplay delay between songs (seconds)", ref delay, 0f, Configuration.MaxDelaySeconds, "%.1f")) vm.DelayChanged(delay);
        if (ImGui.IsItemDeactivatedAfterEdit()) vm.DelayDeactivated(s);
        ImGui.TextColored(p.TextDim, "Time between picking the next song in Penumbra and redrawing your character.");

        ImGui.Spacing();
        ImGui.TextColored(p.AccentBright, "Song mods");
        ImGui.TextColored(p.TextDim, s.SongModsChosen ? "Your choice." : "Picked automatically. Tick to choose yourself.");
        foreach (var (text, warn) in SettingsViewModel.FollowingText(s)) ImGui.TextColored(warn ? p.Warn : p.TextDim, LibraryViewModel.Safe(text));
        if (s.SongMods.Count == 0) ImGui.TextColored(p.TextDim, s.Scanning ? "Looking for song mods…" : "No mod with songs found.");
        foreach (var m in s.SongMods)
        {
            bool on = m.Selected;
            string label = m.Missing ? $"{m.Name} (not found)" : $"{m.Name} ({m.Songs} songs)";
            if (ImGui.Checkbox(label + "##" + m.Directory, ref on)) vm.ToggleSongMod(s, m.Directory);
        }
        if (ImGui.Button("Look for song mods again")) vm.Rescan(full: true);
        if (s.ScanProblems > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(p.Warn, $"{s.ScanProblems} file(s) couldn't be read (see /xllog).");
        }
    }
}
