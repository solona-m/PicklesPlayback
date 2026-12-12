using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PicklesPlayback.TitleVfx;

/// <summary>One glyph of an element: drawn at (<see cref="Dx"/>, <see cref="Dy"/>) pixels from the element's pen
/// position on the baseline (y down), at <see cref="Scale"/> pixels per font unit of <see cref="Face"/>.</summary>
internal readonly record struct PlacedGlyph(IShapingFace Face, int Glyph, float Scale, float Dx, float Dy);

/// <summary>A drawable text element (an extended grapheme cluster): its advance in pixels and its glyphs.</summary>
internal sealed record ShapedElement(string Text, float Advance, IReadOnlyList<PlacedGlyph> Glyphs, bool IsSpace);

/// <summary>
/// Turns a title into drawable elements (docs/design/title-scroller.md, "The text"). Per element, in order: Fredoka if it
/// has every visible code point of the NFC form; Noto if it has them; the NFD form from one face (Fredoka first); the
/// base letter alone when only its nonspacing marks are missing; otherwise the element is dropped whole (emoji, flags,
/// keycaps). Joiners and variation selectors are never drawn. Combining marks are placed over their base by their ink
/// boxes (no GPOS), only on Latin, Greek and Cyrillic bases; elsewhere the base is drawn alone. No kerning.
/// </summary>
internal sealed class GlyphShaper
{
    private const int Ogonek = 0x0328;

    private readonly IShapingFace fredoka;
    private readonly IShapingFace? noto;
    private readonly float fredokaScale;
    private readonly float notoScale;
    private readonly float lineTopPx;   // the line box's top above the baseline, in pixels

    /// <param name="fredokaScale">Pixels per Fredoka font unit. Noto is scaled so its 'H' top matches Fredoka's.</param>
    public GlyphShaper(IShapingFace fredoka, IShapingFace? noto, float fredokaScale)
    {
        this.fredoka = fredoka;
        this.noto = noto;
        this.fredokaScale = fredokaScale;
        lineTopPx = fredoka.FontBox.Y1 * fredokaScale;
        if (noto != null)
        {
            int fh = fredoka.Box(fredoka.Glyph('H')).Y1, nh = noto.Box(noto.Glyph('H')).Y1;
            notoScale = fh > 0 && nh > 0 ? fredokaScale * fh / nh : fredokaScale;
        }
    }

    public IShapingFace Fredoka => fredoka;

    /// <summary>Fredoka's em in pixels at the shaping scale.</summary>
    public float EmPixels => fredokaScale / fredoka.ScaleForEm(1);

    public float ScaleOf(IShapingFace face) => ReferenceEquals(face, fredoka) ? fredokaScale : notoScale;

    /// <summary>"…" from Fredoka (three dots if it ever lacks U+2026).</summary>
    public ShapedElement Ellipsis()
    {
        var e = Element("…", [0x2026], fredoka);
        return e ?? Element("...", [.. "...".Select(c => (int)c)], fredoka)!;
    }

    public List<ShapedElement> Shape(string text)
    {
        var list = new List<ShapedElement>();
        string nfc = WithoutLoneSurrogates(text).Normalize(NormalizationForm.FormC);
        var e = StringInfo.GetTextElementEnumerator(nfc);
        bool dropped = false;
        while (e.MoveNext())
            if (ShapeElement(e.GetTextElement()) is { } shaped) list.Add(shaped);
            else dropped = true;
        if (dropped) TrimSeparators(list);
        ReverseRightToLeftRuns(list);
        return list;
    }

    private static string WithoutLoneSurrogates(string s)
    {
        var b = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { b.Append(s, i, 2); i++; }
            else if (!char.IsSurrogate(s[i])) b.Append(s[i]);
        }
        return b.Length == s.Length ? s : b.ToString();
    }

    /// <summary>A part left out whole (an Arabic title, say) doesn't leave its " - " behind at either end.</summary>
    private static void TrimSeparators(List<ShapedElement> list)
    {
        static bool Sep(ShapedElement x) => x.IsSpace || x.Text is "-" or "\u2013" or "\u2014" or "|" or "/" or "\u00B7";
        while (list.Count > 0 && Sep(list[0])) list.RemoveAt(0);
        while (list.Count > 0 && Sep(list[^1])) list.RemoveAt(list.Count - 1);
    }

    /// <summary>
    /// A run of Hebrew (with the spaces inside it) is drawn in reading order, right to left: a strip is drawn left to
    /// right, so the run is reversed. No full bidi: digits and punctuation inside a run keep their place in it.
    /// </summary>
    internal static void ReverseRightToLeftRuns(List<ShapedElement> list)
    {
        static bool Rtl(ShapedElement x) => x.Text.Length > 0 && char.ConvertToUtf32(x.Text, 0) is (>= 0x0590 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF);
        int i = 0;
        while (i < list.Count)
        {
            if (!Rtl(list[i])) { i++; continue; }
            int end = i;   // the last RTL element of the run; spaces between RTL elements belong to it
            for (int j = i + 1; j < list.Count && (Rtl(list[j]) || list[j].IsSpace); j++)
                if (Rtl(list[j])) end = j;
            list.Reverse(i, end - i + 1);
            i = end + 1;
        }
    }

    internal ShapedElement? ShapeElement(string element)
    {
        var visible = Visible(element);
        if (visible.Count == 0) return null;
        if (visible.All(cp => Rune.IsWhiteSpace(new Rune(cp))))
            return Element(" ", [' '], fredoka) is { } space ? space with { IsSpace = true } : null;

        var nfd = Visible(element.Normalize(NormalizationForm.FormD));
        return Element(element, visible, fredoka)
               ?? (noto == null ? null : Element(element, visible, noto))
               ?? Element(element, nfd, fredoka)
               ?? (noto == null ? null : Element(element, nfd, noto))
               ?? BaseAlone(element, nfd);
    }

    /// <summary>Step 4: the NFD base drawn alone when only nonspacing marks are missing (ș → s).</summary>
    private ShapedElement? BaseAlone(string element, List<int> nfd)
    {
        if (nfd.Count == 0 || IsMark(nfd[0])) return null;
        var face = fredoka.Glyph(nfd[0]) != 0 ? fredoka : noto != null && noto.Glyph(nfd[0]) != 0 ? noto : null;
        if (face == null) return null;
        foreach (int cp in nfd.Skip(1))
        {
            if (!IsMark(cp)) return null;   // a sequence (❤️‍🔥, a skin tone): not one letter with accents
            if (face.Glyph(cp) == 0 && Rune.GetUnicodeCategory(new Rune(cp)) == UnicodeCategory.EnclosingMark)
                return null;   // an undrawable enclosing mark (a keycap) is the point of the element
        }
        return Element(element, [nfd[0]], face);
    }

    /// <summary>The element's code points from one face, or null if the face lacks any of them.</summary>
    private ShapedElement? Element(string text, IReadOnlyList<int> cps, IShapingFace face)
    {
        if (cps.Count == 0 || IsMark(cps[0])) return null;
        foreach (int cp in cps)
            if (face.Glyph(cp) == 0) return null;

        float s = ScaleOf(face);
        var glyphs = new List<PlacedGlyph>(cps.Count);
        float pen = 0;
        int baseGlyph = 0, baseCp = 0;
        float basePen = 0;
        foreach (int cp in cps)
        {
            int g = face.Glyph(cp);
            if (!IsMark(cp))
            {
                glyphs.Add(new PlacedGlyph(face, g, s, pen, 0));
                baseGlyph = g;
                baseCp = cp;
                basePen = pen;
                pen += face.Advance(g) * s;
            }
            else if (MarksPlaceable(baseCp))
            {
                glyphs.Add(PlaceMark(face, s, baseGlyph, basePen, cp, g));
            }
            // A mark on another script's base (kana + U+309A left uncomposed): the base is drawn alone.
        }
        return new ShapedElement(text, pen, glyphs, false);
    }

    /// <summary>Centres the mark's ink over the base's ink (the ogonek right-aligned), and lifts a mark above the
    /// x-height by how far the base rises above it, capped so the mark stays inside the line box.</summary>
    private PlacedGlyph PlaceMark(IShapingFace face, float s, int baseGlyph, float basePen, int cp, int g)
    {
        InkBox b = face.Box(baseGlyph), m = face.Box(g);
        if (b.IsEmpty || m.IsEmpty) return new PlacedGlyph(face, g, s, basePen, 0);
        float dxUnits = cp == Ogonek ? b.X1 - m.X1 : (b.X0 + b.X1) / 2f - (m.X0 + m.X1) / 2f;
        float lift = 0;
        int xHeight = face.Box(face.Glyph('x')).Y1;
        if (xHeight > 0 && m.Y0 >= xHeight / 2f)
        {
            lift = Math.Max(0, b.Y1 - xHeight);
            float room = lineTopPx / s - m.Y1;   // font units left above the mark's ink inside the line box
            lift = Math.Clamp(lift, 0, Math.Max(0, room));
        }
        return new PlacedGlyph(face, g, s, basePen + dxUnits * s, -lift * s);
    }

    private static List<int> Visible(string s)
    {
        var list = new List<int>();
        foreach (var r in s.EnumerateRunes())
            if (!IsInvisibleJoiner(r.Value)) list.Add(r.Value);
        return list;
    }

    internal static bool IsInvisibleJoiner(int cp) =>
        cp is 0x200C or 0x200D or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    internal static bool IsMark(int cp) =>
        Rune.GetUnicodeCategory(new Rune(cp)) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark;

    /// <summary>Latin (with IPA), Greek and Cyrillic bases get marks placed; others are drawn alone.</summary>
    internal static bool MarksPlaceable(int cp) =>
        cp is (>= 0x0020 and <= 0x02AF) or (>= 0x1E00 and <= 0x1EFF) or (>= 0x2C60 and <= 0x2C7F) or (>= 0xA720 and <= 0xA7FF)
            or (>= 0x0370 and <= 0x03FF) or (>= 0x1F00 and <= 0x1FFF)
            or (>= 0x0400 and <= 0x052F) or (>= 0x1C80 and <= 0x1C8F) or (>= 0x2DE0 and <= 0x2DFF) or (>= 0xA640 and <= 0xA69F);
}
