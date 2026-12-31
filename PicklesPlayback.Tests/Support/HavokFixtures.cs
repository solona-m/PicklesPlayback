using System.Text;

namespace PicklesPlayback.Tests.Support;

public enum Fmt { Interleaved, Predictive, Quantized }

/// <summary>Writes a Havok binary tagfile, item by item.</summary>
internal sealed class TagWriter
{
    public const int ByteT = 1, IntT = 2, Real = 3, Vec4 = 4, Vec12 = 6, Ref = 8, Struct = 9, Str = 10, Arr = 0x10, Tup = 0x20;
    private readonly List<byte> bytes = [0x1E, 0x0D, 0xB0, 0xCA, 0xCE, 0xFA, 0x11, 0xD0];
    private readonly List<string> strings = ["", ""];
    private readonly Dictionary<string, int> types = [];

    public TagWriter(int version = 3)
    {
        Int(1).Int(version);
        if (version >= 4) Text("hk_2014.1.0-r1").Raw(0x15, 0, 1, 0, 0x14, 0);
    }

    public int Length => bytes.Count;
    public TagWriter Raw(params byte[] b) { bytes.AddRange(b); return this; }

    public TagWriter Int(long v)
    {
        ulong u = (ulong)Math.Abs(v);
        int b = (v < 0 ? 1 : 0) | (int)(u & 0x3F) << 1;
        u >>= 6;
        while (u != 0) { bytes.Add((byte)(b | 0x80)); b = (int)(u & 0x7F); u >>= 7; }
        bytes.Add((byte)b);
        return this;
    }

    public TagWriter Text(string s)
    {
        int known = strings.IndexOf(s);
        if (known >= 0) return Int(-known);
        strings.Add(s);
        return Int(s.Length).Raw(Encoding.Latin1.GetBytes(s));
    }

    public TagWriter Ints(params long[] v) { Int(v.Length).Int(4); foreach (long x in v) Int(x); return this; }
    public TagWriter Floats(params float[] v) { foreach (float x in v) Raw(BitConverter.GetBytes(x)); return this; }

    public TagWriter Type(string name, int parent, params (string Name, int Type, string? Class, int Count)[] members)
    {
        Int(2).Text(name).Int(0).Int(parent).Int(members.Length);
        foreach (var m in members)
        {
            Text(m.Name).Int(m.Type);
            if ((m.Type & Tup) != 0) Int(m.Count);
            if (m.Class != null) Text(m.Class);
        }
        types.TryAdd(name, types.Count + 1);
        return this;
    }

    public int this[string type] => types[type];
    public TagWriter Object(int type, params bool[] there) => Int(4).Int(type).Bits(there);

    public TagWriter Bits(params bool[] there)
    {
        var b = new byte[(there.Length + 7) / 8];
        for (int i = 0; i < there.Length; i++) if (there[i]) b[i / 8] |= (byte)(1 << i % 8);
        return Raw(b);
    }

    public byte[] End() => Int(7).bytes.ToArray();
}

/// <summary>
/// Made-up animations in the three formats. Nothing in one is symmetric, so a wrong index reads another number: the hips aren't on
/// track 0, others with a fixed range come before them, a scale is negative, and the three axes and the bones around differ.
/// </summary>
internal sealed class HavokFixtures
{
    public Fmt Format;
    public float Back = -0.2f, Front = 0.1f, Bottom = 0.9f, Top = 1.1f;
    public long[]? Bones = [3, 1, 2];
    public long BlendHint, Motion;
    public int Animations = 1, Version = 3, Tracks = 3;
    public string? Class;
    public bool ConstantHeight, HipsFixedRange, StepIsMinimum, IndexOutside;

    public static byte[] Make(Fmt format, float front = 0.1f, float bottom = 0.9f, float top = 1.1f, Action<HavokFixtures>? change = null)
    {
        var f = new HavokFixtures { Format = format, Front = front, Back = front - 0.3f, Bottom = bottom, Top = top };
        change?.Invoke(f);
        return f.Write();
    }

    /// <summary>A dance without the DJ mod's effects, on such an animation.</summary>
    public static byte[] Dance(byte[] animation, params WingItem[] items) =>
        WingFixtures.Pap(WingFixtures.Tmb(WingFixtures.Anim, items.Length > 0 ? items : [new WingItem("C042")]), animation);

    private byte[] Write()
    {
        var w = new TagWriter(Version);
        w.Type("hkBaseObject", 0);
        w.Type("hkaAnimation", 1, ("duration", TagWriter.Real, null, 0), ("numberOfTransformTracks", TagWriter.IntT, null, 0), ("extractedMotion", TagWriter.Ref, "hkBaseObject", 0));
        string name = Class ?? Format switch { Fmt.Interleaved => "hkaInterleavedUncompressedAnimation", Fmt.Predictive => "hkaPredictiveCompressedAnimation", _ => "hkaQuantizedAnimation" };
        const int ints = TagWriter.Arr | TagWriter.IntT;
        if (Format == Fmt.Interleaved) w.Type(name, 2, ("transforms", TagWriter.Arr | TagWriter.Vec12, null, 0));
        else if (Format == Fmt.Predictive)
            w.Type(name, 2, ("intData", ints, null, 0), ("intArrayOffsets", ints | 0, null, 0), ("floatData", TagWriter.Arr | TagWriter.Real, null, 0), ("floatArrayOffsets", ints, null, 0));
        else w.Type(name, 2, ("data", TagWriter.Arr | TagWriter.ByteT, null, 0));
        w.Type("hkaAnimationBinding", 1, ("transformTrackToBoneIndices", ints, null, 0), ("blendHint", TagWriter.IntT, null, 0));
        for (int i = 0; i < Animations; i++)
        {
            w.Object(w[name], [true, true, Motion != 0, .. Enumerable.Repeat(true, Format == Fmt.Predictive ? 4 : 1)]).Floats(2f).Int(Tracks);
            if (Motion != 0) w.Int(Motion);
            switch (Format)
            {
                case Fmt.Interleaved: Interleaved(w); break;
                case Fmt.Predictive: Predictive(w); break;
                default: var data = Quantized(); w.Int(data.Length).Raw(data); break;
            }
        }
        w.Object(w["hkaAnimationBinding"], Bones != null, BlendHint != 0);
        if (Bones != null) w.Ints(Bones);
        if (BlendHint != 0) w.Int(BlendHint);
        return w.End();
    }

    private void Interleaved(TagWriter w)
    {
        const int frames = 5;
        w.Int(frames * 3);
        int hips = Array.IndexOf(Bones ?? [3, 1, 2], 1L);
        for (int f = 0; f < frames; f++)
            for (int t = 0; t < 3; t++)
            {
                float part = f switch { 0 => 0.5f, 1 => 1, 2 => 0.3f, 3 => 0, _ => 0.6f };   // neither end first or last
                float y = ConstantHeight ? Bottom : Bottom + (Top - Bottom) * part;
                if (t == hips) w.Floats(2 + f, y, Back + (Front - Back) * part, 7);
                else w.Floats(3 + t, 4 + f, 5 + t + f, 6);
                w.Floats(0, 0, 0, 1, 1, 1, 1, 0);
            }
    }

    private void Predictive(TagWriter w)
    {
        // The moving components: two with a fixed range, then one more, then the hips' (12 to 14), then the next bone's.
        long[] moving = ConstantHeight ? [2, 5, 7, 12, 14, 26] : [2, 5, 7, 12, 13, 14, 26];
        long[] own = [77, 13, 14], fixedRange = [0b11 | (HipsFixedRange ? 1L << Array.IndexOf(moving, 14L) : 0), 0];
        w.Ints([.. own, .. fixedRange, .. moving, 14, 13]);
        w.Ints(0, 1, 2, own.Length, own.Length + fixedRange.Length, own.Length + fixedRange.Length + moving.Length, own.Length + fixedRange.Length + moving.Length + 1);
        var scales = new List<float> { 0.0007f, 0.0004f };
        var middles = new List<float> { 9, 2 };
        if (!ConstantHeight) { scales.Add((Top - Bottom) / 2 / 8191); middles.Add((Top + Bottom) / 2); }
        scales.AddRange([-(Front - Back) / 2 / 8191, 0.0009f]);
        middles.AddRange([(Front + Back) / 2, 8]);
        w.Int(2 + scales.Count * 2).Floats([41, 42, .. scales, .. middles]);
        w.Ints(0, 2, IndexOutside ? 90 : 2 + scales.Count);
    }

    private byte[] Quantized()
    {
        ushort[] still = ConstantHeight ? [3, 13, 25] : [3, 25], moving = ConstantHeight ? [2, 12, 14, 26] : [2, 12, 13, 14, 26];
        var data = new List<byte>(new byte[48]);
        var head = new ushort[24];
        void Put(int field, IEnumerable<byte> what) { head[field] = (ushort)data.Count; data.AddRange(what); }
        static IEnumerable<byte> Words(ushort[] v) => v.SelectMany(BitConverter.GetBytes);
        static IEnumerable<byte> Singles(IEnumerable<float> v) => v.SelectMany(BitConverter.GetBytes);
        (head[6], head[10]) = ((ushort)still.Length, (ushort)moving.Length);
        Put(15, Words(still));
        Put(16, Words(moving));
        Put(17, Singles(ConstantHeight ? [9, Bottom, 8] : [9, 8]));
        Put(18, Singles(ConstantHeight ? [9, 2, Back, 7] : [9, 2, Bottom, Back, 7]));
        Put(19, Singles((ConstantHeight ? new[] { 3, 4, Front - Back, 5 } : [3, 4, Top - Bottom, Front - Back, 5]).Select(v => v / 65535)));
        if (StepIsMinimum)
        {
            head[19] = head[18];
            int k = Array.IndexOf(moving, (ushort)13);
            BitConverter.GetBytes(1e-5f).CopyTo(data, head[18] + 4 * (k + 1));
            BitConverter.GetBytes(2.5e-5f).CopyTo(data, head[18] + 4 * k);
        }
        if (IndexOutside) head[18] = ushort.MaxValue;
        for (int i = 0; i < 24; i++) BitConverter.GetBytes(head[i]).CopyTo(data, 2 * i);
        return data.ToArray();
    }
}

internal static class ListBytes
{
    public static void CopyTo(this byte[] from, List<byte> to, int at) { for (int i = 0; i < from.Length; i++) to[at + i] = from[i]; }
}
