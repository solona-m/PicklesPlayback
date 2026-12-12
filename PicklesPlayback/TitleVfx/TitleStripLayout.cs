using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.TitleVfx;

/// <summary>Where each element goes in the strip: <see cref="X"/> in pixels before the horizontal squeeze.</summary>
internal readonly record struct LaidElement(ShapedElement Element, float X);

/// <summary>The title laid out across the strip: <see cref="Copies"/> copies one <see cref="Period"/> apart, each made
/// of <see cref="Elements"/>, drawn at <see cref="ScaleX"/> horizontally.</summary>
internal sealed record StripLayout(IReadOnlyList<LaidElement> Elements, int Copies, float Period, float ScaleX, bool Cut)
{
    public static readonly StripLayout Nothing = new([], 0, 0, 1, false);
}

/// <summary>
/// Lays a shaped title out as a strip that repeats seamlessly: title, gap, title. Advance widths only (no kerning).
/// Spaces are collapsed and trimmed. A short title is repeated k times with k·period = width (one more copy when the gap
/// would be over twice the minimum and the extra copy still leaves half of it); a long one is squeezed down to
/// <see cref="MinSqueeze"/>, then cut on an element boundary with "…".
/// </summary>
internal static class TitleStripLayout
{
    public const float MinSqueeze = 0.7f;

    public static StripLayout Lay(IReadOnlyList<ShapedElement> shaped, ShapedElement ellipsis, int width, float minGap)
    {
        var elements = Collapse(shaped);
        if (elements.Count == 0) return StripLayout.Nothing;
        float text = elements.Sum(e => e.Advance);
        if (text <= 0) return StripLayout.Nothing;

        if (text + minGap <= width)
        {
            int k = (int)Math.Floor(width / (text + minGap));
            if (width / (float)k - text > 2 * minGap && width / (float)(k + 1) - text >= minGap / 2) k++;
            return new StripLayout(Place(elements), k, width / (float)k, 1, false);
        }

        float squeeze = (width - minGap) / text;
        if (squeeze >= MinSqueeze) return new StripLayout(Place(elements), 1, width, squeeze, false);

        // Cut: keep whole elements while they and the ellipsis fit at the smallest squeeze.
        float room = (width - minGap) / MinSqueeze - ellipsis.Advance;
        var kept = new List<ShapedElement>();
        float used = 0;
        foreach (var e in elements)
        {
            if (used + e.Advance > room) break;
            kept.Add(e);
            used += e.Advance;
        }
        while (kept.Count > 0 && kept[^1].IsSpace) kept.RemoveAt(kept.Count - 1);
        kept.Add(ellipsis);
        return new StripLayout(Place(kept), 1, width, MinSqueeze, true);
    }

    /// <summary>No leading, trailing or doubled spaces (dropped elements can leave them).</summary>
    internal static List<ShapedElement> Collapse(IReadOnlyList<ShapedElement> shaped)
    {
        var list = new List<ShapedElement>();
        foreach (var e in shaped)
        {
            if (e.IsSpace && (list.Count == 0 || list[^1].IsSpace)) continue;
            list.Add(e);
        }
        while (list.Count > 0 && list[^1].IsSpace) list.RemoveAt(list.Count - 1);
        return list;
    }

    private static List<LaidElement> Place(List<ShapedElement> elements)
    {
        var laid = new List<LaidElement>(elements.Count);
        float x = 0;
        foreach (var e in elements)
        {
            laid.Add(new LaidElement(e, x));
            x += e.Advance;
        }
        return laid;
    }
}
