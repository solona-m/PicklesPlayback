using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Library;

namespace PicklesPlayback.Gui;

/// <summary>Pure maths behind the shiny bits.</summary>
internal static class ShimmerMath
{
    public const double Period = 2.4;

    /// <summary>Played fraction, clamped to [0, 1]; 0 when the length is unknown.</summary>
    public static float Progress(TimeSpan elapsed, TimeSpan? length)
    {
        if (length is not { } l || l <= TimeSpan.Zero) return 0f;
        return (float)Math.Clamp(elapsed.TotalSeconds / l.TotalSeconds, 0, 1);
    }

    /// <summary>Left edge of the shimmer band: sweeps from -band to width over one period, then wraps.</summary>
    public static float BandX(double time, float width, float band)
    {
        double phase = ((time % Period) + Period) % Period / Period;
        return (float)(phase * (width + band)) - band;
    }

    /// <summary>Centre of the pulse for an unknown length, ping-ponging over [0, 1].</summary>
    public static float PulseX(double time) => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * time / Period));
}

/// <summary>Draw-list widgets. None of them take input.</summary>
internal static class Shiny
{
    private static uint U32(Vector4 c) => ImGui.GetColorU32(c);

    private static Vector4 Clear(Vector4 c) => c with { W = 0 };

    /// <summary>A green glow rising from the bottom of the current window (call first in Draw).</summary>
    public static void WindowGlow(ThemePalette p)
    {
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        uint clear = U32(Clear(p.Glow)), glow = U32(p.Glow);
        ImGui.GetWindowDrawList().AddRectFilledMultiColor(pos + new Vector2(0, size.Y * 0.45f), pos + size, clear, clear, glow, glow);
    }

    /// <summary>A diagonal glow from the top-left of the current child window.</summary>
    public static void PanelGlow(ThemePalette p)
    {
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        uint clear = U32(Clear(p.Glow)), glow = U32(p.Glow);
        ImGui.GetWindowDrawList().AddRectFilledMultiColor(pos, pos + size, glow, clear, clear, clear);
    }

    /// <summary>A section title with a green underline that fades out to the right.</summary>
    public static void SectionHeading(ThemePalette p, string title)
    {
        if (title.Length > 0) ImGui.TextColored(p.AccentBright, title);   // empty: just the underline
        var dl = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X;
        dl.AddRectFilledMultiColor(min, min + new Vector2(w, 2), U32(p.Accent), U32(Clear(p.Accent)), U32(Clear(p.Accent)), U32(p.Accent));
        ImGui.Dummy(new Vector2(0, 4));
    }

    /// <summary>A glow behind a row, fading out to the right. Takes no space.</summary>
    public static void RowGlow(ThemePalette p, float height)
    {
        var min = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X;
        uint glow = U32(p.Glow), clear = U32(Clear(p.Glow));
        ImGui.GetWindowDrawList().AddRectFilledMultiColor(min, min + new Vector2(w, height), glow, clear, clear, glow);
    }

    /// <summary>A full-width gradient band with a title and a dill-flower underline.</summary>
    public static void GradientHeader(ThemePalette p, string title, string subtitle, float height)
    {
        var dl = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(ImGui.GetContentRegionAvail().X, height);
        uint from = U32(p.HeaderFrom), to = U32(p.HeaderTo);
        dl.AddRectFilledMultiColor(min, max, from, to, to, from);
        dl.AddRectFilled(new Vector2(min.X, max.Y - 2), max, U32(p.Highlight));
        float pad = (height - ImGui.GetTextLineHeight()) / 2;
        dl.AddText(min + new Vector2(12, pad), U32(p.Text), title);
        if (subtitle.Length > 0)
        {
            float w = ImGui.CalcTextSize(subtitle).X;
            dl.AddText(new Vector2(max.X - w - 12, min.Y + pad), U32(p.TextDim), subtitle);
        }
        ImGui.Dummy(new Vector2(0, height));
    }

    /// <summary>The song progress bar: a gradient fill with a sweeping shimmer. Display only, never seekable.</summary>
    public static void ProgressBar(ThemePalette p, float progress, bool indeterminate, double time, float height)
    {
        var dl = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        var max = min + new Vector2(width, height);
        float round = height / 2;
        dl.AddRectFilled(min, max, U32(p.Surface), round);

        uint from = U32(p.BarFrom), to = U32(p.BarTo);
        if (indeterminate)
        {
            float seg = width * 0.18f;
            float x = min.X + ShimmerMath.PulseX(time) * (width - seg);
            dl.AddRectFilled(new Vector2(x, min.Y), new Vector2(x + seg, max.Y), U32(p.Accent with { W = 0.75f }), round);
        }
        else if (progress > 0)
        {
            float fx = min.X + width * Math.Clamp(progress, 0, 1);
            dl.PushClipRect(min, new Vector2(fx, max.Y), true);
            dl.AddRectFilled(min, max, from, round);
            dl.AddRectFilledMultiColor(min + new Vector2(round, 0), max - new Vector2(round, 0), from, to, to, from);
            float band = Math.Max(24, width * 0.12f);
            float bx = min.X + ShimmerMath.BandX(time, fx - min.X, band);
            uint clear = U32(p.Shimmer with { W = 0 }), shine = U32(p.Shimmer);
            float mid = bx + band / 2;
            dl.AddRectFilledMultiColor(new Vector2(bx, min.Y), new Vector2(mid, max.Y), clear, shine, shine, clear);
            dl.AddRectFilledMultiColor(new Vector2(mid, min.Y), new Vector2(bx + band, max.Y), shine, clear, clear, shine);
            dl.PopClipRect();
            dl.AddCircleFilled(new Vector2(fx, min.Y + round), round * 0.9f, U32(p.Highlight));
        }
        ImGui.Dummy(new Vector2(width, height));
    }

    /// <summary>A small rounded chip in the key's wheel colour. Advances the cursor like an item.</summary>
    public static void KeyChip(ThemePalette p, string? code)
    {
        string text = code ?? "–";
        var size = ImGui.CalcTextSize(text) + new Vector2(10, 2);
        var min = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var fill = code != null ? Camelot.WheelColor(code) : p.Surface;
        dl.AddRectFilled(min, min + size, U32(fill), size.Y / 2);
        dl.AddText(min + new Vector2(5, 1), U32(code != null ? new Vector4(0.08f, 0.1f, 0.06f, 1) : p.TextDim), text);
        ImGui.Dummy(size);
    }
}
