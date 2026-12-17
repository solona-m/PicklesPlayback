using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace PicklesPlayback.Audio;

/// <summary>The two extradata layouts the DJ mods use (docs/design/song-seek.md, "The SCD files").</summary>
internal enum ScdExtradataLayout { A, B }

/// <summary>
/// A song SCD's one audio entry, parsed: where the entry and its extradata sit, the Ogg stream after them, and its pages.
/// Offsets index the whole file; <see cref="OggStart"/>-relative page offsets come from <see cref="Pages"/>.
/// </summary>
internal sealed record ScdEntryInfo(int Entry, uint StreamSize, int Rate, uint LoopStart, uint LoopEnd, int ExtraSize,
                                    ScdExtradataLayout Layout, int OggStart, int OggLength, IReadOnlyList<OggPage> Pages)
{
    public int ExtraStart => Entry + ScdEntry.EntryHeaderSize;
}

/// <summary>
/// The SCD checks seeking and headphone mode share: a single-entry, unencrypted Ogg Vorbis SCD in layout A or B, whose
/// Ogg stream is whole pages to the end of the file with under 16 bytes of padding after them. Pure: the input is
/// untrusted, every read is bounds-checked, and nothing throws.
/// </summary>
internal static class ScdEntry
{
    public const int EntryHeaderSize = 0x20;
    private const int CodecVorbis = 6;
    private const int LayoutBSize = 880;
    private const int LayoutAMiniheader = 0x20;

    /// <summary>The entry, or why it can't be used (never <see cref="ScdCutError.PastEnd"/>).</summary>
    public static ScdEntryInfo? Parse(ReadOnlySpan<byte> scd, out ScdCutError error)
    {
        try { return ParseCore(scd, out error); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            error = ScdCutError.Malformed;   // a check missed: never out of here
            return null;
        }
    }

    /// <summary>
    /// Where the embedded Ogg stream is: from the end of the extradata through the last whole page. Its Vorbis header
    /// pages are part of it in both layouts, so it decodes on its own.
    /// </summary>
    public static bool TryFindOgg(ReadOnlySpan<byte> scd, out int oggStart, out int oggLength, out ScdCutError error)
    {
        var info = Parse(scd, out error);
        oggStart = info?.OggStart ?? 0;
        oggLength = info?.OggLength ?? 0;
        return info != null;
    }

    /// <summary>
    /// Where the Ogg stream starts, from the file's start only (the song-tag reader reads a prefix): the header, entry,
    /// codec, XOR and layout checks of <see cref="Parse"/>, without the page walk. True: the Ogg starts at
    /// <paramref name="oggStart"/>, with the whole extradata inside <paramref name="scd"/>. False with
    /// <paramref name="needBytes"/> &gt; <c>scd.Length</c>: the buffer ended inside the header, the entry table, the entry
    /// header or the extradata, and the file's first <paramref name="needBytes"/> bytes are needed (error is
    /// <see cref="ScdCutError.None"/>). False with <paramref name="needBytes"/> 0: <paramref name="error"/> says why. Never throws.
    /// </summary>
    internal static bool TryLocateOgg(ReadOnlySpan<byte> scd, out int oggStart, out int needBytes, out ScdCutError error)
    {
        try { return LocateCore(scd, out oggStart, out needBytes, out _, out error); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            oggStart = needBytes = 0;
            error = ScdCutError.Malformed;
            return false;
        }
    }

    private readonly record struct EntryHeader(int Entry, uint StreamSize, int Rate, uint LoopStart, uint LoopEnd, int ExtraSize,
                                               ScdExtradataLayout Layout);

    private static bool LocateCore(ReadOnlySpan<byte> d, out int oggStart, out int needBytes, out EntryHeader header, out ScdCutError error)
    {
        oggStart = needBytes = 0;
        header = default;
        error = ScdCutError.Malformed;
        if (d.Length < 8 || !d.StartsWith("SEDBSSCF"u8)) { error = ScdCutError.NotScd; return false; }
        if (d.Length < 0x40) return Need(0x40, out needBytes, out error);
        if (BinaryPrimitives.ReadUInt16LittleEndian(d[0x34..]) != 1) { error = ScdCutError.NotOneEntry; return false; }
        uint table = BinaryPrimitives.ReadUInt32LittleEndian(d[0x3c..]);
        if (!U32At(d, table, out uint entryU)) return Need((long)table + 4, out needBytes, out error);
        if (entryU < 0x40) return false;
        if (entryU > (uint)(d.Length - EntryHeaderSize)) return Need((long)entryU + EntryHeaderSize, out needBytes, out error);
        int entry = (int)entryU;
        var h = d[entry..];
        uint streamSize = BinaryPrimitives.ReadUInt32LittleEndian(h);
        int rate = BinaryPrimitives.ReadInt32LittleEndian(h[8..]);
        int codec = BinaryPrimitives.ReadInt32LittleEndian(h[12..]);
        uint loopStart = BinaryPrimitives.ReadUInt32LittleEndian(h[16..]);
        uint loopEnd = BinaryPrimitives.ReadUInt32LittleEndian(h[20..]);
        uint extraSize = BinaryPrimitives.ReadUInt32LittleEndian(h[24..]);
        if (codec != CodecVorbis) { error = ScdCutError.NotVorbis; return false; }
        if (rate <= 0) return false;
        if (extraSize < 1) return false;
        if (extraSize > (uint)(d.Length - entry - EntryHeaderSize))
            return Need((long)entry + EntryHeaderSize + extraSize, out needBytes, out error);
        var extra = d.Slice(entry + EntryHeaderSize, (int)extraSize);
        if (extra[0] != 0) { error = ScdCutError.Encrypted; return false; }   // versions 2 and 3 are XOR-encrypted
        if (Detect(extra) is not { } layout) { error = ScdCutError.UnknownLayout; return false; }
        oggStart = entry + EntryHeaderSize + (int)extraSize;
        header = new EntryHeader(entry, streamSize, rate, loopStart, loopEnd, (int)extraSize, layout);
        error = ScdCutError.None;
        return true;
    }

    // The bytes the file must have for the checks to go on; past int range it can never be read, so it's malformed.
    private static bool Need(long bytes, out int needBytes, out ScdCutError error)
    {
        needBytes = bytes > int.MaxValue ? 0 : (int)bytes;
        error = needBytes > 0 ? ScdCutError.None : ScdCutError.Malformed;
        return false;
    }

    private static ScdEntryInfo? ParseCore(ReadOnlySpan<byte> d, out ScdCutError error)
    {
        if (d.Length < 0x40 || !d.StartsWith("SEDBSSCF"u8)) { error = ScdCutError.NotScd; return null; }
        if (!LocateCore(d, out int oggStart, out int needBytes, out var hd, out error))
        {
            if (needBytes > 0) error = ScdCutError.Malformed;   // the whole file is here: a bound past its end is corrupt
            return null;
        }
        error = ScdCutError.Malformed;
        var (entry, streamSize, rate, loopStart, loopEnd, extraSize, layout) = (hd.Entry, hd.StreamSize, hd.Rate, hd.LoopStart, hd.LoopEnd, hd.ExtraSize, hd.Layout);

        // The Ogg stream: whole pages from the end of the extradata to the end of the file, then under 16 bytes of padding.
        var ogg = d[oggStart..];
        var pages = new List<OggPage>();
        int pos = 0;
        while (OggPage.TryRead(ogg, pos, out var page))
        {
            pages.Add(page);
            pos += page.Length;
        }
        if (pages.Count == 0 || ogg.Length - pos >= 16) return null;
        error = ScdCutError.None;
        return new ScdEntryInfo(entry, streamSize, rate, loopStart, loopEnd, extraSize, layout, oggStart, pos, pages);
    }

    // A: 0x20 miniheader (0..0x0b zero, f32 at 0x0c, u32 table size at 0x10, u32 0 at 0x14, zeros) + the table.
    // B: 880 bytes, u32 0x78 at 0x08, the identification packet at 0x10.
    private static ScdExtradataLayout? Detect(ReadOnlySpan<byte> x)
    {
        if (x.Length == LayoutBSize && BinaryPrimitives.ReadUInt32LittleEndian(x[0x08..]) == 0x78 && x[0x10..].StartsWith("\x01vorbis"u8))
            return ScdExtradataLayout.B;
        if (x.Length < LayoutAMiniheader + 4) return null;
        if (!Zero(x[..0x0c]) || !Zero(x[0x18..0x20]) || BinaryPrimitives.ReadUInt32LittleEndian(x[0x14..]) != 0) return null;
        uint tableSize = BinaryPrimitives.ReadUInt32LittleEndian(x[0x10..]);
        if (tableSize % 4 != 0 || tableSize != (uint)(x.Length - LayoutAMiniheader)) return null;
        return ScdExtradataLayout.A;
    }

    private static bool Zero(ReadOnlySpan<byte> s) => s.IndexOfAnyExcept((byte)0) < 0;

    private static bool U32At(ReadOnlySpan<byte> d, uint offset, out uint value)
    {
        value = 0;
        if (offset > (uint)(d.Length - 4)) return false;
        value = BinaryPrimitives.ReadUInt32LittleEndian(d[(int)offset..]);
        return true;
    }
}
