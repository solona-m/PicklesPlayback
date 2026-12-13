using System.Buffers.Binary;
using System.Text;

namespace PicklesPlayback.Tests.Support;

/// <summary>The two extradata layouts found in the DJ mod's song SCDs (docs/design/song-seek.md).</summary>
internal enum ScdLayout { A, B }

/// <summary>
/// What a synthetic SCD looks like. Audio page j (0-based) ends at sample (j+1)·SamplesPerPage, so it starts at
/// j·SamplesPerPage. <see cref="OpenEnd"/>: audio pages whose last packet runs on into the next page (which then
/// starts with a continued packet). <see cref="PureContinuation"/>: audio pages holding only a packet's middle
/// (granule −1); the page before must be in OpenEnd, and the page itself counts as open.
/// </summary>
internal sealed record ScdSpec
{
    public ScdLayout Layout { get; init; } = ScdLayout.A;
    public int Rate { get; init; } = 44100;
    public int Channels { get; init; } = 2;
    public int AudioPages { get; init; } = 20;
    public int SamplesPerPage { get; init; } = 4410;
    /// <summary>The first audio page's length instead of <see cref="SamplesPerPage"/>; later pages shift by the difference.</summary>
    public int? FirstPageSamples { get; init; }
    public int[] OpenEnd { get; init; } = [];
    public int[] PureContinuation { get; init; } = [];
    /// <summary>Layout A: list only every other audio page in the seek table (as many real files do).</summary>
    public bool SparseTable { get; init; }
    /// <summary>Layout A: store this at 0x0c instead of the first audio page's duration.</summary>
    public float? MiniheaderSeconds { get; init; }
    /// <summary>Byte offsets into the Ogg stream; null: layout A has none, layout B loops over the whole stream.</summary>
    public uint? LoopStart { get; init; }
    public uint? LoopEnd { get; init; }
    public byte VersionByte { get; init; }
    public int Entries { get; init; } = 1;
    public int Codec { get; init; } = 6;
    public int Seed { get; init; } = 7;
}

/// <summary>A synthetic SCD and the facts the tests check a cut against.</summary>
internal sealed record ScdFixture(byte[] Data, ScdSpec Spec, int EntryOffset, int OggOffset, int OggLength,
                                  IReadOnlyList<int> PageOffsets, int HeaderPages, byte[] Extradata);

/// <summary>A parsed Ogg page, read with the test's own code (not the plugin's).</summary>
internal sealed record TestPage(int Offset, int Length, byte Flags, long Granule, uint Serial, uint Sequence, uint Crc,
                                byte[] Lacing, byte[] Body, byte[] Raw);

/// <summary>Builds synthetic song SCDs (real ones are copyrighted music) and reads cuts back independently.</summary>
internal static class ScdFixtures
{
    public const int EntryOffset = 0x70;
    private const uint Serial = 0x2c097bd2;

    public static ScdFixture Build(ScdSpec spec)
    {
        var rng = new Random(spec.Seed);
        var pages = new List<byte[]>();
        // Header pages: the identification packet alone on a BOS page, then comment + setup (setup spans 2 segments).
        var ident = new byte[30];
        Encoding.ASCII.GetBytes("\x01vorbis").CopyTo(ident, 0);
        ident[11] = (byte)spec.Channels;
        BinaryPrimitives.WriteInt32LittleEndian(ident.AsSpan(12), spec.Rate);
        pages.Add(Page(2, 0, 0, [ident]));
        var comment = Packet(rng, 40, 0x03);
        var setup = Packet(rng, 300, 0x05);
        pages.Add(Page(0, 0, 1, [comment, setup]));
        int headerPages = pages.Count;

        var open = new HashSet<int>(spec.OpenEnd.Concat(spec.PureContinuation));
        var pure = new HashSet<int>(spec.PureContinuation);
        for (int j = 0; j < spec.AudioPages; j++)
        {
            bool continued = open.Contains(j - 1);
            bool last = j == spec.AudioPages - 1;
            byte flags = (byte)((continued ? 1 : 0) | (last ? 4 : 0));
            var lacing = new List<byte>();
            var body = new List<byte>();
            if (pure.Contains(j))
            {
                // the middle of a packet: two full segments, nothing completes
                for (int s = 0; s < 2; s++) { lacing.Add(255); body.AddRange(Packet(rng, 255, 0)); }
                pages.Add(Raw(flags, -1, (uint)pages.Count, lacing, body));
                continue;
            }
            if (continued) { lacing.Add(10); body.AddRange(Packet(rng, 10, 0)); }   // ends the packet from the page before
            int packets = 3;
            for (int k = 0; k < packets; k++)
            {
                int len = rng.Next(20, 200);
                lacing.Add((byte)len);
                body.AddRange(Packet(rng, len, (byte)(k == 0 ? 0 : 0x40)));   // an audio packet's first byte has bit 0 clear
            }
            if (open.Contains(j)) { lacing.Add(255); body.AddRange(Packet(rng, 255, 0)); }   // starts a packet that runs on
            long granule = (long)(j + 1) * spec.SamplesPerPage + ((spec.FirstPageSamples ?? spec.SamplesPerPage) - spec.SamplesPerPage);
            pages.Add(Raw(flags, granule, (uint)pages.Count, lacing, body));
        }

        var oggParts = new List<byte>();
        var offsets = new List<int>();
        foreach (var p in pages) { offsets.Add(oggParts.Count); oggParts.AddRange(p); }
        byte[] ogg = oggParts.ToArray();

        byte[] extra = spec.Layout == ScdLayout.A ? LayoutA(spec, offsets, headerPages) : LayoutB(ident, comment, setup);
        extra[0] = spec.VersionByte;

        uint streamSize = spec.Layout == ScdLayout.A ? (uint)ogg.Length : (uint)ogg.Length - 16;
        uint loopStart = spec.LoopStart ?? 0;
        uint loopEnd = spec.LoopEnd ?? (spec.Layout == ScdLayout.B ? (uint)ogg.Length : 0);

        int oggOffset = EntryOffset + 0x20 + extra.Length;
        int total = Align16(oggOffset + ogg.Length);
        var d = new byte[total];
        Encoding.ASCII.GetBytes("SEDBSSCF").CopyTo(d, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x08), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(0x0e), 0x30);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x10), (uint)total);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(0x34), (ushort)spec.Entries);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x3c), 0x60);
        for (int e = 0; e < spec.Entries; e++) BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x60 + 4 * e), EntryOffset);
        var h = d.AsSpan(EntryOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(h, streamSize);
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], spec.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(h[8..], spec.Rate);
        BinaryPrimitives.WriteInt32LittleEndian(h[12..], spec.Codec);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], loopStart);
        BinaryPrimitives.WriteUInt32LittleEndian(h[20..], loopEnd);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], (uint)extra.Length);
        extra.CopyTo(d, EntryOffset + 0x20);
        ogg.CopyTo(d, oggOffset);
        return new ScdFixture(d, spec, EntryOffset, oggOffset, ogg.Length, offsets, headerPages, extra);
    }

    /// <summary>
    /// A single-entry SCD around a real Ogg Vorbis stream (headphone mode decodes it), in either layout: A with a seek
    /// table of the audio pages, B with the three header packets copied into its 880-byte extradata. Padded to 16.
    /// </summary>
    public static (byte[] Data, int OggOffset, int OggLength) Wrap(byte[] ogg, ScdLayout layout)
    {
        var pages = ReadPages(ogg);
        // Header pages: up to the one where the third packet completes (a lacing value under 255 ends a packet).
        var packets = new List<byte[]>();
        var current = new List<byte>();
        int headerPages = 0;
        for (int i = 0; i < pages.Count && packets.Count < 3; i++)
        {
            int at = 0;
            foreach (byte l in pages[i].Lacing)
            {
                current.AddRange(pages[i].Body.AsSpan(at, l).ToArray());
                at += l;
                if (l < 255) { packets.Add(current.ToArray()); current.Clear(); }
            }
            headerPages = i + 1;
        }
        if (packets.Count < 3) throw new InvalidDataException("not a Vorbis stream");
        int rate = BinaryPrimitives.ReadInt32LittleEndian(packets[0].AsSpan(12));
        int channels = packets[0][11];
        byte[] extra;
        if (layout == ScdLayout.A)
        {
            var table = new List<uint> { 0 };
            for (int i = headerPages; i < pages.Count; i++) table.Add((uint)pages[i].Offset);
            extra = new byte[0x20 + 4 * table.Count];
            BinaryPrimitives.WriteSingleLittleEndian(extra.AsSpan(0x0c), (float)pages[headerPages].Granule / rate);
            BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(0x10), (uint)(4 * table.Count));
            for (int i = 0; i < table.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(0x20 + 4 * i), table[i]);
        }
        else extra = LayoutB(packets[0], packets[1], packets[2]);

        uint streamSize = layout == ScdLayout.A ? (uint)ogg.Length : (uint)ogg.Length - 16;
        uint loopEnd = layout == ScdLayout.B ? (uint)ogg.Length : 0;
        int oggOffset = EntryOffset + 0x20 + extra.Length;
        int total = Align16(oggOffset + ogg.Length);
        var d = new byte[total];
        Encoding.ASCII.GetBytes("SEDBSSCF").CopyTo(d, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x08), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(0x0e), 0x30);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x10), (uint)total);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(0x34), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x3c), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(0x60), EntryOffset);
        var h = d.AsSpan(EntryOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(h, streamSize);
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], channels);
        BinaryPrimitives.WriteInt32LittleEndian(h[8..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(h[12..], 6);
        BinaryPrimitives.WriteUInt32LittleEndian(h[20..], loopEnd);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], (uint)extra.Length);
        extra.CopyTo(d, EntryOffset + 0x20);
        ogg.CopyTo(d, oggOffset);
        return (d, oggOffset, ogg.Length);
    }

    private static byte[] LayoutA(ScdSpec spec, List<int> offsets, int headerPages)
    {
        var table = new List<uint> { 0 };
        for (int i = headerPages; i < offsets.Count; i++)
            if (!spec.SparseTable || (i - headerPages) % 2 == 0) table.Add((uint)offsets[i]);
        var extra = new byte[0x20 + 4 * table.Count];
        float first = spec.MiniheaderSeconds ?? (float)(spec.FirstPageSamples ?? spec.SamplesPerPage) / spec.Rate;
        BinaryPrimitives.WriteSingleLittleEndian(extra.AsSpan(0x0c), first);
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(0x10), (uint)(4 * table.Count));
        for (int i = 0; i < table.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(0x20 + 4 * i), table[i]);
        return extra;
    }

    private static byte[] LayoutB(byte[] ident, byte[] comment, byte[] setup)
    {
        var extra = new byte[880];
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(0x08), 0x78);
        ident.CopyTo(extra, 0x10);
        comment.AsSpan(0, Math.Min(comment.Length, 288)).CopyTo(extra.AsSpan(0x130));
        setup.AsSpan(0, Math.Min(setup.Length, 288)).CopyTo(extra.AsSpan(0x250));
        return extra;
    }

    private static int Align16(int n) => (n + 15) & ~15;

    private static byte[] Packet(Random rng, int length, byte first)
    {
        var p = new byte[length];
        rng.NextBytes(p);
        if (length > 0) p[0] = first == 0 ? (byte)(p[0] & 0xFE) : first;
        if (first is 0x03 or 0x05) Encoding.ASCII.GetBytes("vorbis").CopyTo(p, 1);
        return p;
    }

    private static byte[] Page(byte flags, long granule, uint seq, byte[][] packets)
    {
        var lacing = new List<byte>();
        var body = new List<byte>();
        foreach (var p in packets)
        {
            int n = p.Length;
            while (n >= 255) { lacing.Add(255); n -= 255; }
            lacing.Add((byte)n);
            body.AddRange(p);
        }
        return Raw(flags, granule, seq, lacing, body);
    }

    private static byte[] Raw(byte flags, long granule, uint seq, List<byte> lacing, List<byte> body)
    {
        var page = new byte[27 + lacing.Count + body.Count];
        Encoding.ASCII.GetBytes("OggS").CopyTo(page, 0);
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), Serial);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), seq);
        page[26] = (byte)lacing.Count;
        lacing.ToArray().CopyTo(page, 27);
        body.ToArray().CopyTo(page, 27 + lacing.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), BitwiseCrc(page));
        return page;
    }

    /// <summary>Ogg's CRC-32 (polynomial 0x04C11DB7, no reflection, init 0), bit by bit, with the CRC field read as zero.</summary>
    public static uint BitwiseCrc(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        for (int i = 0; i < page.Length; i++)
        {
            byte b = i is >= 22 and < 26 ? (byte)0 : page[i];
            crc ^= (uint)b << 24;
            for (int k = 0; k < 8; k++) crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
        }
        return crc;
    }

    /// <summary>Reads every page of an Ogg stream; throws when the bytes aren't whole pages.</summary>
    public static List<TestPage> ReadPages(ReadOnlySpan<byte> ogg)
    {
        var pages = new List<TestPage>();
        int pos = 0;
        while (pos < ogg.Length)
        {
            if (!ogg[pos..].StartsWith("OggS"u8)) throw new InvalidDataException($"no page at {pos}");
            int n = ogg[pos + 26];
            var lacing = ogg.Slice(pos + 27, n).ToArray();
            int bodyLen = lacing.Sum(x => x);
            int len = 27 + n + bodyLen;
            var raw = ogg.Slice(pos, len).ToArray();
            pages.Add(new TestPage(pos, len, raw[5], BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(6)),
                BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(14)), BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(18)),
                BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(22)), lacing, raw.AsSpan(27 + n).ToArray(), raw));
            pos += len;
        }
        return pages;
    }

    /// <summary>The parts of a cut SCD, read from its own header fields.</summary>
    public sealed record Parsed(uint FileSize, uint StreamSize, int Channels, int Rate, int Codec, uint LoopStart, uint LoopEnd,
                                byte[] Extradata, byte[] Ogg, int Padding);

    public static Parsed Parse(byte[] d)
    {
        int table = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(0x3c));
        int entry = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(table));
        var h = d.AsSpan(entry);
        uint stream = BinaryPrimitives.ReadUInt32LittleEndian(h);
        int extraLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(h[24..]);
        int oggStart = entry + 0x20 + extraLen;
        // the Ogg stream runs to the last page; what follows is padding
        int pos = oggStart;
        while (pos + 27 <= d.Length && d.AsSpan(pos).StartsWith("OggS"u8))
            pos += 27 + d[pos + 26] + d.AsSpan(pos + 27, d[pos + 26]).ToArray().Sum(x => x);
        return new Parsed(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(0x10)), stream,
            BinaryPrimitives.ReadInt32LittleEndian(h[4..]), BinaryPrimitives.ReadInt32LittleEndian(h[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(h[12..]), BinaryPrimitives.ReadUInt32LittleEndian(h[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(h[20..]), d.AsSpan(entry + 0x20, extraLen).ToArray(),
            d.AsSpan(oggStart, pos - oggStart).ToArray(), d.Length - pos);
    }
}
