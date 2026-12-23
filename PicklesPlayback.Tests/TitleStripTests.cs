using System.Buffers.Binary;
using System.Text.Json;
using PicklesPlayback.Tests.Support;
using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Phase B: shaping, layout, the rainbow render, mips, BC3 and the ATEX (docs/design/title-scroller.md).</summary>
public class TitleStripTests
{
    private static TitleStyle Style => TitleVfxTuning.Style;
    private static readonly StbGlyphSource Glyphs = new();

    private static MipLevel Strip(string text, bool noto = false, TitleStyle? style = null) =>
        TitleTextureFactory.DrawStrip(text, TitleFonts.Shaper(noto), Glyphs, style ?? Style)!;

    private static byte A(MipLevel m, int x, int y) => m.Rgba[(y * m.Width + x) * 4 + 3];

    private static (int R, int G, int B) Rgb(MipLevel m, int x, int y)
    {
        int o = (y * m.Width + x) * 4;
        return (m.Rgba[o], m.Rgba[o + 1], m.Rgba[o + 2]);
    }

    private static ShapedElement El(float advance, bool space = false) => new(space ? " " : "x", advance, [], space);

    private static readonly ShapedElement Dots = El(30);

    // ---------------------------------------------------------------- B0 gates

    [Fact] // [AC-title-scroller-10]
    [Trait("Speed", "Slow")]
    public void StbFace_Gates_GlyfAndCff()
    {
        var f = TitleFonts.Fredoka;
        var h = f.Box(f.Glyph('H'));
        Assert.Equal(690, h.Y1);
        Assert.InRange(h.Y0, -11, -7);
        Assert.Equal((-246, 986), (f.FontBox.Y0, f.FontBox.Y1));
        Assert.Equal(0, f.Glyph(0x1F600));
        foreach (char c in "Dancing Queen - ABBA Café Été".Replace(" ", ""))
            Assert.NotEqual(0, f.Render(f.Glyph(c), 0.1f, 0.1f).Width);
        if (TitleFonts.Noto is not { } n) return;
        var nh = n.Box(n.Glyph('H'));
        Assert.Equal(737, nh.Y1);
        Assert.InRange(nh.Y0, -2, 2);
        Assert.Equal(0, n.Glyph(0x1F600));
        foreach (var r in "あ漢한Ж♪".EnumerateRunes()) Assert.NotEqual(0, n.Render(n.Glyph(r.Value), 0.1f, 0.1f).Width);
    }

    // ---------------------------------------------------------------- shaping

    [Fact] // [AC-title-scroller-10]
    public void StbGlyphSource_Fredoka_DrawsLatin()
    {
        var shaped = TitleFonts.Shaper(false).Shape("Dancing Queen - ABBA Café Été");
        Assert.Equal("Dancing Queen - ABBA Café Été".Length, shaped.Count);
        Assert.All(shaped.SelectMany(e => e.Glyphs), g => Assert.Same(TitleFonts.Fredoka, g.Face));
        Assert.All(shaped.SelectMany(e => e.Glyphs), g => Assert.NotEqual(0, g.Glyph));
    }

    [DalamudFontFact] // [AC-title-scroller-3][EDGE-title-scroller-39]
    [Trait("Speed", "Slow")]
    public void StbGlyphSource_DrawsLatinKanaHanHangul()
    {
        var shaped = TitleFonts.Shaper(true).Shape("Aあ漢한");
        Assert.Equal(4, shaped.Count);
        Assert.Same(TitleFonts.Fredoka, shaped[0].Glyphs[0].Face);
        Assert.All(shaped.Skip(1), e => Assert.Same(TitleFonts.Noto, e.Glyphs[0].Face));
        Assert.All(shaped, e => Assert.NotEqual(0, Glyphs.Bitmap(e.Glyphs[0], 1).Width));
    }

    [DalamudFontFact] // [EDGE-title-scroller-39]
    public void GlyphShaper_FaceSelection_FredokaFirst_NotoForMissing()
    {
        var shaped = TitleFonts.Shaper(true).Shape("é♪Ж～");
        Assert.Same(TitleFonts.Fredoka, shaped[0].Glyphs[0].Face);
        Assert.All(shaped.Skip(1), e => Assert.Same(TitleFonts.Noto, e.Glyphs[0].Face));
    }

    [DalamudFontFact] // [EDGE-title-scroller-39]
    public void GlyphShaper_NotoMatchesFredokaCapHeightAndBaseline()
    {
        var shaper = TitleFonts.Shaper(true);
        var f = Glyphs.Bitmap(new PlacedGlyph(TitleFonts.Fredoka, TitleFonts.Fredoka.Glyph('H'), shaper.ScaleOf(TitleFonts.Fredoka), 0, 0), 1);
        var n = Glyphs.Bitmap(new PlacedGlyph(TitleFonts.Noto!, TitleFonts.Noto!.Glyph('H'), shaper.ScaleOf(TitleFonts.Noto!), 0, 0), 1);
        Assert.InRange(n.OffsetY - f.OffsetY, -1, 1);                              // the tops
        Assert.InRange(n.OffsetY + n.Height - (f.OffsetY + f.Height), -1, 1);      // the bottoms (baseline)
    }

    [Fact] // [EDGE-title-scroller-40]
    public void GlyphShaper_ComposesMissingPrecomposed_FromFredokaBaseAndMarks()
    {
        var shaper = TitleFonts.Shaper(false);
        var f = TitleFonts.Fredoka;
        float s = shaper.ScaleOf(f);
        foreach (string letter in new[] { "ő", "č", "Ő", "ą" })
        {
            Assert.Equal(0, f.Glyph(letter[0]));
            var e = shaper.ShapeElement(letter)!;
            Assert.Equal(2, e.Glyphs.Count);
            Assert.All(e.Glyphs, g => Assert.Same(f, g.Face));
            InkBox b = f.Box(e.Glyphs[0].Glyph), m = f.Box(e.Glyphs[1].Glyph);
            float baseLeft = b.X0 * s, baseRight = b.X1 * s;
            float markLeft = e.Glyphs[1].Dx + m.X0 * s, markRight = e.Glyphs[1].Dx + m.X1 * s;
            if (letter == "ą") Assert.InRange(markRight - baseRight, -1, 1);   // ogonek right-aligned
            else Assert.InRange((markLeft + markRight) / 2 - (baseLeft + baseRight) / 2, -1, 1);
            if (letter == "Ő")
            {
                float markTop = m.Y1 * s - e.Glyphs[1].Dy;   // pixels above the baseline
                Assert.True(markTop <= f.FontBox.Y1 * s + 0.01f, "Ő's mark stays inside the line box");
                Assert.True(e.Glyphs[1].Dy < 0, "lifted over the capital");
            }
        }
    }

    [Fact] // [EDGE-title-scroller-41]
    public void GlyphShaper_BaseLetterFallback_Si()
    {
        var shaped = TitleFonts.Shaper(false).Shape("și");
        Assert.Equal(2, shaped.Count);
        Assert.Equal(new[] { TitleFonts.Fredoka.Glyph('s'), TitleFonts.Fredoka.Glyph('i') }, shaped.Select(e => Assert.Single(e.Glyphs).Glyph));
    }

    [Fact] // [EDGE-title-scroller-4][EDGE-title-scroller-41]
    public void GlyphShaper_EmojiFlagKeycapAndUncomposableDroppedWhole_JoinersNeverDrawn()
    {
        var shaper = TitleFonts.Shaper(TitleFonts.Noto != null);
        Assert.Equal("AB", string.Concat(shaper.Shape("A👩‍💻B").Select(e => e.Text)));
        Assert.Empty(shaper.Shape("🇯🇵"));
        Assert.Empty(shaper.Shape("1️⃣"));
        Assert.Empty(shaper.Shape("Ħ"));
        Assert.Empty(shaper.Shape("😀😀"));
        foreach (var e in shaper.Shape("A‍B️C"))
            Assert.All(e.Glyphs, g => Assert.NotEqual(0, g.Glyph));
        if (TitleFonts.Noto != null) Assert.Same(TitleFonts.Noto, Assert.Single(Assert.Single(shaper.Shape("♥️")).Glyphs).Face);
        foreach (var e in shaper.Shape("Ő漢A"))
            Assert.Single(e.Glyphs.Select(g => g.Face).Distinct());   // never split across faces
    }

    [DalamudFontFact] // [EDGE-title-scroller-41]
    public void GlyphShaper_SequenceWithDrawableFirstCodePoint_DroppedWhole()
    {
        var shaper = TitleFonts.Shaper(true);
        // The base is drawable here (♥ is in Noto, A in Fredoka), so only the sequence rule drops them.
        Assert.NotEqual(0, TitleFonts.Noto.Glyph(0x2665));
        Assert.Empty(shaper.Shape("\u2665\u200D\U0001F525"));         // ♥ ZWJ 🔥: one cluster
        Assert.Empty(shaper.Shape("A\U0001F3FD"));                      // A + a skin tone: one cluster
        Assert.Equal("AB", string.Concat(shaper.Shape("AB").Select(e => e.Text)));
        Assert.Empty(shaper.Shape("\u2764\uFE0F\u200D\U0001F525"));   // ❤️‍🔥
        Assert.Empty(shaper.Shape("\u270C\U0001F3FD"));                 // ✌ + a skin tone
        Assert.Empty(shaper.Shape("\U0001F44D\U0001F3FD"));
    }

    [Fact] // [EDGE-title-scroller-41]
    public void GlyphShaper_HebrewRunInReadingOrder_LatinUntouched()
    {
        var shaper = TitleFonts.Shaper(false);
        string Drawn(string t) => string.Concat(shaper.Shape(t).Select(e => e.Text));
        Assert.Equal("\u05DD\u05DC\u05D5\u05E2 \u05DD\u05D5\u05DC\u05E9 - Artist", Drawn("\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD - Artist"));
        Assert.Equal("Abc - Def", Drawn("Abc - Def"));
    }

    [Fact] // [EDGE-title-scroller-41]
    public void GlyphShaper_DroppedPart_LeavesNoDanglingSeparator()
    {
        var shaper = TitleFonts.Shaper(false);
        string Drawn(string t) => string.Concat(shaper.Shape(t).Select(e => e.Text));
        Assert.Equal("Artist", Drawn("\u0645\u0631\u062D\u0628\u0627 - Artist"));
        Assert.Equal("Title", Drawn("Title - \U0001F600"));
        Assert.Equal("- Intro -", Drawn("- Intro -"));   // nothing dropped: kept as written
    }

    [Fact] // [EDGE-title-scroller-4]
    public void GlyphShaper_LoneSurrogate_DroppedNotThrown()
    {
        var shaper = TitleFonts.Shaper(false);
        Assert.Equal("abc", string.Concat(shaper.Shape("\uD800abc\uDC00").Select(e => e.Text)));
    }

    [Fact] // [EDGE-title-scroller-42]
    public void GlyphShaper_IpaBase_MarkPlaced()
    {
        var f = TitleFonts.Fredoka;
        Assert.True(GlyphShaper.MarksPlaceable(0x0259));   // ə
        Assert.False(GlyphShaper.MarksPlaceable(0x30BB));  // セ
        if (f.Glyph(0x0259) != 0) Assert.Equal(2, Assert.Single(TitleFonts.Shaper(false).Shape("\u0259\u0301")).Glyphs.Count);
    }

    [Fact] // [EDGE-title-scroller-42]
    public void GlyphShaper_NfcFirst_DecomposedEqualsPrecomposed()
    {
        var shaper = TitleFonts.Shaper(false);
        var a = Assert.Single(shaper.Shape("é"));
        var b = Assert.Single(shaper.Shape("é"));
        Assert.Equal(TitleFonts.Fredoka.Glyph('é'), Assert.Single(a.Glyphs).Glyph);
        Assert.Equal(b.Glyphs, a.Glyphs);
    }

    [Fact] // [EDGE-title-scroller-42]
    public void GlyphShaper_UncomposableMarkInNfc_PlacedOverBase()
    {
        var shaper = TitleFonts.Shaper(false);
        var f = TitleFonts.Fredoka;
        float s = shaper.ScaleOf(f);
        var e = Assert.Single(shaper.Shape("n̈"));
        Assert.Equal(2, e.Glyphs.Count);
        InkBox n = f.Box(e.Glyphs[0].Glyph), m = f.Box(e.Glyphs[1].Glyph);
        Assert.InRange((e.Glyphs[1].Dx + (m.X0 + m.X1) * s / 2) - (n.X0 + n.X1) * s / 2, -1, 1);
        int xHeight = f.Box(f.Glyph('x')).Y1;
        Assert.True(m.Y0 * s - e.Glyphs[1].Dy >= xHeight * s, "above the x-height");
    }

    [DalamudFontFact] // [EDGE-title-scroller-42]
    public void GlyphShaper_NonLatinBaseWithUncomposedMark_BaseAlone()
    {
        var e = Assert.Single(TitleFonts.Shaper(true).Shape("セ゚"));
        var g = Assert.Single(e.Glyphs);
        Assert.Same(TitleFonts.Noto, g.Face);
        Assert.Equal(TitleFonts.Noto!.Glyph('セ'), g.Glyph);
    }

    // ---------------------------------------------------------------- layout

    [Fact] // [AC-title-scroller-3][EDGE-title-scroller-6]
    public void Layout_ShortTitle_CopiesDivideStrip()
    {
        var l = TitleStripLayout.Lay([El(500)], Dots, 4096, 100);
        Assert.Equal(6, l.Copies);
        Assert.Equal(4096f / 6, l.Period, 3);
        Assert.Equal(1, l.ScaleX);
        Assert.True(l.Period - 500 >= 100);
    }

    [Fact] // [EDGE-title-scroller-6]
    public void Layout_LargeGap_ExtraCopy()
    {
        // 1000 + 100 fits 3 times (gap 365 > 200); 4 copies leave a gap of 24, under half the minimum: kept at 3.
        Assert.Equal(3, TitleStripLayout.Lay([El(1000)], Dots, 4096, 100).Copies);
        // 1300 + 100 fits twice (gap 748 > 200); 3 copies leave 65 ≥ 50: one more.
        Assert.Equal(3, TitleStripLayout.Lay([El(1300)], Dots, 4096, 100).Copies);
    }

    [Fact] // [AC-title-scroller-3][EDGE-title-scroller-5]
    public void Layout_LongTitle_SqueezeThenEllipsis()
    {
        var squeezed = TitleStripLayout.Lay([El(4500)], Dots, 4096, 100);
        Assert.Equal((1, false), (squeezed.Copies, squeezed.Cut));
        Assert.Equal((4096 - 100) / 4500f, squeezed.ScaleX, 4);

        var cut = TitleStripLayout.Lay(Enumerable.Range(0, 100).Select(_ => El(100)).ToList(), Dots, 4096, 100);
        Assert.True(cut.Cut);
        Assert.Equal(TitleStripLayout.MinSqueeze, cut.ScaleX);
        Assert.Same(Dots, cut.Elements[^1].Element);
        float width = (cut.Elements[^1].X + Dots.Advance) * cut.ScaleX;
        Assert.True(width <= 4096 - 100);
    }

    [Fact] // [EDGE-title-scroller-5]
    public void Layout_CutOnTextElementBoundary()
    {
        var elements = Enumerable.Range(0, 60).Select(i => i % 5 == 4 ? El(40, space: true) : El(170)).ToList();
        var cut = TitleStripLayout.Lay(elements, Dots, 4096, 100);
        Assert.True(cut.Cut);
        Assert.False(cut.Elements[^2].Element.IsSpace);   // no space before the dots
        Assert.All(cut.Elements.SkipLast(1), l => Assert.Contains(l.Element, elements));
    }

    [Fact] // [EDGE-title-scroller-8][EDGE-title-scroller-41]
    public void Layout_DroppedElements_CollapseSpaces()
    {
        var shaped = TitleFonts.Shaper(false).Shape("  A 😀 😀  B  ");
        var c = TitleStripLayout.Collapse(shaped);
        Assert.Equal("A B", string.Concat(c.Select(e => e.Text)));
    }

    [Fact] // [EDGE-title-scroller-8]
    public void Layout_MissingGlyphsDropped()
    {
        var shaped = TitleFonts.Shaper(false).Shape("A\u0001😀B");
        Assert.Equal("AB", string.Concat(shaped.Select(e => e.Text)));
    }

    [Fact] // [EDGE-title-scroller-43]
    public void Layout_AdvanceWidthsOnly_NoKerning()
    {
        var shaper = TitleFonts.Shaper(false);
        var f = TitleFonts.Fredoka;
        var l = TitleStripLayout.Lay(shaper.Shape("AV"), shaper.Ellipsis(), 4096, 90);
        Assert.Equal(f.Advance(f.Glyph('A')) * shaper.ScaleOf(f), l.Elements[1].X, 3);
    }

    // ---------------------------------------------------------------- render

    [Fact] // [AC-title-scroller-3][EDGE-title-scroller-7]
    public void Renderer_StripPeriodic_SeamContinuous()
    {
        // "Dancing Queen - ABBA" lays out as 4 copies, 1024 px apart: the coverage repeats exactly, copy to copy and
        // across the seam (the last copy's gap runs into the first copy).
        const string text = "Dancing Queen - ABBA";
        var shaper = TitleFonts.Shaper(false);
        var layout = TitleStripLayout.Lay(shaper.Shape(text), shaper.Ellipsis(), 4096, shaper.EmPixels);
        Assert.Equal(4, layout.Copies);
        var m = Strip(text);
        for (int x = 0; x < 4096; x++)
            for (int y = 0; y < 128; y++)
                Assert.Equal(A(m, x, y), A(m, (x + 1024) % 4096, y));
        // With 4 copies of 1024 px the colour repeats too, so the strip is periodic in RGB as well.
        for (int y = 0; y < 128; y++)
            Assert.Equal(Rgb(m, 4095, y), Rgb(m, 1023, y));
    }

    [Fact] // [AC-title-scroller-3][AC-title-scroller-11]
    public void PackedTexture_SeamContinuousAfterBc3()
    {
        var level = Strip("Waterloo - ABBA");
        var back = Bc3Decoder.Decode(Bc3Encoder.Encode(level), level.Width, level.Height);
        int Step(int x0, int x1, int y)
        {
            int a = (y * 4096 + x0) * 4, b = (y * 4096 + x1) * 4, d = 0;
            for (int c = 0; c < 4; c++) d = Math.Max(d, Math.Abs(back[a + c] - back[b + c]));
            return d;
        }
        for (int y = 0; y < 128; y++)
        {
            int largest = 0;
            for (int x = 0; x < 4095; x++) largest = Math.Max(largest, Step(x, x + 1, y));
            Assert.True(Step(4095, 0, y) <= largest + 8, $"row {y}: the wrap is no bigger a step than any inside the strip");
        }
    }

    [Fact] // [EDGE-title-scroller-7]
    public void Renderer_OverhangWraps()
    {
        var shaper = TitleFonts.Shaper(false);
        var e = shaper.Shape("W");
        var layout = new StripLayout([new LaidElement(e[0], 4096 - 20)], 1, 4096, 1, false);
        var rgba = TitleStripRenderer.Render(layout, Glyphs, Style with { GlowAlpha = 0 }, 98);
        int wrapped = 0;
        for (int y = 0; y < 128; y++) for (int x = 0; x < 30; x++) wrapped += rgba[(y * 4096 + x) * 4 + 3];
        Assert.True(wrapped > 0, "the W's right part is drawn at the strip's start");

        // The glow wraps too: a glyph ending exactly at the seam has its glow on the other side.
        var w = Glyphs.Bitmap(e[0].Glyphs[0], 1);
        var edge = new StripLayout([new LaidElement(e[0], 4096 - w.OffsetX - w.Width)], 1, 4096, 1, false);
        var glow = TitleStripRenderer.Render(edge, Glyphs, Style, 98);
        var none = TitleStripRenderer.Render(edge, Glyphs, Style with { GlowAlpha = 0 }, 98);
        int glowAtStart = 0;
        for (int y = 0; y < 128; y++)
            for (int x = 0; x < Style.GlowRadiusPx; x++)
                glowAtStart += glow[(y * 4096 + x) * 4 + 3] - none[(y * 4096 + x) * 4 + 3];
        Assert.True(glowAtStart > 0, "the glow crosses the seam");
    }

    [Fact] // [AC-title-scroller-11]
    public void Rainbow_ColumnHue_RepeatsEveryPeriod_PeriodDividesStrip()
    {
        Assert.Equal(0, Style.Width % Style.RainbowPeriodPx);
        Assert.Equal((255, 64, 64), ((int, int, int))Rainbow.ColumnRgb(Style, 0));
        for (int x = 0; x < 3072; x += 37) Assert.Equal(Rainbow.ColumnRgb(Style, x), Rainbow.ColumnRgb(Style, x + 1024));
        var (r, g, b) = Rainbow.ColumnRgb(Style, 341);   // a third of the way: green
        Assert.True(g == 255 && r < 128 && b < 128);
    }

    [Fact] // [AC-title-scroller-11]
    public void Renderer_HueDirectionPerColumn_IndependentOfText()
    {
        foreach (var text in new[] { "Dancing Queen - ABBA", "Waterloo" })
        {
            var m = Strip(text);
            for (int x = 0; x < 4096; x++)
            {
                var c = Rainbow.ColumnRgb(Style, x);
                for (int y = 0; y < 128; y++)
                {
                    int a = A(m, x, y);
                    if (a < 64) continue;
                    var (r, g, b) = Rgb(m, x, y);
                    int Back(int v) => (int)Math.Round(v * 255.0 / a);
                    Assert.InRange(Back(r) - c.R, -2, 2);
                    Assert.InRange(Back(g) - c.G, -2, 2);
                    Assert.InRange(Back(b) - c.B, -2, 2);
                }
            }
        }
    }

    [Fact] // [AC-title-scroller-11][EDGE-title-scroller-46]
    public void Renderer_RgbIsHueTimesAlpha_BlackWhereTransparent()
    {
        var m = Strip("Dancing Queen - ABBA");
        bool core = false;
        for (int y = 0; y < 128; y++)
            for (int x = 0; x < 4096; x++)
            {
                int a = A(m, x, y);
                var (r, g, b) = Rgb(m, x, y);
                var c = Rainbow.ColumnRgb(Style, x);
                if (a == 0) Assert.Equal((0, 0, 0), (r, g, b));
                Assert.True(r <= c.R * a / 255 + 1 && g <= c.G * a / 255 + 1 && b <= c.B * a / 255 + 1);
                if (a == 255) { Assert.Equal((c.R, c.G, c.B), ((byte)r, (byte)g, (byte)b)); core = true; }
            }
        Assert.True(core);
    }

    [Fact] // [AC-title-scroller-11][EDGE-title-scroller-44]
    public void Renderer_Alpha_StraightCoverage_TransparentBackgroundAndBands()
    {
        var m = Strip("Ég Őrült");
        for (int x = 0; x < 4096; x++)
            for (int y = 0; y < Style.BandPx; y++)
            {
                Assert.Equal(0, A(m, x, y));
                Assert.Equal(0, A(m, x, 127 - y));
            }
        Assert.Contains(Enumerable.Range(0, 4096), x => A(m, x, 90) == 255);
    }

    [DalamudFontFact] // [EDGE-title-scroller-44]
    public void Renderer_TallInkClippedToBand_BandsStayTransparent()
    {
        var m = Strip("龘䨻 Ǻ ÅÅÅ g̃j", noto: true);
        for (int x = 0; x < 4096; x++)
            for (int y = 0; y < Style.BandPx; y++) Assert.Equal((0, 0), (A(m, x, y), A(m, x, 127 - y)));
    }

    [Fact] // [EDGE-title-scroller-45]
    public void Renderer_TextPeriodNotHuePeriod_StripStillPeriodicInW()
    {
        var shaper = TitleFonts.Shaper(false);
        StripLayout Lay(string t) => TitleStripLayout.Lay(shaper.Shape(t), shaper.Ellipsis(), 4096, shaper.EmPixels);
        // A title whose copy period is not a whole number of hue periods (k = 3, say).
        string text = new[] { "Waterloo - ABBA", "Mamma Mia - ABBA", "Gimme! Gimme! Gimme! - ABBA", "Take a Chance on Me - ABBA" }
            .First(t => Lay(t).Copies % 4 != 0 && Lay(t).Copies > 1);
        var layout = Lay(text);
        var m = Strip(text);
        int p = (int)Math.Round(layout.Period);
        int same = 0, differ = 0;
        for (int x = 0; x + p < 4096; x++)
            for (int y = 0; y < 128; y++)
            {
                if (A(m, x, y) != 255 || A(m, x + p, y) != 255) continue;
                if (Rgb(m, x, y) == Rgb(m, x + p, y)) same++; else differ++;
            }
        Assert.True(differ > same, "each copy is coloured differently");
        // The hue is continuous across the wrap: column 4095 sits next to column 0.
        var (r0, g0, b0) = Rainbow.ColumnRgb(Style, 0);
        var (r1, g1, b1) = Rainbow.ColumnRgb(Style, 4095);
        Assert.True(Math.Abs(r0 - r1) + Math.Abs(g0 - g1) + Math.Abs(b0 - b1) <= 12);
    }

    [Fact] // [EDGE-title-scroller-46]
    public void Renderer_StraightRgbFill_True_RgbIsHueEverywhere()
    {
        var m = Strip("Waterloo", style: Style with { StraightRgbFill = true });
        for (int x = 0; x < 4096; x += 17)
            Assert.Equal(Rainbow.ColumnRgb(Style, x), ((byte, byte, byte))Rgb(m, x, 1));
    }

    [Fact] // [AC-title-scroller-11][EDGE-title-scroller-47]
    public void Renderer_Glow_SameHue_AlphaAtMostGlowAlpha()
    {
        var plain = Strip("Waterloo", style: Style with { GlowAlpha = 0 });
        var glow = Strip("Waterloo");
        int glowTexels = 0;
        for (int y = 0; y < 128; y++)
            for (int x = 0; x < 4096; x++)
                if (A(plain, x, y) == 0 && A(glow, x, y) > 0)
                {
                    glowTexels++;
                    Assert.True(A(glow, x, y) <= Style.GlowAlpha * 255 + 1);
                }
        Assert.True(glowTexels > 0);
    }

    [Fact] // [EDGE-title-scroller-47]
    public void Renderer_GlowAlphaZero_NoGlow()
    {
        var shaper = TitleFonts.Shaper(false);
        var layout = TitleStripLayout.Lay(shaper.Shape("Waterloo"), shaper.Ellipsis(), 4096, 90);
        var noGlow = TitleStripRenderer.Render(layout, Glyphs, Style with { GlowAlpha = 0 }, 98);
        var noRadius = TitleStripRenderer.Render(layout, Glyphs, Style with { GlowRadiusPx = 0 }, 98);
        Assert.Equal(noGlow, noRadius);
    }

    // ---------------------------------------------------------------- mips, BC3, ATEX

    private static MipLevel Random(int w, int h, int seed, bool premultiplied)
    {
        var rng = new System.Random(seed);
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            byte a = (byte)(rng.Next(4) == 0 ? 0 : rng.Next(256));
            for (int c = 0; c < 3; c++) rgba[i * 4 + c] = (byte)(premultiplied ? rng.Next(256) * a / 255 : rng.Next(256));
            rgba[i * 4 + 3] = a;
        }
        return new MipLevel(w, h, rgba);
    }

    [Fact] // [AC-title-scroller-4]
    public void MipChain_AveragesPremultiplied_NoUnpremultiply()
    {
        var chain = MipChain.Build(Random(16, 8, 1, true), 5, straightRgbFill: false);
        Assert.Equal(new[] { (16, 8), (8, 4), (4, 2), (2, 1), (1, 1) }, chain.Select(l => (l.Width, l.Height)));
        var (src, dst) = (chain[0], chain[1]);
        for (int c = 0; c < 4; c++)
        {
            int sum = src.Rgba[c] + src.Rgba[4 + c] + src.Rgba[16 * 4 + c] + src.Rgba[17 * 4 + c];
            Assert.Equal((sum + 2) / 4, dst.Rgba[c]);
        }
    }

    [Fact] // [AC-title-scroller-4]
    public void MipChain_StraightRgbFill_UnpremultipliedWithUnweightedFallback()
    {
        var top = new MipLevel(2, 2, [200, 0, 0, 255, 0, 200, 0, 0, 0, 0, 200, 0, 0, 0, 0, 0]);
        var l1 = MipChain.Build(top, 2, straightRgbFill: true)[1];
        Assert.Equal(new byte[] { 200, 0, 0, 64 }, l1.Rgba);   // only the opaque texel's colour counts
        var clear = new MipLevel(2, 2, [200, 0, 0, 0, 0, 200, 0, 0, 0, 0, 200, 0, 0, 0, 0, 0]);
        Assert.Equal(new byte[] { 50, 50, 50, 0 }, MipChain.Build(clear, 2, straightRgbFill: true)[1].Rgba);
    }

    [Fact] // [EDGE-title-scroller-46]
    public void MipChain_TransparentStaysBlack_ColourNeverExceedsAlpha()
    {
        var chain = MipChain.Build(Strip("Dancing Queen - ABBA"), TitleTextureFactory.MipCount, straightRgbFill: false);
        foreach (var l in chain)
            for (int i = 0; i < l.Width * l.Height; i++)
            {
                int a = l.Rgba[i * 4 + 3];
                for (int c = 0; c < 3; c++) Assert.True(l.Rgba[i * 4 + c] <= a + 1);
            }
    }

    [Fact] // [AC-title-scroller-4]
    public void Bc3_RoundTrip_WithinTolerance()
    {
        var level = Strip("Dancing Queen - ABBA");
        var back = Bc3Decoder.Decode(Bc3Encoder.Encode(level), level.Width, level.Height);
        long err = 0, alphaErr = 0;
        for (int i = 0; i < back.Length; i++)
        {
            int d = Math.Abs(back[i] - level.Rgba[i]);
            if (i % 4 == 3) alphaErr = Math.Max(alphaErr, d); else err += d;
        }
        Assert.True(alphaErr <= 20, $"alpha error {alphaErr}");
        Assert.True(err / (double)(back.Length * 3 / 4) < 4, $"mean colour error {err / (double)(back.Length * 3 / 4)}");
    }

    [Fact] // [EDGE-title-scroller-46]
    public void Bc3_TransparentBlocksDecodeBlack()
    {
        var level = Strip("Waterloo");
        var back = Bc3Decoder.Decode(Bc3Encoder.Encode(level), level.Width, level.Height);
        for (int by = 0; by < 32; by++)
            for (int bx = 0; bx < 1024; bx++)
            {
                bool clear = true;
                for (int i = 0; i < 16 && clear; i++) clear = A(level, bx * 4 + i % 4, by * 4 + i / 4) == 0;
                if (!clear) continue;
                for (int i = 0; i < 16; i++)
                {
                    int o = ((by * 4 + i / 4) * 4096 + bx * 4 + i % 4) * 4;
                    Assert.True(back[o] <= 8 && back[o + 1] <= 8 && back[o + 2] <= 8 && back[o + 3] == 0);
                }
            }
    }

    [Fact] // [AC-title-scroller-4][AC-title-scroller-11]
    public void PackedTexture_RainbowAndSeamSurviveBc3_KeepsGradedAlpha()
    {
        var level = Strip("Dancing Queen - ABBA");
        var back = Bc3Decoder.Decode(Bc3Encoder.Encode(level), level.Width, level.Height);
        var graded = new HashSet<int>();
        for (int i = 0; i < level.Width * level.Height; i++)
        {
            int a = back[i * 4 + 3];
            if (a is > 0 and < 255) graded.Add(a);
            if (a < 200) continue;
            var c = Rainbow.ColumnRgb(Style, i % 4096);
            double dot = back[i * 4] * c.R + back[i * 4 + 1] * c.G + back[i * 4 + 2] * c.B;
            double n1 = Math.Sqrt(back[i * 4] * back[i * 4] + back[i * 4 + 1] * back[i * 4 + 1] + back[i * 4 + 2] * back[i * 4 + 2]);
            double n2 = Math.Sqrt(c.R * c.R + c.G * c.G + c.B * c.B);
            Assert.True(dot / (n1 * n2) > 0.97, $"hue kept at x {i % 4096}");
        }
        Assert.True(graded.Count > 20, "graded alpha survives");
    }

    [Fact] // [AC-title-scroller-4]
    public void AtexWriter_Header()
    {
        var atex = TitleTextureFactory.Draw("Waterloo", TitleFonts.Shaper(false), Glyphs, Style)!;
        Assert.Equal(0x00800000u, BinaryPrimitives.ReadUInt32LittleEndian(atex));
        Assert.Equal(0x3431u, BinaryPrimitives.ReadUInt32LittleEndian(atex.AsSpan(4)));
        Assert.Equal((4096, 128, 1), (BinaryPrimitives.ReadUInt16LittleEndian(atex.AsSpan(8)), BinaryPrimitives.ReadUInt16LittleEndian(atex.AsSpan(10)),
                                      BinaryPrimitives.ReadUInt16LittleEndian(atex.AsSpan(12))));
        Assert.Equal((11, 0), ((int)atex[14], (int)atex[15]));
        Assert.Equal(new uint[] { 0, 1, 2 }, Enumerable.Range(0, 3).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(atex.AsSpan(16 + 4 * i))));
    }

    [Fact] // [AC-title-scroller-4]
    public void AtexWriter_Offsets_PassPenumbraCountMipLevelsPort_Total699456()
    {
        var atex = TitleTextureFactory.Draw("Waterloo", TitleFonts.Shaper(false), Glyphs, Style)!;
        Assert.Equal(699_456, atex.Length);
        // Penumbra's TexFileParser.CountMipLevels: a level counts while its offset and size stay inside the file.
        int w = 4096, h = 128, levels = 0;
        uint expected = 80;
        for (int i = 0; i < 13; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(atex.AsSpan(28 + 4 * i));
            if (i >= 11) { Assert.Equal(0u, offset); continue; }
            Assert.Equal(expected, offset);
            int size = Math.Max(4, w) * Math.Max(4, h);
            Assert.True(offset + size <= atex.Length);
            levels++;
            expected += (uint)size;
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        Assert.Equal(11, levels);
        Assert.Equal((uint)atex.Length, expected);
    }

    // ---------------------------------------------------------------- constants and the factory

    [Fact] // [AC-title-scroller-11]
    public void Constants_RainbowGlowBandPinned_SingleSource()
    {
        Assert.Equal((1024, 0.75f, 1.0f, 0.0f, 3, 0.3f, 4, false),
                     (Style.RainbowPeriodPx, Style.RainbowSaturation, Style.RainbowValue, Style.RainbowPhase, Style.GlowRadiusPx, Style.GlowAlpha,
                      Style.BandPx, Style.StraightRgbFill));
        foreach (var f in Directory.GetFiles(Path.Combine(PlayEmoteTests.SourceRoot(), "TitleVfx"), "*.cs"))
        {
            string src = File.ReadAllText(f);
            Assert.DoesNotContain("0.75f", src);
            Assert.DoesNotContain("1024f", src);
        }
    }

    [Fact] // [EDGE-title-scroller-48]
    public void Constants_RainbowValuesValid()
    {
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "TitleVfx", "title-vfx.json"))).RootElement;
        Assert.Equal(0, Style.Width % Style.RainbowPeriodPx);
        Assert.InRange(Style.RainbowSaturation, 0.0001f, 1);
        Assert.InRange(Style.RainbowValue, 0.0001f, 1);
        Assert.True(Style.RainbowPhase is >= 0 and < 1);
        Assert.True(2 * (Style.BandPx + Style.GlowRadiusPx) < Style.Height);
        Assert.True(root.GetProperty("straightRgbFill").ValueKind is JsonValueKind.True or JsonValueKind.False);
    }

    [Fact] // [EDGE-title-scroller-4][EDGE-title-scroller-30][EDGE-title-scroller-49]
    public void FontLoader_FredokaUnreadable_NoFont()
    {
        using var loader = new FontLoader(() => [1, 2, 3], () => Task.FromResult<Stream>(new MemoryStream()), new FakeLog());
        var factory = new TitleTextureFactory(loader, new FakeLog());
        Assert.Equal(TitleTextureStatus.Empty, factory.Build("").Status);
        var first = factory.Build("Waterloo").Status;
        Assert.True(first is TitleTextureStatus.NotReady or TitleTextureStatus.NoFont);
        SpinWait.SpinUntil(() => loader.State != FontState.Loading, 5000);
        Assert.Equal(TitleTextureStatus.NoFont, factory.Build("Waterloo").Status);
    }

    [Fact] // [EDGE-title-scroller-30]
    public void StbGlyphSource_LruEvictsOldest()
    {
        var source = new StbGlyphSource(capacity: 3);
        var f = TitleFonts.Fredoka;
        PlacedGlyph G(char c) => new(f, f.Glyph(c), 0.05f, 0, 0);
        var a = source.Bitmap(G('A'), 1);
        source.Bitmap(G('B'), 1);
        source.Bitmap(G('C'), 1);
        Assert.Same(a, source.Bitmap(G('A'), 1));   // a hit refreshes A
        source.Bitmap(G('D'), 1);                    // evicts B, the oldest
        Assert.Equal(3, source.Count);
        Assert.Same(a, source.Bitmap(G('A'), 1));
    }

    /// <summary>Asks until the worker has drawn it.</summary>
    internal static TitleTexture Drawn(TitleTextureFactory factory, string text)
    {
        var tex = factory.Build(text);
        SpinWait.SpinUntil(() => (tex = factory.Build(text)).Status != TitleTextureStatus.Drawing, 20000);
        return tex;
    }

    private static FontLoader Loader(FakeLog log, Func<Task<Stream>> noto) =>
        new(() => TitleVfxTuning.ReadResource(FontLoader.FredokaResource), noto, log);

    [Fact] // [EDGE-title-scroller-21][EDGE-title-scroller-49]
    public void FontLoader_NotoFails_NoFont_FaceNamedInWarning()
    {
        var log = new FakeLog();
        using var throws = Loader(log, () => throw new IOException(@"C:\secret\path missing"));
        throws.Start();
        Assert.True(SpinWait.SpinUntil(() => throws.State != FontState.Loading, 5000));
        Assert.Equal(FontState.NoFont, throws.State);
        var warning = Assert.Single(log.Lines, l => l.Level == "Warning");
        Assert.Contains("Noto Sans CJK", warning.Text);
        Assert.DoesNotContain(@"C:\secret", warning.Text);

        using var garbage = Loader(log, () => Task.FromResult<Stream>(new MemoryStream([1, 2, 3, 4])));
        garbage.Start();
        Assert.True(SpinWait.SpinUntil(() => garbage.State != FontState.Loading, 5000));
        Assert.Equal(FontState.NoFont, garbage.State);
    }

    [Fact] // [EDGE-title-scroller-21]
    public void FontLoader_ReleaseThenStart_ReloadsAfterNoFont()
    {
        bool broken = true;
        var log = new FakeLog();
        using var loader = Loader(log, () => broken ? throw new IOException("gone") : Task.FromResult<Stream>(new MemoryStream(TitleVfxTuning.ReadResource(FontLoader.FredokaResource))));
        using var factory = new TitleTextureFactory(loader, log);
        factory.Preload();
        Assert.True(SpinWait.SpinUntil(() => loader.State != FontState.Loading, 5000));
        Assert.Equal(TitleTextureStatus.NoFont, factory.Build("Waterloo").Status);
        broken = false;
        factory.Release();
        Assert.Equal(FontState.NotStarted, loader.State);
        factory.Preload();
        Assert.True(SpinWait.SpinUntil(() => loader.State != FontState.Loading, 5000));
        Assert.Equal(FontState.Ready, loader.State);   // (Fredoka stands in for Noto here)
        Assert.Equal(TitleTextureStatus.Ready, Drawn(factory, "Waterloo").Status);
    }

    [Fact] // [EDGE-title-scroller-4]
    public void Factory_AllDropped_Empty()
    {
        var log = new FakeLog();
        using var loader = Loader(log, () => Task.FromResult<Stream>(new MemoryStream(TitleVfxTuning.ReadResource(FontLoader.FredokaResource))));
        using var factory = new TitleTextureFactory(loader, log);
        factory.Preload();
        Assert.True(SpinWait.SpinUntil(() => loader.State == FontState.Ready, 5000));
        Assert.Equal(TitleTextureStatus.Empty, Drawn(factory, "😀 🇯🇵").Status);
        Assert.Equal(TitleTextureStatus.Ready, Drawn(factory, "😀 A").Status);
    }
}

/// <summary>
/// The build-time ceiling is about one build's own cost, so it is measured on its own: this collection runs after the
/// parallel ones, not while the rest of the suite competes for the CPU.
/// </summary>
[CollectionDefinition(nameof(TitleStripBuildTimingTests), DisableParallelization = true)]
public sealed class TitleStripBuildTimingCollection { }

[Collection(nameof(TitleStripBuildTimingTests))]
public class TitleStripBuildTimingTests
{
    [DalamudFontFact] // [EDGE-title-scroller-30]
    [Trait("Speed", "Slow")]
    public void FactoryBuild_LongCjkTitle_UnderCeiling()
    {
        var log = new FakeLog();
        using var loader = new FontLoader(() => TitleVfxTuning.ReadResource(FontLoader.FredokaResource),
                                          () => Task.FromResult<Stream>(File.OpenRead(TitleFonts.NotoPath!)), log);
        using var factory = new TitleTextureFactory(loader, log);
        factory.Preload();
        Assert.True(SpinWait.SpinUntil(() => loader.State == FontState.Ready, 10000));
        TitleStripTests.Drawn(factory, "warm-up");
        string title = string.Concat(Enumerable.Repeat("夜に駆ける 한국어 漢字 ", 12)) + "- Artist";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var tex = TitleStripTests.Drawn(factory, title);
        watch.Stop();
        Assert.Equal(TitleTextureStatus.Ready, tex.Status);
        Assert.Equal(699_456, tex.Atex!.Length);
        Assert.True(watch.ElapsedMilliseconds < 150, $"{watch.ElapsedMilliseconds} ms");
    }
}
