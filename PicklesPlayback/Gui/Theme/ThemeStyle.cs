using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace PicklesPlayback.Gui.Theme;

/// <summary>What a palette pushes, as plain lists so tests can check them without ImGui.</summary>
internal static class ThemeStyle
{
    public static IReadOnlyList<(ImGuiCol Slot, Vector4 Color)> Colors(ThemePalette p) => new[]
    {
        (ImGuiCol.WindowBg, p.Background),
        (ImGuiCol.ChildBg, Transparent(p.Surface, 0.35f)),
        (ImGuiCol.PopupBg, p.Background),
        (ImGuiCol.Text, p.Text),
        (ImGuiCol.TextDisabled, p.TextDim),
        (ImGuiCol.Border, p.Border),
        (ImGuiCol.FrameBg, p.Surface),
        (ImGuiCol.FrameBgHovered, p.SurfaceHover),
        (ImGuiCol.FrameBgActive, p.SurfaceActive),
        (ImGuiCol.TitleBg, p.HeaderFrom),
        (ImGuiCol.TitleBgActive, p.Accent),
        (ImGuiCol.TitleBgCollapsed, p.HeaderFrom),
        (ImGuiCol.Button, p.Surface),
        (ImGuiCol.ButtonHovered, p.SurfaceHover),
        (ImGuiCol.ButtonActive, p.Accent),
        (ImGuiCol.Header, Transparent(p.Accent, 0.45f)),
        (ImGuiCol.HeaderHovered, Transparent(p.AccentBright, 0.35f)),
        (ImGuiCol.HeaderActive, Transparent(p.AccentBright, 0.55f)),
        (ImGuiCol.CheckMark, p.AccentBright),
        (ImGuiCol.SliderGrab, p.Accent),
        (ImGuiCol.SliderGrabActive, p.AccentBright),
        (ImGuiCol.Separator, p.Border),
        (ImGuiCol.Tab, p.Surface),
        (ImGuiCol.TabHovered, p.SurfaceHover),
        (ImGuiCol.TabActive, p.Accent),
        (ImGuiCol.TableHeaderBg, p.Surface),
        (ImGuiCol.TableRowBgAlt, Transparent(p.Surface, 0.30f)),
        (ImGuiCol.ScrollbarGrab, p.Surface),
        (ImGuiCol.ScrollbarGrabHovered, p.SurfaceHover),
        (ImGuiCol.ScrollbarGrabActive, p.Accent),
        (ImGuiCol.ResizeGrip, Transparent(p.Accent, 0.4f)),
        (ImGuiCol.ResizeGripHovered, p.AccentBright),
        (ImGuiCol.ResizeGripActive, p.Highlight),
    };

    public static IReadOnlyList<(ImGuiStyleVar Var, float Value)> FloatVars => new[]
    {
        (ImGuiStyleVar.WindowRounding, 10f),
        (ImGuiStyleVar.FrameRounding, 6f),
        (ImGuiStyleVar.ChildRounding, 8f),
        (ImGuiStyleVar.PopupRounding, 8f),
        (ImGuiStyleVar.GrabRounding, 6f),
        (ImGuiStyleVar.TabRounding, 6f),
        (ImGuiStyleVar.ScrollbarRounding, 8f),
    };

    private static Vector4 Transparent(Vector4 c, float a) => c with { W = a };

    /// <summary>WCAG contrast ratio of two opaque colours.</summary>
    public static double Contrast(Vector4 a, Vector4 b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Vector4 c)
    {
        static double Channel(float v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return 0.2126 * Channel(c.X) + 0.7152 * Channel(c.Y) + 0.0722 * Channel(c.Z);
    }
}
