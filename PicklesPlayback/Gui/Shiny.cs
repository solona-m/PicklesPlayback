using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

/// <summary>Pure maths behind the shiny bits.</summary>
internal static class ShimmerMath
{
    /// <summary>Stable pseudo-random 0..1 per integer (texture and bar variety).</summary>
    public static float Hash(int i)
    {
        double v = Math.Sin(i * 12.9898 + 78.233) * 43758.5453;
        return (float)(v - Math.Floor(v));
    }

    /// <summary>1 on each beat while playing, fading before the next; 0 when not playing. Unknown BPM counts as 120.</summary>
    public static float BeatPulse(double seconds, int? bpm, bool playing)
    {
        if (!playing) return 0;
        double beat = seconds * Math.Clamp(bpm ?? 120, 40, 240) / 60.0;
        return (float)Math.Exp(-(beat - Math.Floor(beat)) * 3.5);
    }

    /// <summary>
    /// Height 0..1 of equalizer bar <paramref name="bar"/>: bounces with the beat while playing
    /// (a pulse on every beat), low and still otherwise.
    /// </summary>
    public static float BarLevel(int bar, double seconds, int? bpm, bool playing)
    {
        if (!playing) return 0.06f + 0.04f * Hash(bar);
        double beat = seconds * Math.Clamp(bpm ?? 120, 40, 240) / 60.0;
        double pulse = Math.Exp(-(beat - Math.Floor(beat)) * 3.5);
        double wave = Math.Abs(Math.Sin(beat * Math.PI * 0.5 + bar * 0.73)) * (0.6 + 0.4 * Math.Sin(bar * 1.7 + beat * 0.25));
        return (float)Math.Clamp(0.15 + 0.45 * wave + 0.35 * pulse * Hash(bar), 0, 1);
    }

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

    /// <summary>Equalizer bars across the bottom of the current child window, behind its contents.</summary>
    public static void Equalizer(ThemePalette p, double time, int? bpm, bool playing)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        float barW = MathF.Max(4f, MathF.Round(ImGui.GetFontSize() * 0.55f));
        float gap = MathF.Max(2f, MathF.Round(barW * 0.5f));
        int bars = Math.Max(1, (int)((size.X - gap) / (barW + gap)));
        float x0 = pos.X + (size.X - bars * (barW + gap) + gap) / 2;
        uint top = U32(p.Accent with { W = 0.04f }), bottom = U32(p.Accent with { W = 0.22f });
        for (int i = 0; i < bars; i++)
        {
            float level = ShimmerMath.BarLevel(i, time, bpm, playing);
            float h = (size.Y - 4) * level;
            var min = new Vector2(x0 + i * (barW + gap), pos.Y + size.Y - h);
            var max = new Vector2(min.X + barW, pos.Y + size.Y);
            dl.AddRectFilledMultiColor(min, max, top, top, bottom, bottom);
            dl.AddRectFilled(min, new Vector2(max.X, min.Y + 2), U32(p.Highlight with { W = 0.08f + 0.22f * level }));
        }
    }

    /// <summary>A faint bumpy pickle-skin texture over the current window's background.</summary>
    public static void PickleSkin(ThemePalette p)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        float cell = MathF.Max(16f, MathF.Round(ImGui.GetFontSize() * 2.2f));
        uint bump = U32(p.Highlight with { W = 0.045f }), shade = U32(new Vector4(0, 0, 0, 0.22f));
        int rows = (int)(size.Y / cell) + 1, cols = (int)(size.X / cell) + 1;
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < cols; x++)
        {
            int k = y * 1031 + x;
            float jx = (ShimmerMath.Hash(k) - 0.5f) * cell * 0.6f, jy = (ShimmerMath.Hash(k + 7) - 0.5f) * cell * 0.6f;
            var c = pos + new Vector2((x + (y % 2) * 0.5f) * cell + jx, (y + 0.5f) * cell + jy);
            float r = cell * (0.08f + 0.10f * ShimmerMath.Hash(k + 13));
            dl.AddCircleFilled(c + new Vector2(r * 0.4f, r * 0.4f), r, shade, 10);
            dl.AddCircleFilled(c, r, bump, 10);
        }
    }

    /// <summary>The dragged queue row floating under the mouse, with a shadow.</summary>
    public static void DragCard(ThemePalette p, string text)
    {
        var dl = ImGui.GetForegroundDrawList();
        var pad = new Vector2(10, 5);
        var size = ImGui.CalcTextSize(text) + pad * 2;
        var min = ImGui.GetMousePos() + new Vector2(14, 6);
        float round = 6;
        dl.AddRectFilled(min + new Vector2(3, 4), min + size + new Vector2(3, 4), U32(new Vector4(0, 0, 0, 0.45f)), round);
        dl.AddRectFilledMultiColor(min, min + size, U32(p.SurfaceActive), U32(p.SurfaceActive), U32(p.Surface), U32(p.Surface));
        dl.AddRect(min, min + size, U32(p.AccentBright with { W = 0.8f }), round, ImDrawFlags.None, 1.5f);
        dl.AddText(min + pad, U32(p.Highlight), text);
    }

    /// <summary>The tour card: a shadow, a solid fill whatever the theme's alpha, and a bright border.</summary>
    public static void TourCard(ThemePalette p, ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        dl.AddRectFilled(min + new Vector2(4, 5), max + new Vector2(4, 5), U32(new Vector4(0, 0, 0, 0.6f)), 8);
        dl.AddRectFilled(min, max, U32(p.Surface with { W = 1f }), 8);
        dl.AddRect(min, max, U32(p.Highlight), 8, ImDrawFlags.None, 2);
    }

    /// <summary>A glowing outline around the tour's current area, on the given draw list.</summary>
    public static void Spotlight(ThemePalette p, ImDrawListPtr dl, TourRect r)
    {
        var min = r.Min - new Vector2(4, 4);
        var max = r.Max + new Vector2(4, 4);
        dl.AddRect(min - new Vector2(4, 4), max + new Vector2(4, 4), U32(p.AccentBright with { W = 0.12f }), 10, ImDrawFlags.None, 4);
        dl.AddRect(min - new Vector2(2, 2), max + new Vector2(2, 2), U32(p.AccentBright with { W = 0.25f }), 8, ImDrawFlags.None, 3);
        dl.AddRect(min, max, U32(p.AccentBright), 6, ImDrawFlags.None, 2.5f);
    }

    /// <summary>A thin vertical rule between filter groups on one row; call it between SameLine()s.</summary>
    public static void FilterDivider(ThemePalette p)
    {
        var pos = ImGui.GetCursorScreenPos();
        float h = ImGui.GetFrameHeight(), x = pos.X + 5;
        ImGui.GetWindowDrawList().AddLine(new Vector2(x, pos.Y + 2), new Vector2(x, pos.Y + h - 2), U32(p.TextDim with { W = 0.45f }), 1.5f);
        ImGui.Dummy(new Vector2(11, h));
    }

    /// <summary>A glowing line where the dragged row will land (top or bottom edge of the hovered row).</summary>
    public static void DropLine(ThemePalette p, float y, float x0, float x1)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(new Vector2(x0, y - 3), new Vector2(x1, y + 3), U32(p.AccentBright with { W = 0.18f }), 3);
        dl.AddRectFilled(new Vector2(x0, y - 1), new Vector2(x1, y + 1), U32(p.Highlight));
        dl.AddCircleFilled(new Vector2(x0 + 3, y), 3.5f, U32(p.Highlight));
    }

    /// <summary>A diagonal glow from the top-left of the current child window.</summary>
    public static void PanelGlow(ThemePalette p)
    {
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        uint clear = U32(Clear(p.Glow)), glow = U32(p.Glow);
        ImGui.GetWindowDrawList().AddRectFilledMultiColor(pos, pos + size, glow, clear, clear, clear);
    }

    /// <summary>A section title with a green underline that fades out to the right; a <paramref name="help"/> adds a (?) after the title.</summary>
    public static void SectionHeading(ThemePalette p, string title, string? help = null)
    {
        if (title.Length > 0) ImGui.TextColored(p.AccentBright, title);   // empty: just the underline
        if (help != null) HelpMarker(p, help);
        var dl = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X;
        dl.AddRectFilledMultiColor(min, min + new Vector2(w, 2), U32(p.Accent), U32(Clear(p.Accent)), U32(Clear(p.Accent)), U32(p.Accent));
        ImGui.Dummy(new Vector2(0, 4));
    }

    /// <summary>A tooltip for the last item that wraps long text, which SetTooltip draws as one line.</summary>
    public static void WrappedTooltip(string text)
    {
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    private const string HelpMark = "(?)";

    /// <summary>
    /// A dim (?) after the last item whose hover shows <paramref name="text"/>, also when that item is disabled. It drops to the next
    /// line when it doesn't fit, so it is never clipped. BeginTooltip returns void in these bindings, so EndTooltip pairs with it always.
    /// </summary>
    public static void HelpMarker(ThemePalette p, string text)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(HelpMark).X) ImGui.NewLine();
        ImGui.TextColored(p.TextDim, HelpMark);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);   // inside a disabled block the tooltip would draw at the disabled alpha
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
            ImGui.PopStyleVar();
        }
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

    /// <summary>The display-only bar (the mini player, an unknown length, or while the transport is off).</summary>
    public static void ProgressBar(ThemePalette p, float progress, bool indeterminate, double time, float height) =>
        DrawBar(p, progress, indeterminate, time, height);

    /// <summary>The waveform strip under a display-only bar: no hit area, no cursor, no tooltip.</summary>
    public static void Waveform(ThemePalette p, WaveformColumns? columns, float progress, float height) =>
        DrawWaveform(p, columns, progress, height);

    /// <summary>A drag on the seek bar: what it was started on, and where it is now.</summary>
    public struct SeekDrag
    {
        public bool Active;
        public Guid EntryId;
        public TimeSpan Length;
        public float Fraction;
    }

    /// <summary>
    /// The full window's bar, clickable and draggable. The hit area is the bar plus the line spacing above and below it
    /// (only the gaps, so the lines around keep their tooltips). The entry and length are captured when the press starts;
    /// while it is held the bar and the tooltip preview the point, and on release the jump is returned.
    /// </summary>
    public static (Guid EntryId, TimeSpan Position)? SeekBar(ThemePalette p, float progress, double time, float height,
                                                           Guid entryId, TimeSpan length, ref SeekDrag drag,
                                                           float stripHeight = 0, WaveformColumns? strip = null)
    {
        var start = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        float pad = ImGui.GetStyle().ItemSpacing.Y;
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y - pad));
        ImGui.InvisibleButton("##seek", new Vector2(Math.Max(width, 1), WaveformShape.HitHeight(height, pad, stripHeight)));
        bool hovered = ImGui.IsItemHovered(), active = ImGui.IsItemActive();
        float mouse = width > 0 ? Math.Clamp((ImGui.GetMousePos().X - start.X) / width, 0f, 1f) : 0f;
        if (ImGui.IsItemActivated()) drag = new SeekDrag { Active = true, EntryId = entryId, Length = length, Fraction = mouse };
        else if (active && drag.Active) drag.Fraction = mouse;
        (Guid, TimeSpan)? commit = null;
        if (ImGui.IsItemDeactivated() && drag.Active)
        {
            commit = (drag.EntryId, NowPlayingViewModel.PositionAt(drag.Fraction, drag.Length));
            drag = default;
        }
        if (hovered || active)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(string.Format(Strings.NowPlaying.SeekTipFmt,
                NowPlayingViewModel.PreviewText(drag.Active ? drag.Fraction : mouse, drag.Active ? drag.Length : length)));
        }
        ImGui.SetCursorScreenPos(start);   // the bar's own Dummy lays out as the display bar does
        if (stripHeight > 0) DrawWaveform(p, strip, drag.Active ? drag.Fraction : progress, stripHeight);   // the waveform replaces the bar
        else DrawBar(p, drag.Active ? drag.Fraction : progress, false, time, height);
        return commit;
    }

    /// <summary>The song progress bar: a gradient fill with a sweeping shimmer.</summary>
    private static void DrawBar(ThemePalette p, float progress, bool indeterminate, double time, float height)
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

    /// <summary>
    /// The song's waveform: a column every <see cref="WaveformShape.Pitch"/> px, mirrored around the middle, RMS as the
    /// body and the peak fainter around it; columns before the playhead in the accent colour. Null columns: the strip's
    /// space only (held blank while the next song's waveform is looked up). Draw list only, no input.
    /// </summary>
    private static void DrawWaveform(ThemePalette p, WaveformColumns? columns, float progress, float height)
    {
        var dl = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        dl.AddRectFilled(min, min + new Vector2(width, height), U32(p.Surface with { W = 0.35f }), 3);
        if (columns != null)
        {
            float mid = min.Y + height / 2, half = height / 2 - 1;
            uint played = U32(p.Accent), playedPeak = U32(p.Accent with { W = 0.45f });
            uint rest = U32(p.TextDim with { W = 0.5f }), restPeak = U32(p.TextDim with { W = 0.22f });
            float w = WaveformShape.Pitch - 0.5f;
            for (int i = 0; i < columns.Count; i++)
            {
                float x = min.X + i * WaveformShape.Pitch;
                bool before = WaveformShape.Played(i, width, progress);
                float ph = Math.Max(0.5f, columns.Peak[i] * half), rh = Math.Max(0.5f, columns.Rms[i] * half);
                dl.AddRectFilled(new Vector2(x, mid - ph), new Vector2(x + w, mid + ph), before ? playedPeak : restPeak);
                dl.AddRectFilled(new Vector2(x, mid - rh), new Vector2(x + w, mid + rh), before ? played : rest);
            }
        }
        ImGui.Dummy(new Vector2(width, height));
    }

    /// <summary>The queue's energy in order: lines with gaps for unknown songs, dots when there's room, the playing song marked.</summary>
    /// <remarks><paramref name="layout"/> is relative to (0,0) and sized to the available width; the caller caches it.</remarks>
    public static void EnergyLine(ThemePalette p, EnergyShapeLayout layout, float height)
    {
        if (layout.IsHidden) return;
        float width = ImGui.GetContentRegionAvail().X;
        var min = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, min + new Vector2(width, height), U32(p.Surface with { W = 0.6f }), 4);
        if (layout.MarkerX is { } mx) dl.AddLine(new Vector2(min.X + mx, min.Y), new Vector2(min.X + mx, min.Y + height), U32(p.Highlight with { W = 0.8f }), 2);
        uint line = U32(p.AccentBright);
        foreach (var run in layout.Runs)
            for (int i = 1; i < run.Count; i++) dl.AddLine(min + run[i - 1], min + run[i], line, 1.5f);
        foreach (var d in layout.Dots) dl.AddCircleFilled(min + d, 2f, line);
        ImGui.Dummy(new Vector2(width, height));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Queue.EnergyLineTip);
    }

    /// <summary>A small rounded chip in the key's wheel colour. Advances the cursor like an item.</summary>
    /// <summary>A key chip's height: a line of text plus 2px.</summary>
    public static float KeyChipHeight() => ImGui.GetTextLineHeight() + 2;

    /// <summary>
    /// The borderless mini player's panel: a soft shadow, a rounded near-opaque fill, a top gloss, an accent rim whose
    /// outer layer pulses with <paramref name="pulse"/>, and a grip bar hinting that it can be dragged.
    /// </summary>
    public static void MiniPanel(ThemePalette p, ImDrawListPtr dl, Vector2 min, Vector2 max, MiniLook look, float scale, float pulse)
    {
        var drop = new Vector2(0, 2 * scale);
        dl.AddRectFilled(min + drop, max + drop, U32(new Vector4(0, 0, 0, 0.45f)), look.Rounding);
        dl.AddRectFilled(min, max, U32(p.Background with { W = 0.96f }), look.Rounding);
        dl.AddLine(min + new Vector2(look.Rounding, 1.5f * scale), new Vector2(max.X - look.Rounding, min.Y + 1.5f * scale), U32(p.Highlight with { W = 0.25f }));
        bool outermost = true;
        foreach (var (inset, alpha, thickness) in MiniMode.RimLayers)
        {
            var i = new Vector2(inset * scale);
            float a = alpha * (outermost ? 0.7f + 0.3f * pulse : 1);
            dl.AddRect(min + i, max - i, U32(p.AccentBright with { W = a }), MathF.Max(0, look.Rounding - inset * scale), ImDrawFlags.None, thickness * scale);
            outermost = false;
        }
        float gripW = ImGui.GetFontSize() * 1.6f, gripH = 3 * scale;
        var gripMin = new Vector2((min.X + max.X - gripW) / 2, min.Y + 2 * scale + 1.5f * scale);
        dl.AddRectFilled(gripMin, gripMin + new Vector2(gripW, gripH), U32(p.TextDim with { W = 0.55f }), gripH / 2);
    }

    /// <summary>The width <see cref="KeyChip"/> takes for this code.</summary>
    public static float KeyChipWidth(string? code) => ImGui.CalcTextSize(code ?? "–").X + 10;

    public static void KeyChip(ThemePalette p, string? code)
    {
        string text = code ?? "–";
        var size = new Vector2(ImGui.CalcTextSize(text).X + 10, KeyChipHeight());
        var min = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var fill = code != null ? Camelot.WheelColor(code) : p.Surface;
        dl.AddRectFilled(min, min + size, U32(fill), size.Y / 2);
        dl.AddText(min + new Vector2(5, 1), U32(code != null ? new Vector4(0.08f, 0.1f, 0.06f, 1) : p.TextDim), text);
        ImGui.Dummy(size);
    }

    internal enum TransportHit { None, Prev, Center, Next }

    /// <summary>A centred, glossy transport: a pill with Prev and Next and a big round centre button. Returns what was clicked.</summary>
    public static TransportHit Transport(ThemePalette p, float r, bool sidesEnabled, CenterAction center, bool centerEnabled)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        float avail = ImGui.GetContentRegionAvail().X;
        float side = r * 1.8f, pillH = r * 1.2f;
        var c = new Vector2(MathF.Round(start.X + avail / 2), start.Y + r + 3);
        var pillMin = new Vector2(c.X - r - side, c.Y - pillH / 2);
        var pillMax = new Vector2(c.X + r + side, c.Y + pillH / 2);
        var hit = TransportHit.None;

        bool Hit(string id, Vector2 at, Vector2 size, bool enabled, string tip, out bool hover, out bool held)
        {
            ImGui.SetCursorScreenPos(at);
            ImGui.BeginDisabled(!enabled);
            bool clicked = ImGui.InvisibleButton(id, size);
            hover = enabled && ImGui.IsItemHovered();
            held = enabled && ImGui.IsItemActive();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);
            return clicked && enabled;
        }
        if (Hit("##prev", pillMin, new Vector2(side, pillH), sidesEnabled, Strings.NowPlaying.PrevTip, out var prevHover, out var prevHeld)) hit = TransportHit.Prev;
        if (Hit("##next", new Vector2(c.X + r, pillMin.Y), new Vector2(side, pillH), sidesEnabled, Strings.NowPlaying.NextTip, out var nextHover, out var nextHeld)) hit = TransportHit.Next;
        if (Hit("##center", c - new Vector2(r, r), new Vector2(2 * r, 2 * r), centerEnabled,
                center == CenterAction.Stop ? Strings.NowPlaying.StopTip : Strings.NowPlaying.PlayTip, out var midHover, out var midHeld)) hit = TransportHit.Center;

        // pill: dark glass with a top gloss and a green rim
        float round = pillH / 2;
        dl.AddRectFilled(pillMin + new Vector2(0, 2), pillMax + new Vector2(0, 2), U32(new Vector4(0, 0, 0, 0.45f)), round);
        dl.AddRectFilled(pillMin, pillMax, U32(p.Surface), round);
        void SideTint(Vector2 min, Vector2 max, bool hover, bool held)
        {
            if (!hover) return;
            dl.PushClipRect(min, max, true);
            dl.AddRectFilled(pillMin, pillMax, U32(p.Accent with { W = held ? 0.45f : 0.28f }), round);
            dl.PopClipRect();
        }
        SideTint(pillMin, new Vector2(c.X, pillMax.Y), prevHover, prevHeld);
        SideTint(new Vector2(c.X, pillMin.Y), pillMax, nextHover, nextHeld);
        dl.PushClipRect(pillMin, new Vector2(pillMax.X, c.Y), true);
        dl.AddRectFilled(pillMin, pillMax, U32(new Vector4(1, 1, 1, 0.07f)), round);
        dl.PopClipRect();
        dl.AddRect(pillMin, pillMax, U32(p.Border), round, ImDrawFlags.None, 1.5f);

        Vector4 IconColor(bool enabled, bool hover) => !enabled ? p.TextDim with { W = 0.5f } : hover ? p.AccentBright : p.Text;
        float s = r * 0.32f;
        var prevAt = new Vector2(pillMin.X + side * 0.48f, c.Y);
        var nextAt = new Vector2(pillMax.X - side * 0.48f, c.Y);
        uint prevCol = U32(IconColor(sidesEnabled, prevHover)), nextCol = U32(IconColor(sidesEnabled, nextHover));
        // |<<  and  >>|
        dl.AddRectFilled(prevAt + new Vector2(-s * 1.15f, -s * 0.8f), prevAt + new Vector2(-s * 0.85f, s * 0.8f), prevCol);
        dl.AddTriangleFilled(prevAt + new Vector2(-s * 0.85f, 0), prevAt + new Vector2(0, -s * 0.8f), prevAt + new Vector2(0, s * 0.8f), prevCol);
        dl.AddTriangleFilled(prevAt + new Vector2(0, 0), prevAt + new Vector2(s * 0.85f, -s * 0.8f), prevAt + new Vector2(s * 0.85f, s * 0.8f), prevCol);
        dl.AddRectFilled(nextAt + new Vector2(s * 0.85f, -s * 0.8f), nextAt + new Vector2(s * 1.15f, s * 0.8f), nextCol);
        dl.AddTriangleFilled(nextAt + new Vector2(s * 0.85f, 0), nextAt + new Vector2(0, -s * 0.8f), nextAt + new Vector2(0, s * 0.8f), nextCol);
        dl.AddTriangleFilled(nextAt + new Vector2(0, 0), nextAt + new Vector2(-s * 0.85f, -s * 0.8f), nextAt + new Vector2(-s * 0.85f, s * 0.8f), nextCol);

        // centre: a shaded green orb with a gloss cap
        dl.AddCircleFilled(c + new Vector2(0, 2), r + 3, U32(new Vector4(0, 0, 0, 0.55f)), 48);
        dl.AddCircleFilled(c, r + 2.5f, U32(p.Background with { W = 1 }), 48);
        var dark = centerEnabled ? p.SurfaceActive : p.Surface;
        var light = !centerEnabled ? p.SurfaceHover : midHeld ? p.Accent : midHover ? p.AccentBright with { W = 1 } : p.Accent;
        const int steps = 8;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            dl.AddCircleFilled(c + new Vector2(0, r * 0.25f * t), r * (1 - 0.55f * t), U32(Vector4.Lerp(dark, light, t)), 48);
        }
        dl.PushClipRect(c - new Vector2(r, r), new Vector2(c.X + r, c.Y - r * 0.05f), true);
        dl.AddCircleFilled(c + new Vector2(0, r * 0.1f), r * 0.86f, U32(new Vector4(1, 1, 1, centerEnabled ? 0.22f : 0.08f)), 48);
        dl.PopClipRect();
        dl.AddCircle(c, r, U32(centerEnabled ? p.AccentBright : p.Border), 48, 1.5f);

        uint ink = U32(centerEnabled ? new Vector4(0.97f, 0.98f, 0.95f, 1) : p.TextDim);
        uint shadow = U32(new Vector4(0, 0, 0, 0.35f));
        if (center == CenterAction.Play)
        {
            Vector2 a = c + new Vector2(-r * 0.26f, -r * 0.4f), b = c + new Vector2(-r * 0.26f, r * 0.4f), d = c + new Vector2(r * 0.44f, 0);
            dl.AddTriangleFilled(a + new Vector2(1, 1.5f), b + new Vector2(1, 1.5f), d + new Vector2(1, 1.5f), shadow);
            dl.AddTriangleFilled(a, b, d, ink);
        }
        else
        {
            float h = r * 0.3f;
            dl.AddRectFilled(c - new Vector2(h, h) + new Vector2(1, 1.5f), c + new Vector2(h, h) + new Vector2(1, 1.5f), shadow, 2);
            dl.AddRectFilled(c - new Vector2(h, h), c + new Vector2(h, h), ink, 2);
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, 2 * r + 8));
        return hit;
    }

    // ------------------------------------------------------------------ dances & VFX

    /// <summary>The row colour of the queue song a dance or VFX drag is over.</summary>
    public static uint DropHighlight(ThemePalette p) => U32(p.Highlight with { W = 0.28f });

    /// <summary>The dance mark: a small figure, drawn (not a glyph). Takes one text line's square.</summary>
    public static void DanceIcon(Vector4 color)
    {
        DrawDance(ImGui.GetCursorScreenPos(), color);
        ImGui.Dummy(new Vector2(ImGui.GetTextLineHeight(), ImGui.GetTextLineHeight()));
    }

    /// <summary>The dance mark at a screen position, taking no layout space.</summary>
    public static void DrawDance(Vector2 pos, Vector4 color)
    {
        float h = ImGui.GetTextLineHeight(), u = h / 10f;
        var dl = ImGui.GetWindowDrawList();
        uint c = U32(color);
        var head = pos + new Vector2(5 * u, 2 * u);
        dl.AddCircleFilled(head, 1.6f * u, c);
        var hip = pos + new Vector2(5 * u, 6.2f * u);
        dl.AddLine(head + new Vector2(0, 1.6f * u), hip, c, 1.4f * u);
        dl.AddLine(pos + new Vector2(2 * u, 3.4f * u), pos + new Vector2(8 * u, 4.6f * u), c, 1.2f * u);   // arms
        dl.AddLine(hip, pos + new Vector2(3 * u, 9.4f * u), c, 1.3f * u);
        dl.AddLine(hip, pos + new Vector2(7.6f * u, 8.6f * u), c, 1.3f * u);
    }

    /// <summary>The VFX mark: a four-point sparkle, drawn. Takes one text line's square.</summary>
    public static void SparkleIcon(Vector4 color)
    {
        DrawSparkle(ImGui.GetCursorScreenPos(), color);
        ImGui.Dummy(new Vector2(ImGui.GetTextLineHeight(), ImGui.GetTextLineHeight()));
    }

    /// <summary>The VFX mark at a screen position, taking no layout space.</summary>
    public static void DrawSparkle(Vector2 pos, Vector4 color)
    {
        float h = ImGui.GetTextLineHeight();
        var c = pos + new Vector2(h / 2, h / 2);
        float r = h * 0.45f, w = h * 0.12f;
        var dl = ImGui.GetWindowDrawList();
        uint ink = U32(color);
        dl.AddQuadFilled(c + new Vector2(0, -r), c + new Vector2(w, 0), c + new Vector2(0, r), c + new Vector2(-w, 0), ink);
        dl.AddQuadFilled(c + new Vector2(-r, 0), c + new Vector2(0, -w), c + new Vector2(r, 0), c + new Vector2(0, w), ink);
    }

    /// <summary>The tree elbow in front of a cue line, drawn (box-drawing glyphs may be missing from the font).</summary>
    public static void Elbow(Vector4 color)
    {
        var pos = ImGui.GetCursorScreenPos();
        float h = ImGui.GetTextLineHeight();
        var dl = ImGui.GetWindowDrawList();
        uint ink = U32(color with { W = color.W * 0.7f });
        dl.AddLine(pos + new Vector2(h * 0.3f, 0), pos + new Vector2(h * 0.3f, h * 0.55f), ink, 1.2f);
        dl.AddLine(pos + new Vector2(h * 0.3f, h * 0.55f), pos + new Vector2(h * 0.9f, h * 0.55f), ink, 1.2f);
        ImGui.Dummy(new Vector2(h, h));
    }

    /// <summary>A drag grip: two columns of dots, as an item the caller can test with IsItemActive.</summary>
    public static bool Grip(ThemePalette p, string id)
    {
        float h = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(id, new Vector2(h * 0.6f, h));
        bool hot = ImGui.IsItemHovered() || ImGui.IsItemActive();
        uint ink = U32(hot ? p.Highlight : p.TextDim with { W = 0.7f });
        var dl = ImGui.GetWindowDrawList();
        for (int row = 0; row < 3; row++)
            for (int col = 0; col < 2; col++)
                dl.AddCircleFilled(pos + new Vector2(h * (0.18f + col * 0.24f), h * (0.28f + row * 0.22f)), 1.4f, ink);
        if (hot) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        return hot;
    }

    /// <summary>The collapsed panel's bar: a fill, a top edge, and its chevron (up when it opens up).</summary>
    public static void CueBar(ThemePalette p, Vector2 min, Vector2 max, bool hovered, bool open)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilledMultiColor(min, max, U32(p.SurfaceActive), U32(p.SurfaceActive), U32(p.Surface), U32(p.Surface));
        dl.AddLine(min, new Vector2(max.X, min.Y), U32((hovered ? p.Highlight : p.AccentBright) with { W = 0.8f }), 1.5f);
        float h = max.Y - min.Y, s = h * 0.14f;
        var c = new Vector2(max.X - h * 0.5f, min.Y + h * 0.5f);
        float dir = open ? 1 : -1;
        uint ink = U32(hovered ? p.Highlight : p.TextDim);
        dl.AddLine(c + new Vector2(-s, -dir * s * 0.5f), c + new Vector2(0, dir * s * 0.5f), ink, 2);
        dl.AddLine(c + new Vector2(0, dir * s * 0.5f), c + new Vector2(s, -dir * s * 0.5f), ink, 2);
    }
}
