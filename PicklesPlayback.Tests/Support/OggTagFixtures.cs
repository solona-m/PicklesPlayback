using System.Buffers.Binary;
using System.Text;

namespace PicklesPlayback.Tests.Support;

/// <summary>How the header packets of a tag fixture are laid into pages.</summary>
internal sealed record OggTagLayout
{
    /// <summary>Lacing values per page for the comment and setup packets (255 = as many as fit).</summary>
    public int MaxSegments { get; init; } = 255;
    /// <summary>Pages of another serial put in before each listed index of the comment/setup pages (0 = before the first).</summary>
    public int[] ForeignBefore { get; init; } = [];
    /// <summary>The identification packet's first page's serial (and the stream's).</summary>
    public uint Serial { get; init; } = 0x51a7e5;
}

/// <summary>
/// Builds Ogg Vorbis header streams with a chosen comment packet (the editor's tests do the same with their page
/// builders), checked with the test's own CRC. Real song files are copyrighted, so none are read: either a synthetic
/// header-only stream or the committed sine-440 tone with its comments replaced.
/// </summary>
internal static class OggTagFixtures
{
    public const string Vendor = "Xiph.Org libVorbis I 20200704 (Reducing Environment)";

    /// <summary>A comment packet: 0x03 "vorbis", the vendor, the count (or <paramref name="count"/>), then each entry.</summary>
    public static byte[] CommentPacket(IEnumerable<string> entries, string vendor = Vendor, uint? count = null) =>
        CommentPacketRaw(entries.Select(e => Encoding.UTF8.GetBytes(e)), vendor, count);

    public static byte[] CommentPacketRaw(IEnumerable<byte[]> entries, string vendor = Vendor, uint? count = null, bool framing = true)
    {
        var list = entries.ToList();
        var ms = new MemoryStream();
        ms.WriteByte(3);
        ms.Write("vorbis"u8);
        var v = Encoding.UTF8.GetBytes(vendor);
        U32(ms, (uint)v.Length);
        ms.Write(v);
        U32(ms, count ?? (uint)list.Count);
        foreach (var e in list)
        {
            U32(ms, (uint)e.Length);
            ms.Write(e);
        }
        if (framing) ms.WriteByte(1);
        return ms.ToArray();
    }

    /// <summary>A picture comment of about <paramref name="bytes"/> bytes (base64 text, as METADATA_BLOCK_PICTURE is).</summary>
    public static string Picture(int bytes)
    {
        var sb = new StringBuilder("METADATA_BLOCK_PICTURE=", bytes + 32);
        while (sb.Length < bytes) sb.Append("QUJDRA==");
        return sb.ToString();
    }

    /// <summary>The entries, plus a filler before them so the whole comment packet is exactly <paramref name="length"/> bytes.</summary>
    public static byte[] PacketOfLength(int length, params string[] entries)
    {
        var without = CommentPacket(entries.Prepend("PAD="));
        int pad = length - without.Length;
        if (pad < 0) throw new ArgumentException("too short");
        return CommentPacket(entries.Prepend("PAD=" + new string('x', pad)));
    }

    /// <summary>A header-only Ogg Vorbis stream: identification page, then the comment and a setup packet laid out by <paramref name="layout"/>.</summary>
    public static byte[] Stream(byte[] comment, OggTagLayout? layout = null, byte[]? setup = null)
    {
        layout ??= new OggTagLayout();
        var ident = new byte[30];
        Encoding.ASCII.GetBytes("\x01vorbis").CopyTo(ident, 0);
        ident[11] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(ident.AsSpan(12), 44100);
        ident[29] = 1;
        setup ??= Setup();
        var pages = new List<byte[]> { Page(0x02, 0, layout.Serial, 0, [(byte)ident.Length], ident) };
        pages.AddRange(Lay([comment, setup], layout.Serial, 1, layout.MaxSegments));
        for (int i = layout.ForeignBefore.Length - 1; i >= 0; i--)
        {
            int at = 1 + layout.ForeignBefore[i];
            var foreign = Encoding.ASCII.GetBytes("\x03vorbis-not-ours");   // looks like a comment packet: must be ignored
            pages.Insert(Math.Min(at, pages.Count), Page(0x02, 0, layout.Serial ^ 0xFFFF, 0, [(byte)foreign.Length], foreign));
        }
        return pages.SelectMany(p => p).ToArray();
    }

    /// <summary>The committed sine-440 tone with its comment packet replaced (all pages renumbered, CRCs redone).</summary>
    public static byte[] Retag(byte[] realOgg, byte[] comment)
    {
        var pages = ScdFixtures.ReadPages(realOgg);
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
        uint serial = pages[0].Serial;
        var outPages = new List<byte[]> { Page(0x02, 0, serial, 0, [(byte)packets[0].Length], packets[0]) };
        outPages.AddRange(Lay([comment, packets[2]], serial, 1, 255));
        uint seq = (uint)outPages.Count;
        for (int i = headerPages; i < pages.Count; i++)
        {
            var raw = (byte[])pages[i].Raw.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(18), seq++);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(22), ScdFixtures.BitwiseCrc(raw));
            outPages.Add(raw);
        }
        return outPages.SelectMany(p => p).ToArray();
    }

    /// <summary>The tone with these comments, in an SCD of the given layout (A is what the editor writes).</summary>
    public static byte[] ToneScd(ScdLayout layout, params string[] entries) =>
        ScdFixtures.Wrap(Retag(VorbisFixture.Ogg(), CommentPacket(entries)), layout).Data;

    /// <summary>A header-only stream in a layout-A SCD (an audio page is added so the SCD's seek table has an entry).</summary>
    public static byte[] Scd(byte[] comment, OggTagLayout? layout = null)
    {
        var ogg = Stream(comment, layout);
        var audio = Page(0x04, 4410, (layout ?? new OggTagLayout()).Serial, 99, [20], new byte[20]);
        return ScdFixtures.Wrap(ogg.Concat(audio).ToArray(), ScdLayout.A).Data;
    }

    private static byte[] Setup()
    {
        var p = new byte[300];
        new Random(5).NextBytes(p);
        p[0] = 5;
        Encoding.ASCII.GetBytes("vorbis").CopyTo(p, 1);
        return p;
    }

    // Packets laid into pages of at most maxSegments lacing values; a page starting mid-packet is flagged continued.
    private static List<byte[]> Lay(byte[][] packets, uint serial, uint seq, int maxSegments)
    {
        var segs = new List<(byte Lace, byte[] Packet, int Offset)>();
        foreach (var p in packets)
        {
            int n = p.Length, at = 0;
            while (n >= 255) { segs.Add((255, p, at)); at += 255; n -= 255; }
            segs.Add(((byte)n, p, at));
        }
        var pages = new List<byte[]>();
        bool continued = false;
        for (int i = 0; i < segs.Count; i += maxSegments)
        {
            var chunk = segs.Skip(i).Take(maxSegments).ToList();
            var body = new List<byte>();
            foreach (var (lace, p, off) in chunk) body.AddRange(p.AsSpan(off, lace).ToArray());
            pages.Add(Page((byte)(continued ? 1 : 0), 0, serial, seq++, chunk.Select(c => c.Lace).ToArray(), body.ToArray()));
            continued = chunk[^1].Lace == 255;
        }
        return pages;
    }

    public static byte[] Page(byte flags, long granule, uint serial, uint seq, byte[] lacing, byte[] body)
    {
        var page = new byte[27 + lacing.Length + body.Length];
        Encoding.ASCII.GetBytes("OggS").CopyTo(page, 0);
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), serial);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), seq);
        page[26] = (byte)lacing.Length;
        lacing.CopyTo(page, 27);
        body.CopyTo(page, 27 + lacing.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), ScdFixtures.BitwiseCrc(page));
        return page;
    }

    private static void U32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }
}
