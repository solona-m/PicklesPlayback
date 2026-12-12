using System;
using System.IO;
using System.Runtime.InteropServices;
using StbTrueTypeSharp;
using static StbTrueTypeSharp.StbTrueType;

namespace PicklesPlayback.TitleVfx;

/// <summary>A glyph's ink box in font units (y up), or empty for a glyph with no outline (a space).</summary>
internal readonly record struct InkBox(int X0, int Y0, int X1, int Y1)
{
    public bool IsEmpty => X1 <= X0 || Y1 <= Y0;
}

/// <summary>A rendered glyph: 8-bit coverage, <see cref="Width"/>×<see cref="Height"/>, its top-left at
/// (<see cref="OffsetX"/>, <see cref="OffsetY"/>) pixels from the glyph's origin on the baseline (y down).</summary>
internal sealed record GlyphBitmap(int Width, int Height, int OffsetX, int OffsetY, byte[] Coverage)
{
    public static readonly GlyphBitmap Empty = new(0, 0, 0, 0, []);
}

/// <summary>What the shaper needs from a face: glyph lookup, metrics in font units, and a bitmap at a scale.</summary>
internal interface IShapingFace
{
    string Name { get; }

    /// <summary>The glyph index for a code point; 0 when the face lacks it.</summary>
    int Glyph(int codePoint);

    InkBox Box(int glyph);

    /// <summary>Advance width in font units.</summary>
    int Advance(int glyph);

    /// <summary>Pixels per font unit at which the em is <paramref name="pixelsPerEm"/> pixels.</summary>
    float ScaleForEm(float pixelsPerEm);

    /// <summary>The face's bounding box over all glyphs (font units).</summary>
    InkBox FontBox { get; }

    GlyphBitmap Render(int glyph, float scaleX, float scaleY);
}

/// <summary>
/// One face of a TrueType/OpenType font (glyf or CFF outlines; a TTC face by index) through StbTrueTypeSharp. The font
/// bytes stay pinned until <see cref="Dispose"/>. Not thread-safe: built on the font task, then used on one thread.
/// </summary>
internal sealed unsafe class StbFace : IShapingFace, IDisposable
{
    private readonly byte[] data;
    private GCHandle pin;
    private readonly stbtt_fontinfo info = new();

    public string Name { get; }
    public InkBox FontBox { get; }

    public StbFace(string name, byte[] data, int index = 0)
    {
        Name = name;
        this.data = data;
        pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            byte* p = (byte*)pin.AddrOfPinnedObject();
            int offset = stbtt_GetFontOffsetForIndex(p, index);
            if (offset < 0 || stbtt_InitFont(info, p, offset) == 0)
                throw new InvalidDataException($"{name}: not a readable font (face {index})");
            int x0, y0, x1, y1;
            stbtt_GetFontBoundingBox(info, &x0, &y0, &x1, &y1);
            FontBox = new InkBox(x0, y0, x1, y1);
        }
        catch
        {
            pin.Free();
            throw;
        }
    }

    public int Glyph(int codePoint) => stbtt_FindGlyphIndex(info, codePoint);

    public InkBox Box(int glyph)
    {
        int x0, y0, x1, y1;
        return stbtt_GetGlyphBox(info, glyph, &x0, &y0, &x1, &y1) == 0 ? default : new InkBox(x0, y0, x1, y1);
    }

    public int Advance(int glyph)
    {
        int advance, lsb;
        stbtt_GetGlyphHMetrics(info, glyph, &advance, &lsb);
        return advance;
    }

    public float ScaleForEm(float pixelsPerEm) => stbtt_ScaleForMappingEmToPixels(info, pixelsPerEm);

    public GlyphBitmap Render(int glyph, float scaleX, float scaleY)
    {
        int w, h, xo, yo;
        byte* bitmap = stbtt_GetGlyphBitmap(info, scaleX, scaleY, glyph, &w, &h, &xo, &yo);
        if (bitmap == null || w <= 0 || h <= 0)
        {
            if (bitmap != null) stbtt_FreeBitmap(bitmap, null);
            return GlyphBitmap.Empty;
        }
        try
        {
            var coverage = new byte[w * h];
            new ReadOnlySpan<byte>(bitmap, w * h).CopyTo(coverage);
            return new GlyphBitmap(w, h, xo, yo, coverage);
        }
        finally
        {
            stbtt_FreeBitmap(bitmap, null);
        }
    }

    public void Dispose()
    {
        if (pin.IsAllocated) pin.Free();
        GC.KeepAlive(data);
    }
}
