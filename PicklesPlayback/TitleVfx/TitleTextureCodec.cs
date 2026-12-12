using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace PicklesPlayback.TitleVfx;

/// <summary>One mip level: RGBA, 4 bytes per texel.</summary>
internal sealed record MipLevel(int Width, int Height, byte[] Rgba);

/// <summary>
/// The mip chain: each level the 2×2 box average of the one above (1×2 or 2×1 once a side is 1). Texels are
/// premultiplied, so plain averages keep transparent texels black. With <c>straightRgbFill</c> the colour is
/// premultiplied for the average and divided back out, using the plain RGB average where the averaged alpha is 0.
/// </summary>
internal static class MipChain
{
    public static List<MipLevel> Build(MipLevel top, int levels, bool straightRgbFill)
    {
        var chain = new List<MipLevel> { top };
        while (chain.Count < levels)
        {
            var src = chain[^1];
            int w = Math.Max(1, src.Width / 2), h = Math.Max(1, src.Height / 2);
            int fx = src.Width > 1 ? 2 : 1, fy = src.Height > 1 ? 2 : 1, n = fx * fy;
            var dst = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0, pr = 0, pg = 0, pb = 0;
                    for (int dy = 0; dy < fy; dy++)
                        for (int dx = 0; dx < fx; dx++)
                        {
                            int i = ((y * fy + dy) * src.Width + x * fx + dx) * 4;
                            int sa = src.Rgba[i + 3];
                            r += src.Rgba[i]; g += src.Rgba[i + 1]; b += src.Rgba[i + 2]; a += sa;
                            pr += src.Rgba[i] * sa; pg += src.Rgba[i + 1] * sa; pb += src.Rgba[i + 2] * sa;
                        }
                    int o = (y * w + x) * 4;
                    if (straightRgbFill && a > 0)
                    {
                        dst[o] = (byte)Math.Min(255, (pr + a / 2) / a);
                        dst[o + 1] = (byte)Math.Min(255, (pg + a / 2) / a);
                        dst[o + 2] = (byte)Math.Min(255, (pb + a / 2) / a);
                    }
                    else
                    {
                        dst[o] = (byte)((r + n / 2) / n);
                        dst[o + 1] = (byte)((g + n / 2) / n);
                        dst[o + 2] = (byte)((b + n / 2) / n);
                    }
                    dst[o + 3] = (byte)((a + n / 2) / n);
                }
            chain.Add(new MipLevel(w, h, dst));
        }
        return chain;
    }
}

/// <summary>
/// A BC3 (DXT5) encoder: per 4×4 block an interpolated alpha block (8-value mode) and a 4-colour block whose endpoints are
/// the block's extremes along its main colour direction (all 16 texels count). Sides under 4 are padded by repeating the
/// edge texels. Output is max(4,w)·max(4,h) bytes.
/// </summary>
internal static class Bc3Encoder
{
    public static byte[] Encode(MipLevel level)
    {
        int bw = (level.Width + 3) / 4, bh = (level.Height + 3) / 4;
        var output = new byte[bw * bh * 16];
        Span<byte> block = stackalloc byte[64];
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        int sx = Math.Min(bx * 4 + x, level.Width - 1), sy = Math.Min(by * 4 + y, level.Height - 1);
                        int s = (sy * level.Width + sx) * 4, d = (y * 4 + x) * 4;
                        block[d] = level.Rgba[s]; block[d + 1] = level.Rgba[s + 1]; block[d + 2] = level.Rgba[s + 2]; block[d + 3] = level.Rgba[s + 3];
                    }
                var dst = output.AsSpan((by * bw + bx) * 16, 16);
                EncodeAlpha(block, dst[..8]);
                EncodeColour(block, dst[8..]);
            }
        return output;
    }

    private static void EncodeAlpha(ReadOnlySpan<byte> block, Span<byte> dst)
    {
        byte lo = 255, hi = 0;
        for (int i = 0; i < 16; i++)
        {
            byte a = block[i * 4 + 3];
            if (a < lo) lo = a;
            if (a > hi) hi = a;
        }
        dst[0] = hi;
        dst[1] = lo;
        Span<int> palette = stackalloc int[8];
        palette[0] = hi;
        palette[1] = lo;
        for (int i = 1; i < 7; i++) palette[i + 1] = ((7 - i) * hi + i * lo + 3) / 7;
        ulong bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int a = block[i * 4 + 3], best = 0, bestErr = int.MaxValue;
            if (hi != lo)
                for (int p = 0; p < 8; p++)
                {
                    int err = Math.Abs(palette[p] - a);
                    if (err < bestErr) { bestErr = err; best = p; }
                }
            bits |= (ulong)best << (3 * i);
        }
        for (int i = 0; i < 6; i++) dst[2 + i] = (byte)(bits >> (8 * i));
    }

    private static void EncodeColour(ReadOnlySpan<byte> block, Span<byte> dst)
    {
        // The main direction: from the darkest to the brightest-by-range texel along the widest channel spread.
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        for (int i = 0; i < 16; i++)
        {
            int r = block[i * 4], g = block[i * 4 + 1], b = block[i * 4 + 2];
            minR = Math.Min(minR, r); minG = Math.Min(minG, g); minB = Math.Min(minB, b);
            maxR = Math.Max(maxR, r); maxG = Math.Max(maxG, g); maxB = Math.Max(maxB, b);
        }
        int dr = maxR - minR, dg = maxG - minG, db = maxB - minB;
        int lowI = 0, highI = 0, lowP = int.MaxValue, highP = int.MinValue;
        for (int i = 0; i < 16; i++)
        {
            int p = block[i * 4] * dr + block[i * 4 + 1] * dg + block[i * 4 + 2] * db;
            if (p < lowP) { lowP = p; lowI = i; }
            if (p > highP) { highP = p; highI = i; }
        }
        ushort c0 = To565(block[highI * 4], block[highI * 4 + 1], block[highI * 4 + 2]);
        ushort c1 = To565(block[lowI * 4], block[lowI * 4 + 1], block[lowI * 4 + 2]);
        if (c0 < c1) (c0, c1) = (c1, c0);
        BinaryPrimitives.WriteUInt16LittleEndian(dst, c0);
        BinaryPrimitives.WriteUInt16LittleEndian(dst[2..], c1);

        Span<int> pal = stackalloc int[12];
        From565(c0, pal[..3]);
        From565(c1, pal.Slice(3, 3));
        for (int c = 0; c < 3; c++)
        {
            pal[6 + c] = (2 * pal[c] + pal[3 + c] + 1) / 3;
            pal[9 + c] = (pal[c] + 2 * pal[3 + c] + 1) / 3;
        }
        uint bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestErr = int.MaxValue;
            if (c0 != c1)
                for (int p = 0; p < 4; p++)
                {
                    int er = block[i * 4] - pal[p * 3], eg = block[i * 4 + 1] - pal[p * 3 + 1], eb = block[i * 4 + 2] - pal[p * 3 + 2];
                    int err = er * er + eg * eg + eb * eb;
                    if (err < bestErr) { bestErr = err; best = p; }
                }
            bits |= (uint)best << (2 * i);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(dst[4..], bits);
    }

    internal static ushort To565(int r, int g, int b) =>
        (ushort)(((r * 31 + 127) / 255 << 11) | ((g * 63 + 127) / 255 << 5) | ((b * 31 + 127) / 255));

    internal static void From565(ushort c, Span<int> rgb)
    {
        int r = c >> 11, g = (c >> 5) & 63, b = c & 31;
        rgb[0] = (r << 3) | (r >> 2);
        rgb[1] = (g << 2) | (g >> 4);
        rgb[2] = (b << 3) | (b >> 2);
    }
}

/// <summary>
/// The game's texture file (ATEX/.tex): an 80-byte header (type 0x00800000, format 0x3431 BC3, width, height, depth 1, mip
/// count, array size 0, LoD offsets {0,1,2}, 13 surface offsets), then each mip's BC3 data.
/// </summary>
internal static class AtexWriter
{
    public const int HeaderSize = 80;

    public static byte[] Write(int width, int height, IReadOnlyList<byte[]> mips)
    {
        if (mips.Count is < 1 or > 13) throw new ArgumentOutOfRangeException(nameof(mips));
        int total = HeaderSize;
        foreach (var m in mips) total += m.Length;
        var file = new byte[total];
        var s = file.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, 0x00800000);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], 0x3431);
        BinaryPrimitives.WriteUInt16LittleEndian(s[8..], (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(s[10..], (ushort)height);
        BinaryPrimitives.WriteUInt16LittleEndian(s[12..], 1);
        s[14] = (byte)mips.Count;
        s[15] = 0;
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteUInt32LittleEndian(s[(16 + 4 * i)..], (uint)i);
        int offset = HeaderSize;
        for (int i = 0; i < mips.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(s[(28 + 4 * i)..], (uint)offset);
            mips[i].CopyTo(s[offset..]);
            offset += mips[i].Length;
        }
        return file;
    }
}
