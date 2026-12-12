using System;
using System.Collections.Generic;

namespace PicklesPlayback.TitleVfx;

/// <summary>How the strip is drawn: from <c>title-vfx.json</c> (<see cref="TitleVfxTuning.Style"/>).</summary>
internal sealed record TitleStyle(
    int Width, int Height, int BandPx, int GlowRadiusPx, float GlowAlpha,
    int RainbowPeriodPx, float RainbowSaturation, float RainbowValue, float RainbowPhase, bool StraightRgbFill)
{
    /// <summary>The rows text may use: everything but the transparent bands and the glow's room.</summary>
    public int LineHeight => Height - 2 * BandPx - 2 * GlowRadiusPx;

    /// <summary>The line box's top row (Fredoka's font box top sits here).</summary>
    public int LineTop => BandPx + GlowRadiusPx;
}

/// <summary>The rainbow: one hue per column, repeating every <see cref="TitleStyle.RainbowPeriodPx"/> pixels.</summary>
internal static class Rainbow
{
    /// <summary>C(x) = HSV(frac(phase + x/period), s, v), red at x = 0 with phase 0.</summary>
    public static (byte R, byte G, byte B) ColumnRgb(TitleStyle style, int x)
    {
        double h = style.RainbowPhase + (double)x / style.RainbowPeriodPx;
        h -= Math.Floor(h);
        return Hsv(h, style.RainbowSaturation, style.RainbowValue);
    }

    public static (byte R, byte G, byte B) Hsv(double h, double s, double v)
    {
        double sector = h * 6;
        int i = (int)Math.Floor(sector) % 6;
        double f = sector - Math.Floor(sector);
        double p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        var (r, g, b) = i switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        static byte B8(double c) => (byte)Math.Clamp((int)Math.Round(c * 255), 0, 255);
        return (B8(r), B8(g), B8(b));
    }
}

/// <summary>Rendered glyph bitmaps for placed glyphs, cached (the same glyphs recur in every copy and song).</summary>
internal interface IGlyphSource
{
    GlyphBitmap Bitmap(PlacedGlyph glyph, float scaleX);
}

/// <summary>Draws glyphs through their faces, with an LRU cache keyed by face, glyph and scales.</summary>
internal sealed class StbGlyphSource(int capacity = 1024) : IGlyphSource
{
    private readonly Dictionary<(IShapingFace, int, float, float), LinkedListNode<((IShapingFace, int, float, float) Key, GlyphBitmap Bitmap)>> map = new();
    private readonly LinkedList<((IShapingFace, int, float, float) Key, GlyphBitmap Bitmap)> order = new();

    public int Count => map.Count;

    public GlyphBitmap Bitmap(PlacedGlyph g, float scaleX)
    {
        var key = (g.Face, g.Glyph, g.Scale * scaleX, g.Scale);
        if (map.TryGetValue(key, out var node))
        {
            order.Remove(node);
            order.AddFirst(node);
            return node.Value.Bitmap;
        }
        var bitmap = g.Face.Render(g.Glyph, g.Scale * scaleX, g.Scale);
        map[key] = order.AddFirst((key, bitmap));
        if (map.Count > capacity)
        {
            map.Remove(order.Last!.Value.Key);
            order.RemoveLast();
        }
        return bitmap;
    }

    public void Clear()
    {
        map.Clear();
        order.Clear();
    }
}

/// <summary>
/// Draws a laid-out title into the strip as RGBA (4 bytes per texel, rows top to bottom): coverage composited with max
/// and wrapped across the seam, clipped to the rows between the bands; a same-hue glow (dilate then box blur, times
/// <see cref="TitleStyle.GlowAlpha"/>); colour C(x) per column, premultiplied by alpha (black where transparent), or
/// C(x) everywhere with <see cref="TitleStyle.StraightRgbFill"/>.
/// </summary>
internal static class TitleStripRenderer
{
    public static byte[] Render(StripLayout layout, IGlyphSource glyphs, TitleStyle style, float baselineY)
    {
        int w = style.Width, h = style.Height;
        var coverage = new byte[w * h];
        int top = style.BandPx, bottom = h - style.BandPx;
        int baseline = (int)Math.Round(baselineY);
        for (int copy = 0; copy < layout.Copies; copy++)
        {
            float copyX = copy * layout.Period;
            foreach (var laid in layout.Elements)
                foreach (var g in laid.Element.Glyphs)
                {
                    var bmp = glyphs.Bitmap(g, layout.ScaleX);
                    if (bmp.Width == 0) continue;
                    int ox = (int)Math.Round(copyX + (laid.X + g.Dx) * layout.ScaleX) + bmp.OffsetX;
                    int oy = baseline + (int)Math.Round(g.Dy) + bmp.OffsetY;
                    for (int y = 0; y < bmp.Height; y++)
                    {
                        int ty = oy + y;
                        if (ty < top || ty >= bottom) continue;   // clipped to the usable band
                        int row = ty * w, src = y * bmp.Width;
                        for (int x = 0; x < bmp.Width; x++)
                        {
                            byte c = bmp.Coverage[src + x];
                            if (c == 0) continue;
                            int tx = ((ox + x) % w + w) % w;   // wraps across the seam
                            if (c > coverage[row + tx]) coverage[row + tx] = c;
                        }
                    }
                }
        }

        var alpha = Glow(coverage, style, top, bottom);
        var rgba = new byte[w * h * 4];
        for (int x = 0; x < w; x++)
        {
            var (r, g, b) = Rainbow.ColumnRgb(style, x);
            for (int y = 0; y < h; y++)
            {
                int i = y * w + x, o = i * 4;
                byte a = alpha[i];
                if (style.StraightRgbFill)
                {
                    rgba[o] = r; rgba[o + 1] = g; rgba[o + 2] = b;
                }
                else if (a != 0)
                {
                    rgba[o] = Premultiply(r, a); rgba[o + 1] = Premultiply(g, a); rgba[o + 2] = Premultiply(b, a);
                }
                rgba[o + 3] = a;
            }
        }
        return rgba;
    }

    internal static byte Premultiply(byte c, byte a) => (byte)((c * a + 127) / 255);

    /// <summary>α = max(coverage, glow); the glow is the coverage dilated by the radius, box-blurred by it, times the
    /// glow alpha. x wraps; rows outside [top, bottom) stay 0.</summary>
    private static byte[] Glow(byte[] coverage, TitleStyle style, int top, int bottom)
    {
        int w = style.Width, h = style.Height, r = style.GlowRadiusPx;
        if (r <= 0 || style.GlowAlpha <= 0) return coverage;
        var a = Pass(coverage, w, h, r, horizontal: true, max: true);
        a = Pass(a, w, h, r, horizontal: false, max: true);
        a = Pass(a, w, h, r, horizontal: true, max: false);
        a = Pass(a, w, h, r, horizontal: false, max: false);
        var result = new byte[w * h];
        for (int y = top; y < bottom; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                byte glow = (byte)Math.Round(a[i] * style.GlowAlpha);
                result[i] = Math.Max(coverage[i], glow);
            }
        return result;
    }

    private static byte[] Pass(byte[] src, int w, int h, int r, bool horizontal, bool max)
    {
        var dst = new byte[src.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int acc = 0;
                for (int d = -r; d <= r; d++)
                {
                    int v;
                    if (horizontal) v = src[y * w + ((x + d) % w + w) % w];
                    else
                    {
                        int yy = y + d;
                        v = yy < 0 || yy >= h ? 0 : src[yy * w + x];
                    }
                    acc = max ? Math.Max(acc, v) : acc + v;
                }
                dst[y * w + x] = (byte)(max ? acc : (acc + r) / (2 * r + 1));
            }
        return dst;
    }
}
