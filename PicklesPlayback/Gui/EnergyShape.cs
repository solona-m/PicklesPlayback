using System;
using System.Collections.Generic;
using System.Numerics;

namespace PicklesPlayback.Gui;

/// <summary>Where the queue's energy line goes: one point per song, in queue order. Pure maths, no drawing.</summary>
internal sealed record EnergyShapeLayout(IReadOnlyList<IReadOnlyList<Vector2>> Runs, IReadOnlyList<Vector2> Dots, float? MarkerX)
{
    public static readonly EnergyShapeLayout Hidden = new(Array.Empty<IReadOnlyList<Vector2>>(), Array.Empty<Vector2>(), null);
    public bool IsHidden => Runs.Count == 0 && Dots.Count == 0;
}

internal static class EnergyShape
{
    /// <summary>Dots are drawn only while songs are at least this far apart.</summary>
    public const float MinDotSpacing = 6f;

    /// <summary>Worth drawing once at least two songs have an energy.</summary>
    public static bool Visible(IReadOnlyList<int?> energies)
    {
        int known = 0;
        foreach (var e in energies) if (e is >= 1 and <= 10 && ++known >= 2) return true;
        return false;
    }

    public static float XOf(int index, int count, float left, float width, float pad) =>
        count <= 1 ? left + width / 2 : left + pad + index * (width - 2 * pad) / (count - 1);

    /// <summary>Energy 1 sits at the bottom, 10 at the top.</summary>
    public static float YOf(int energy, float top, float height, float pad) =>
        top + pad + (10 - Math.Clamp(energy, 1, 10)) * (height - 2 * pad) / 9f;

    /// <summary>
    /// Runs of consecutive known songs become lines; an unknown song leaves a gap. <paramref name="current"/> is the
    /// playing song's index, or -1 when idle (no marker then).
    /// </summary>
    public static EnergyShapeLayout Layout(IReadOnlyList<int?> energies, int current, Vector2 origin, float width, float height, float pad = 3f)
    {
        if (!Visible(energies) || !float.IsFinite(width) || !float.IsFinite(height) || width <= 2 * pad || height <= 2 * pad)
            return EnergyShapeLayout.Hidden;
        int n = energies.Count;
        var runs = new List<IReadOnlyList<Vector2>>();
        var dots = new List<Vector2>();
        List<Vector2>? run = null;
        bool showDots = n <= 1 || (width - 2 * pad) / (n - 1) >= MinDotSpacing;
        for (int i = 0; i < n; i++)
        {
            if (energies[i] is not { } e || e is < 1 or > 10) { run = null; continue; }
            var pt = new Vector2(XOf(i, n, origin.X, width, pad), YOf(e, origin.Y, height, pad));
            if (run == null) runs.Add(run = new List<Vector2>());
            run.Add(pt);
            if (showDots) dots.Add(pt);
        }
        // A lone known song draws no line, so it always keeps its dot.
        if (!showDots) foreach (var r in runs) if (r.Count == 1) dots.Add(r[0]);
        float? marker = current >= 0 && current < n ? XOf(current, n, origin.X, width, pad) : null;
        return new EnergyShapeLayout(runs, dots, marker);
    }
}
