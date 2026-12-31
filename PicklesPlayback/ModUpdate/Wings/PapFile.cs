using System;
using System.IO;
using System.Text;

namespace PicklesPlayback.ModUpdate.Wings;

/// <summary>A dance file this app can't read, or won't rewrite. Never logged as text: it can name the player's files.</summary>
internal sealed class WingFormatException(string message) : Exception(message);

/// <summary>
/// A .pap: header, animation table, havok data and, last, a TMB timeline. Only the split is read; the animation is
/// carried as it is. Ported from the Playlist Editor (docs/adr/0005).
/// </summary>
internal sealed class PapFile
{
    public const int MaxFile = 128 << 20, MaxTimeline = 4 << 20;
    private const int HeaderBytes = 0x1A, AnimationBytes = 40, ExpectedVersion = 0x00020001;
    private static readonly byte[] Magic = "pap "u8.ToArray();

    private readonly byte[] bytes;
    private readonly int footer;

    private PapFile(byte[] bytes, int havok, int footer, int animations)
    {
        (this.bytes, this.footer) = (bytes, footer);
        (Havok, Animations) = (havok..footer, animations);
    }

    /// <summary>Where the animation is in the bytes given to <see cref="Parse"/>, which this shares: an edit there is in this file.</summary>
    public Range Havok { get; }
    public int Animations { get; }

    public static PapFile Parse(byte[] bytes)
    {
        int footer = Header(bytes, bytes.Length);
        int count = BitConverter.ToInt16(bytes, 0x08), info = BitConverter.ToInt32(bytes, 0x0E), havok = BitConverter.ToInt32(bytes, 0x12);
        if (count < 1 || info < HeaderBytes || havok < info || footer < havok || havok - info != count * AnimationBytes)
            throw new WingFormatException("inconsistent sections");
        return new PapFile(bytes, havok, footer, count);
    }

    /// <summary>The timeline alone, without reading the animation (often many megabytes).</summary>
    public static byte[] ReadTimeline(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[HeaderBytes];
        int footer = Header(head.AsSpan(0, s.ReadAtLeast(head, HeaderBytes, throwOnEndOfStream: false)), s.Length);
        var timeline = new byte[s.Length - footer];
        s.Seek(footer, SeekOrigin.Begin);
        s.ReadExactly(timeline);
        return timeline;
    }

    /// <summary>Where the timeline starts.</summary>
    private static int Header(ReadOnlySpan<byte> head, long length)
    {
        if (head.Length < HeaderBytes || !head[..4].SequenceEqual(Magic)) throw new WingFormatException("not a .pap");
        if (BitConverter.ToInt32(head[0x04..]) != ExpectedVersion) throw new WingFormatException("unknown .pap version");
        int footer = BitConverter.ToInt32(head[0x16..]);
        if (footer < HeaderBytes || footer >= length) throw new WingFormatException("the timeline is outside the file");
        if (length > MaxFile || length - footer > MaxTimeline) throw new WingFormatException("too large");
        return footer;
    }

    public byte[] Timeline => bytes[footer..];

    /// <summary>The file with another timeline. It is the last section, so nothing else moves.</summary>
    public byte[] WithTimeline(byte[] timeline) => [.. bytes.AsSpan(0, footer), .. timeline];
}
