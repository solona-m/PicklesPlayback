using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.ModUpdate.Wings;
using Block = PicklesPlayback.Library.HavokTagfile.Block;

namespace PicklesPlayback.Library;

internal enum MoveOutcome { Moved, StandsRight, Low, Unreadable, LimitReached, NotWritten }

/// <summary>
/// Moves a dance forward or back to where the DJ mod puts its own dances at a venue's booth
/// (docs/design/dances-and-vfx.md, "Standing at a venue's booth"). Pure.
/// </summary>
internal static class DanceFit
{
    /// <summary>In metres. Front: how far forward the hips reach in the DJ mod's own fitted dances. MaxShift: its largest move.
    /// MinShift: less isn't worth a file. LowHips: a dance around less than this height is done on the floor, where the rule doesn't hold.</summary>
    public const float Front = 0.32f, MaxShift = 0.40f, MinShift = 0.03f, LowHips = 0.75f;

    private const int Hip = 1, Height = 1, Forward = 2;   // n_hara; the components of its place
    private const int PerBone = 12;                       // the compressed formats number a bone's place, turn and size so
    private const int PredictiveMax = 8191, QuantizedMax = 65535;
    private const float Farthest = 10, Exact = 0.001f;

    /// <summary>One component of the hips' place over the dance, and the floats that shift it.</summary>
    internal readonly record struct Track(float Min, float Max, int At, int Stride, int Count);

    /// <summary>Moves the dance in place when the outcome is Moved. For Unreadable the bytes may be changed: drop them.</summary>
    public static MoveOutcome Move(Span<byte> havok, out float shift)
    {
        shift = 0;
        try
        {
            var (height, forward) = Hips(havok);
            float by = Math.Clamp(Front - forward.Max, -MaxShift, MaxShift);
            if (Math.Abs(by) < MinShift) return MoveOutcome.StandsRight;
            if ((height.Min + height.Max) / 2 < LowHips) return MoveOutcome.Low;
            for (int i = 0; i < forward.Count; i++)
            {
                var f = havok.Slice(forward.At + i * forward.Stride, 4);
                BinaryPrimitives.WriteSingleLittleEndian(f, BinaryPrimitives.ReadSingleLittleEndian(f) + by);
            }
            // Trusted only when it reads back as the same dance, moved.
            var (height2, forward2) = Hips(havok);
            bool same = height2 == height && (forward2.At, forward2.Stride, forward2.Count) == (forward.At, forward.Stride, forward.Count)
                && Math.Abs(forward2.Min - forward.Min - by) < Exact && Math.Abs(forward2.Max - forward.Max - by) < Exact;
            if (!same) return MoveOutcome.Unreadable;
            shift = by;
            return MoveOutcome.Moved;
        }
        catch (WingFormatException) { return MoveOutcome.Unreadable; }
    }

    /// <summary>Where the hips go. Throws <see cref="WingFormatException"/> for a file whose hips this app can't read or move.</summary>
    internal static (Track Height, Track Forward) Hips(ReadOnlySpan<byte> havok)
    {
        var objects = HavokTagfile.Read(havok).Objects;
        var anim = Only(objects.Where(o => o.Values.ContainsKey("duration")));
        var binding = Only(objects.Where(o => o.Class == "hkaAnimationBinding"));
        // Motion of its own, additive blending, or a moving root: the hips' track alone doesn't say where the dancer is.
        if (Number(anim, "extractedMotion") != 0 || Number(binding, "blendHint") != 0) throw Bad();
        var bones = Numbers(binding, "transformTrackToBoneIndices");
        if (bones.Contains(0) || bones.Count(b => b == Hip) != 1) throw Bad();
        return anim.Class switch
        {
            "hkaInterleavedUncompressedAnimation" => (Interleaved(havok, anim, bones, Height), Interleaved(havok, anim, bones, Forward)),
            "hkaPredictiveCompressedAnimation" => (Predictive(havok, anim, Height), Predictive(havok, anim, Forward)),
            "hkaQuantizedAnimation" => (Quantized(havok, anim, Height), Quantized(havok, anim, Forward)),
            _ => throw Bad(),
        };
    }

    // Every frame's place, turn and size of every track, uncompressed.
    private static Track Interleaved(ReadOnlySpan<byte> havok, HavokTagfile.Obj anim, List<long> bones, int component)
    {
        var all = Raw(anim, "transforms", 48);
        long tracks = Number(anim, "numberOfTransformTracks");
        int track = bones.IndexOf(Hip);
        if (tracks <= track || all.Count == 0 || all.Count % tracks != 0) throw Bad();
        int at = all.At + track * 48 + component * 4, stride = (int)tracks * 48, frames = all.Count / (int)tracks;
        float min = float.MaxValue, max = float.MinValue;
        for (int i = 0; i < frames; i++)
        {
            float v = Metres(BinaryPrimitives.ReadSingleLittleEndian(havok[(at + i * stride)..]));
            (min, max) = (Math.Min(min, v), Math.Max(max, v));
        }
        return new Track(min, max, at, stride, frames);
    }

    // A moving component is offset + scale * a 14-bit number. Its place among the moving ones, less those before it with a fixed range.
    private static Track Predictive(ReadOnlySpan<byte> havok, HavokTagfile.Obj anim, int component)
    {
        var ints = Numbers(anim, "intData");
        var (starts, floatStarts) = (Numbers(anim, "intArrayOffsets"), Numbers(anim, "floatArrayOffsets"));
        var floats = Raw(anim, "floatData", 4);
        long from = At(starts, 4), to = At(starts, 5);
        if (from < 0 || to < from || to > ints.Count) throw Bad();
        int k = ints.IndexOf(PerBone * Hip + component, (int)from, (int)(to - from)) - (int)from;
        if (k < 0) throw Bad();
        bool FixedRange(int i) => (At(ints, At(starts, 3) + i / 16) >> (i % 16) & 1) != 0;
        if (FixedRange(k)) throw Bad();
        int j = k - Enumerable.Range(0, k).Count(FixedRange);
        float range = PredictiveMax * Math.Abs(Float(havok, floats, At(floatStarts, 1) + j, out _));
        float middle = Float(havok, floats, At(floatStarts, 2) + j, out int at);
        return new Track(Metres(middle - range), Metres(middle + range), at, 4, 1);
    }

    // A moving component is minimum + step * a 16-bit number; a constant one is a float.
    private static Track Quantized(ReadOnlySpan<byte> havok, HavokTagfile.Obj anim, int component)
    {
        var block = Raw(anim, "data", 1);
        var data = havok.Slice(block.At, block.Count);
        int moving = Place(data, 10, 16, component);
        if (moving >= 0)
        {
            float min = Single(data, Header(data, 18) + 4 * moving), step = Single(data, Header(data, 19) + 4 * moving);
            float other = Metres(min + QuantizedMax * step);   // below it, should a step be negative
            return new Track(Math.Min(Metres(min), other), Math.Max(min, other), block.At + Header(data, 18) + 4 * moving, 4, 1);
        }
        int still = Place(data, 6, 15, component);
        if (still < 0 || component == Forward) throw Bad();
        float value = Metres(Single(data, Header(data, 17) + 4 * still));
        return new Track(value, value, block.At + Header(data, 17) + 4 * still, 4, 1);
    }

    // Where the hips' component is in a list of the header: how many, and where the list starts.
    private static int Place(ReadOnlySpan<byte> data, int count, int start, int component)
    {
        int n = Header(data, count), at = Header(data, start);
        for (int i = 0; i < n; i++) if (Word(data, at + 2 * i) == PerBone * Hip + component) return i;
        return -1;
    }

    private static int Header(ReadOnlySpan<byte> data, int i) => Word(data, 2 * i);
    private static int Word(ReadOnlySpan<byte> data, int at) => at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) : throw Bad();
    private static float Single(ReadOnlySpan<byte> data, int at) => at + 4 <= data.Length ? BinaryPrimitives.ReadSingleLittleEndian(data[at..]) : throw Bad();

    private static float Float(ReadOnlySpan<byte> havok, Block b, long i, out int at)
    {
        if (i < 0 || i >= b.Count) throw Bad();
        at = b.At + 4 * (int)i;
        return BinaryPrimitives.ReadSingleLittleEndian(havok[at..]);
    }

    private static float Metres(float v) => Math.Abs(v) <= Farthest ? v : throw Bad();   // also not a number
    private static long At(List<long> l, long i) => i >= 0 && i < l.Count ? l[(int)i] : throw Bad();
    private static long Number(HavokTagfile.Obj o, string name) => o.Values.TryGetValue(name, out object? v) ? v as long? ?? throw Bad() : 0;
    private static List<long> Numbers(HavokTagfile.Obj o, string name) => o.Values.GetValueOrDefault(name) as List<long> ?? throw Bad();
    private static Block Raw(HavokTagfile.Obj o, string name, int size) => o.Values.GetValueOrDefault(name) is Block b && b.Size == size ? b : throw Bad();

    private static HavokTagfile.Obj Only(IEnumerable<HavokTagfile.Obj> of)
    {
        var two = of.Take(2).ToList();
        return two.Count == 1 ? two[0] : throw Bad();
    }

    private static WingFormatException Bad() => new("a dance this app can't move");
}
