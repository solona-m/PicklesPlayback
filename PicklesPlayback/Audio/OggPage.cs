using System;
using System.Buffers.Binary;

namespace PicklesPlayback.Audio;

/// <summary>
/// One Ogg page as found in a byte span: where it is, its header flags and granule, and how its packets fall.
/// <see cref="CompletedPackets"/> counts lacing values below 255 (each ends a packet); <see cref="EndsOpen"/>: the
/// last packet runs on into the next page.
/// </summary>
internal readonly record struct OggPage(int Offset, int Length, byte Flags, long Granule, int CompletedPackets, bool EndsOpen)
{
    public const byte FlagContinued = 0x01;
    public const int HeaderSize = 27;

    /// <summary>The page's first packet started on an earlier page.</summary>
    public bool Continued => (Flags & FlagContinued) != 0;

    /// <summary>Reads the page at <paramref name="offset"/>; false when there's no whole, version-0 page there.</summary>
    public static bool TryRead(ReadOnlySpan<byte> data, int offset, out OggPage page)
    {
        page = default;
        if (offset < 0 || offset > data.Length - HeaderSize) return false;
        var h = data[offset..];
        if (h[0] != (byte)'O' || h[1] != (byte)'g' || h[2] != (byte)'g' || h[3] != (byte)'S' || h[4] != 0) return false;
        int segments = h[26];
        if (segments > h.Length - HeaderSize) return false;
        var lacing = h.Slice(HeaderSize, segments);
        int body = 0, completed = 0;
        foreach (byte l in lacing)
        {
            body += l;
            if (l < 255) completed++;
        }
        long length = (long)HeaderSize + segments + body;
        if (length > h.Length) return false;
        bool open = segments > 0 && lacing[segments - 1] == 255;
        page = new OggPage(offset, (int)length, h[5], BinaryPrimitives.ReadInt64LittleEndian(h[6..]), completed, open);
        return true;
    }

    /// <summary>Sets a page's sequence number and granule, then its CRC.</summary>
    public static void Rewrite(Span<byte> page, uint sequence, long granule)
    {
        BinaryPrimitives.WriteInt64LittleEndian(page[6..], granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page[18..], sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], Crc(page));
    }

    private static readonly uint[] CrcTable = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            t[i] = r;
        }
        return t;
    }

    /// <summary>Ogg's CRC-32: polynomial 0x04C11DB7, not reflected, initial value 0 (the CRC field must be zero).</summary>
    public static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (byte b in data) crc = (crc << 8) ^ CrcTable[((crc >> 24) ^ b) & 0xFF];
        return crc;
    }
}
