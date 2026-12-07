using System;
using Dalamud.Bindings.ImGui;

namespace PicklesPlayback.Gui.Theme;

/// <summary>Pushes a palette for one window's draw and pops exactly what it pushed.</summary>
internal sealed class ThemeScope : IDisposable
{
    private readonly int colors;
    private readonly int vars;

    public ThemeScope(ThemePalette palette)
    {
        foreach (var (slot, color) in ThemeStyle.Colors(palette)) ImGui.PushStyleColor(slot, color);
        foreach (var (v, value) in ThemeStyle.FloatVars) ImGui.PushStyleVar(v, value);
        colors = ThemeStyle.Colors(palette).Count;
        vars = ThemeStyle.FloatVars.Count;
    }

    public (int Colors, int Vars) Pushed => (colors, vars);

    public void Dispose()
    {
        ImGui.PopStyleVar(vars);
        ImGui.PopStyleColor(colors);
    }
}
