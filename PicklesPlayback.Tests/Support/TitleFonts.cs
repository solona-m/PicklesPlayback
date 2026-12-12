using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests.Support;

/// <summary>Runs only where Dalamud's Noto Sans CJK font is installed (a dev machine with XIVLauncher); skipped elsewhere.</summary>
public sealed class DalamudFontFactAttribute : FactAttribute
{
    public DalamudFontFactAttribute()
    {
        if (TitleFonts.NotoPath == null) Skip = "Dalamud's NotoSansCJK-Medium.ttc is not installed here";
    }
}

/// <summary>The title scroller's faces for tests: the embedded Fredoka, and Dalamud's Noto when it is installed.</summary>
internal static class TitleFonts
{
    public static readonly string? NotoPath = FindNoto();

    private static readonly Lazy<StbFace> fredoka = new(() => new StbFace("Fredoka", TitleVfxTuning.ReadResource(FontLoader.FredokaResource)));
    private static readonly Lazy<StbFace?> noto = new(() => NotoPath == null ? null : new StbFace("Noto Sans CJK", File.ReadAllBytes(NotoPath), 0));

    public static StbFace Fredoka => fredoka.Value;
    public static StbFace? Noto => noto.Value;

    public static TitleStyle Style => TitleVfxTuning.Style;

    public static GlyphShaper Shaper(bool withNoto) => TitleTextureFactory.ShaperFor(Fredoka, withNoto ? Noto : null, Style);

    private static string? FindNoto()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var channel in new[] { "dev", "stable" })
        {
            string p = Path.Combine(appData, "XIVLauncher", "dalamudAssets", channel, "UIRes", "NotoSansCJK-Medium.ttc");
            if (File.Exists(p)) return p;
        }
        return null;
    }
}

/// <summary>A reference BC3 (DXT5) decoder, written from the format, for checking the encoder.</summary>
internal static class Bc3Decoder
{
    public static byte[] Decode(ReadOnlySpan<byte> data, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        int bw = (width + 3) / 4, bh = (height + 3) / 4;
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                var b = data.Slice((by * bw + bx) * 16, 16);
                int a0 = b[0], a1 = b[1];
                var ap = new int[8];
                ap[0] = a0; ap[1] = a1;
                if (a0 > a1) for (int i = 1; i < 7; i++) ap[i + 1] = ((7 - i) * a0 + i * a1) / 7;
                else
                {
                    for (int i = 1; i < 5; i++) ap[i + 1] = ((5 - i) * a0 + i * a1) / 5;
                    ap[6] = 0; ap[7] = 255;
                }
                ulong abits = 0;
                for (int i = 0; i < 6; i++) abits |= (ulong)b[2 + i] << (8 * i);
                ushort c0 = (ushort)(b[8] | b[9] << 8), c1 = (ushort)(b[10] | b[11] << 8);
                var cp = new int[12];
                Unpack(c0, cp, 0); Unpack(c1, cp, 3);
                for (int c = 0; c < 3; c++) { cp[6 + c] = (2 * cp[c] + cp[3 + c]) / 3; cp[9 + c] = (cp[c] + 2 * cp[3 + c]) / 3; }
                uint cbits = (uint)(b[12] | b[13] << 8 | b[14] << 16 | b[15] << 24);
                for (int i = 0; i < 16; i++)
                {
                    int x = bx * 4 + i % 4, y = by * 4 + i / 4;
                    if (x >= width || y >= height) continue;
                    int o = (y * width + x) * 4, ci = (int)(cbits >> (2 * i)) & 3;
                    rgba[o] = (byte)cp[ci * 3]; rgba[o + 1] = (byte)cp[ci * 3 + 1]; rgba[o + 2] = (byte)cp[ci * 3 + 2];
                    rgba[o + 3] = (byte)ap[(int)(abits >> (3 * i)) & 7];
                }
            }
        return rgba;
    }

    private static void Unpack(ushort c, int[] p, int at)
    {
        int r = c >> 11, g = (c >> 5) & 63, b = c & 31;
        p[at] = (r << 3) | (r >> 2); p[at + 1] = (g << 2) | (g >> 4); p[at + 2] = (b << 3) | (b >> 2);
    }
}
