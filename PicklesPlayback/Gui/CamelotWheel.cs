using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Library;

namespace PicklesPlayback.Gui;

/// <summary>Wheel layout: 12 at the top, numbers clockwise, major (B) outer ring, minor (A) inner ring.</summary>
internal static class WheelGeometry
{
    public const float HoleFraction = 0.30f;
    public const float MidFraction = 0.64f;
    private const double Step = Math.PI / 6;

    /// <summary>Angle from the top, clockwise, in [0, 2π). Offset is screen space (y down).</summary>
    public static double AngleOf(Vector2 offset)
    {
        double a = Math.Atan2(offset.X, -offset.Y);
        return a < 0 ? a + 2 * Math.PI : a;
    }

    /// <summary>The key under a point, or null in the hole or outside.</summary>
    public static string? Hit(Vector2 offset, float radius)
    {
        float r = offset.Length();
        if (r < radius * HoleFraction || r > radius) return null;
        int index = (int)Math.Floor((AngleOf(offset) + Step / 2) / Step) % 12;
        int number = index == 0 ? 12 : index;
        return Camelot.CodeOf(number, minor: r < radius * MidFraction);
    }

    /// <summary>Start and end angle (from the top, clockwise) of a number's segment.</summary>
    public static (double Start, double End) SegmentArc(int number)
    {
        double centre = (number % 12) * Step;
        return (centre - Step / 2, centre + Step / 2);
    }

    /// <summary>Screen offset of a point at an angle (from the top, clockwise) and radius.</summary>
    public static Vector2 At(double angle, float r) => new((float)(Math.Sin(angle) * r), (float)(-Math.Cos(angle) * r));
}

/// <summary>A clickable Camelot wheel. Click toggles a key; selected keys glow.</summary>
internal static class CamelotWheel
{
    /// <returns>The key clicked this frame, or null.</returns>
    public static string? Draw(ThemePalette p, IReadOnlySet<string> selected, IReadOnlySet<string> compatible, float size)
    {
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        float radius = size / 2 - 2;
        var centre = origin + new Vector2(size / 2);
        ImGui.InvisibleButton("##camelot", new Vector2(size));
        bool hovered = ImGui.IsItemHovered();
        string? hover = hovered ? WheelGeometry.Hit(ImGui.GetMousePos() - centre, radius) : null;

        foreach (var code in Camelot.AllCodes)
        {
            Camelot.TryParseCode(code, out int n, out bool minor);
            float r0 = radius * (minor ? WheelGeometry.HoleFraction : WheelGeometry.MidFraction);
            float r1 = minor ? radius * WheelGeometry.MidFraction : radius;
            var color = Camelot.WheelColor(n, minor);
            bool isSel = selected.Contains(code), isCompat = !isSel && compatible.Contains(code);
            float alpha = isSel ? 1f : isCompat ? 0.75f : selected.Count > 0 ? 0.35f : 0.8f;
            if (code == hover) alpha = 1f;
            uint fill = ImGui.GetColorU32(color with { W = alpha });
            var (a0, a1) = WheelGeometry.SegmentArc(n);
            const int steps = 6;
            for (int i = 0; i < steps; i++)
            {
                double s = a0 + (a1 - a0) * i / steps, e = a0 + (a1 - a0) * (i + 1) / steps;
                dl.AddQuadFilled(centre + WheelGeometry.At(s, r0), centre + WheelGeometry.At(s, r1),
                                 centre + WheelGeometry.At(e, r1), centre + WheelGeometry.At(e, r0), fill);
            }
            if (isSel)
            {
                uint ring = ImGui.GetColorU32(p.Highlight);
                for (int i = 0; i < steps; i++)
                {
                    double s = a0 + (a1 - a0) * i / steps, e = a0 + (a1 - a0) * (i + 1) / steps;
                    dl.AddLine(centre + WheelGeometry.At(s, r1 - 1), centre + WheelGeometry.At(e, r1 - 1), ring, 2.5f);
                }
            }
            var label = centre + WheelGeometry.At((a0 + a1) / 2, (r0 + r1) / 2) - ImGui.CalcTextSize(code) / 2;
            dl.AddText(label, ImGui.GetColorU32(new Vector4(0.06f, 0.08f, 0.05f, alpha < 0.5f ? 0.6f : 1f)), code);
        }
        dl.AddCircle(centre, radius * WheelGeometry.HoleFraction, ImGui.GetColorU32(p.Border), 48, 1.5f);

        if (hover != null)
        {
            ImGui.SetTooltip($"{hover}  {Camelot.KeyName(hover)}");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return hover;
        }
        return null;
    }
}
