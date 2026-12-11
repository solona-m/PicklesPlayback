using System;
using PicklesPlayback.Audio;

namespace PicklesPlayback.Gui;

/// <summary>The strip's columns, left to right: peak and RMS, 0–1 after display scaling. Columns past the audio's end are absent.</summary>
internal sealed record WaveformColumns(float[] Peak, float[] Rms)
{
    public static readonly WaveformColumns Empty = new(Array.Empty<float>(), Array.Empty<float>());
    public int Count => Peak.Length;
}

/// <summary>Where the waveform strip goes. Pure maths, no drawing.</summary>
internal static class WaveformShape
{
    /// <summary>One column every this many pixels.</summary>
    public const float Pitch = 2f;

    /// <summary>The display scale's floor (of 255): a near-silent song isn't blown up to full height.</summary>
    public const int ScaleFloor = 64;

    /// <summary>
    /// The columns for a bar of <paramref name="columns"/> columns showing <paramref name="barLength"/>, mapped by time:
    /// column j covers [j·L/c, (j+1)·L/c) and draws the max of the buckets that span covers (at least the bucket at its
    /// start), scaled by the song's own max peak. Columns starting at or past the envelope's end are not drawn.
    /// </summary>
    public static WaveformColumns Columns(WaveformEnvelope env, TimeSpan barLength, int columns)
    {
        double e = env.LengthSeconds, l = barLength.TotalSeconds;
        int n = env.Buckets;
        if (columns <= 0 || n <= 0 || !double.IsFinite(e) || !double.IsFinite(l) || e <= 0 || l <= 0) return WaveformColumns.Empty;
        float scale = Math.Max(env.MaxPeak, (byte)ScaleFloor);
        var peak = new float[columns];
        var rms = new float[columns];
        int drawn = 0;
        for (int j = 0; j < columns; j++)
        {
            double t0 = j * l / columns, t1 = (j + 1) * l / columns;
            if (t0 >= e) break;
            int a = (int)Math.Min(Math.Floor(t0 / e * n), n - 1);
            int b = (int)Math.Min(Math.Max(a, Math.Ceiling(Math.Min(t1 / e, 1.0) * n) - 1), n - 1);
            int maxPeak = 0, maxRms = 0;
            for (int i = a; i <= b; i++)
            {
                maxPeak = Math.Max(maxPeak, env.Peak[i]);
                maxRms = Math.Max(maxRms, env.Rms[i]);
            }
            peak[j] = Math.Clamp(maxPeak / scale, 0f, 1f);
            rms[j] = Math.Clamp(maxRms / scale, 0f, 1f);
            drawn++;
        }
        return drawn == columns ? new WaveformColumns(peak, rms) : new WaveformColumns(peak[..drawn], rms[..drawn]);
    }

    /// <summary>Whether a column is drawn as played: its centre is at or left of the playhead.</summary>
    public static bool Played(int column, float width, float progress) =>
        column * Pitch + Pitch / 2 <= width * Math.Clamp(progress, 0f, 1f);

    /// <summary>The seek button's height: the bar and the gaps above and below it, plus the strip and its gap when shown.</summary>
    public static float HitHeight(float barHeight, float pad, float stripHeight) =>
        barHeight + 2 * pad + (stripHeight > 0 ? stripHeight + pad : 0);
}
