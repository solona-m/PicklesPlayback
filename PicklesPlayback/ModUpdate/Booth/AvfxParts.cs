using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.ModUpdate.Booth;

/// <summary>The parts of a particle the booth pictures depend on: its model's vertices and its UV set.</summary>
public static class AvfxParts
{
    public const int VertexBytes = 36;
    private const int UvOffset = 20;
    private const double HalfWidth = 0.153, Bottom = 0.05, Top = 0.122, Depth = -0.108, Tolerance = 0.003;

    /// <summary>A flat list of chunks (a model's, or a UV set's top level), or null when it isn't one.</summary>
    public static List<(string Name, byte[] Data)>? Flat(byte[] data)
    {
        var list = new List<(string, byte[])>();
        int o = 0;
        while (data.Length - o >= 8)
        {
            int size = BitConverter.ToInt32(data, o + 4), body = o + 8;
            if (size < 0 || size > data.Length - body || list.Count >= AvfxTree.MaxChunks) return null;
            int padded = (size + 3) & ~3;
            if (padded > data.Length - body) return null;
            list.Add((AvfxTree.NameOf(data.AsSpan(o, 4)), data[body..(body + size)]));
            o = body + padded;
        }
        return o == data.Length ? list : null;
    }

    /// <summary>Where the model's one vertex block starts, and its bytes; null when the model isn't a plain one.</summary>
    private static (int Start, int Length)? Vertices(byte[] model)
    {
        if (Flat(model) is not { } chunks || chunks.Count(c => c.Name == "VDrw") != 1 || chunks.Count(c => c.Name == "VIdx") != 1) return null;
        int o = 0;
        foreach (var (name, data) in chunks)
        {
            if (name == "VDrw") return data.Length > 0 && data.Length % VertexBytes == 0 ? (o + 8, data.Length) : null;
            o += 8 + ((data.Length + 3) & ~3);
        }
        return null;
    }

    private static double Half(byte[] b, int at) => (double)BitConverter.ToHalf(b, at);

    /// <summary>The model's UV range in one of its four UV pairs, or null when there is none to speak of.</summary>
    public static (double U0, double U1, double V0, double V1)? UvBounds(byte[] model, int pair)
    {
        if (pair is < 0 or > 3 || Vertices(model) is not { } v) return null;
        double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
        for (int o = v.Start; o < v.Start + v.Length; o += VertexBytes)
        {
            double u = Half(model, o + UvOffset + pair * 4), t = Half(model, o + UvOffset + pair * 4 + 2);
            if (!double.IsFinite(u) || !double.IsFinite(t)) return null;
            (u0, u1, v0, v1) = (Math.Min(u0, u), Math.Max(u1, u), Math.Min(v0, t), Math.Max(v1, t));
        }
        return u1 - u0 < 1e-6 || v1 - v0 < 1e-6 ? null : (u0, u1, v0, v1);
    }

    /// <summary>The quad Pickles draws the animated feed over the laptop screen with (the editor's AvfxLaptopFeed.IsLaptopQuad).</summary>
    public static bool IsLaptopQuad(byte[] model)
    {
        if (Vertices(model) is not { } v || v.Length != 4 * VertexBytes) return false;
        var p = Enumerable.Range(0, 4).Select(i => v.Start + i * VertexBytes)
                          .Select(o => (X: Half(model, o), Y: Half(model, o + 2), Z: Half(model, o + 4))).ToList();
        static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance;
        return Near(p.Min(q => q.X), -HalfWidth) && Near(p.Max(q => q.X), HalfWidth)
            && Near(p.Min(q => q.Y), Bottom) && Near(p.Max(q => q.Y), Top) && p.All(q => Near(q.Z, Depth));
    }

    /// <summary>True when the models differ in nothing but their vertices' x, y and z.</summary>
    public static bool OnlyMoved(byte[] before, byte[] after)
    {
        if (before.Length != after.Length || Vertices(before) is not { } v || Vertices(after) != v) return false;
        for (int i = 0; i < before.Length; i++)
            if (before[i] != after[i] && (i < v.Start || i >= v.Start + v.Length || (i - v.Start) % VertexBytes >= 6)) return false;
        return true;
    }

    /// <summary>True when both are plain UV sets that differ in nothing but their Scl and Scr curves.</summary>
    public static bool OnlyRescaled(byte[] before, byte[] after)
    {
        static List<(string Name, byte[] Data)>? Rest(byte[] set) => Flat(set)?.Where(c => c.Name is not ("Scl" or "Scr")).ToList();
        return Rest(before) is { } a && Rest(after) is { } b && a.Count == b.Count
               && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Data.AsSpan().SequenceEqual(p.Second.Data))
               && a.FirstOrDefault(c => c.Name == "CUvT").Data is { Length: >= 4 } kind && BitConverter.ToInt32(kind, 0) == 0;
    }
}
