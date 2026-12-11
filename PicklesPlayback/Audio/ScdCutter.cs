using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace PicklesPlayback.Audio;

/// <summary>Why a cut wasn't made. Everything but <see cref="PastEnd"/> means the file can't be cut at all.</summary>
internal enum ScdCutError { None, NotScd, NotOneEntry, NotVorbis, Encrypted, UnknownLayout, Malformed, PastEnd }

/// <summary>A cut: the new file, and where in the song it really starts (at or a little before the asked point).</summary>
internal readonly record struct ScdCutResult(byte[]? Data, TimeSpan Start, ScdCutError Error)
{
    public static ScdCutResult Fail(ScdCutError error) => new(null, TimeSpan.Zero, error);
}

/// <summary>
/// Cuts the rest of a song from a point out of a song SCD, without re-encoding: the Vorbis header pages are kept and
/// the audio pages from the one holding the point onward, renumbered, with granules rebased and CRCs redone. Only
/// single-entry, unencrypted Ogg Vorbis SCDs in the two extradata layouts the DJ mods use (docs/design/song-seek.md).
/// Pure: the input is untrusted, every read is bounds-checked, and nothing throws.
/// </summary>
internal static class ScdCutter
{
    private const int EntryHeaderSize = 0x20;
    private const int CodecVorbis = 6;
    private const int LayoutBSize = 880;
    private const int LayoutAMiniheader = 0x20;

    private enum Layout { A, B }

    public static ScdCutResult Cut(ReadOnlySpan<byte> scd, TimeSpan position)
    {
        try { return CutCore(scd, position); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return ScdCutResult.Fail(ScdCutError.Malformed);   // a check missed: never out of here
        }
    }

    private static ScdCutResult CutCore(ReadOnlySpan<byte> d, TimeSpan position)
    {
        if (d.Length < 0x40 || !d.StartsWith("SEDBSSCF"u8)) return ScdCutResult.Fail(ScdCutError.NotScd);
        if (BinaryPrimitives.ReadUInt16LittleEndian(d[0x34..]) != 1) return ScdCutResult.Fail(ScdCutError.NotOneEntry);
        if (!U32At(d, 0x3c, out uint table) || !U32At(d, table, out uint entryU) || entryU < 0x40
            || entryU > (uint)(d.Length - EntryHeaderSize))
            return ScdCutResult.Fail(ScdCutError.Malformed);
        int entry = (int)entryU;
        var h = d[entry..];
        uint streamSize = BinaryPrimitives.ReadUInt32LittleEndian(h);
        int rate = BinaryPrimitives.ReadInt32LittleEndian(h[8..]);
        int codec = BinaryPrimitives.ReadInt32LittleEndian(h[12..]);
        uint loopStart = BinaryPrimitives.ReadUInt32LittleEndian(h[16..]);
        uint loopEnd = BinaryPrimitives.ReadUInt32LittleEndian(h[20..]);
        uint extraSize = BinaryPrimitives.ReadUInt32LittleEndian(h[24..]);
        if (codec != CodecVorbis) return ScdCutResult.Fail(ScdCutError.NotVorbis);
        if (rate <= 0) return ScdCutResult.Fail(ScdCutError.Malformed);
        if (extraSize < 1 || extraSize > (uint)(d.Length - entry - EntryHeaderSize)) return ScdCutResult.Fail(ScdCutError.Malformed);
        var extra = d.Slice(entry + EntryHeaderSize, (int)extraSize);
        if (extra[0] != 0) return ScdCutResult.Fail(ScdCutError.Encrypted);   // versions 2 and 3 are XOR-encrypted
        if (Detect(extra) is not { } layout) return ScdCutResult.Fail(ScdCutError.UnknownLayout);

        // The Ogg stream: whole pages from the end of the extradata to the end of the file, then under 16 bytes of padding.
        int oggStart = entry + EntryHeaderSize + (int)extraSize;
        var ogg = d[oggStart..];
        var pages = new List<OggPage>();
        int pos = 0;
        while (OggPage.TryRead(ogg, pos, out var page))
        {
            pages.Add(page);
            pos += page.Length;
        }
        int oggLength = pos;
        if (pages.Count == 0 || ogg.Length - oggLength >= 16) return ScdCutResult.Fail(ScdCutError.Malformed);

        // Header pages: up to the one where the third packet ends, which must end the page.
        int completed = 0, headerPages = 0;
        for (int i = 0; i < pages.Count && completed < 3; i++)
        {
            completed += pages[i].CompletedPackets;
            headerPages = i + 1;
        }
        if (completed != 3 || pages[headerPages - 1].EndsOpen || headerPages >= pages.Count)
            return ScdCutResult.Fail(ScdCutError.Malformed);

        // The last audio page that starts a fresh packet at or before the point. A fresh page's predecessor always ends
        // a packet, so its granule is the fresh page's start sample.
        long target = (long)Math.Floor(position.TotalSeconds * rate);
        long total = pages[^1].Granule;
        if (total <= 0 || target >= total) return ScdCutResult.Fail(ScdCutError.PastEnd);
        if (target < 0) target = 0;
        int k = -1;
        long baseGranule = 0;
        for (int i = headerPages; i < pages.Count; i++)
        {
            long start = i == headerPages ? 0 : pages[i - 1].Granule;
            if (pages[i].Continued || start < 0) continue;
            if (start > target) break;
            k = i;
            baseGranule = start;
        }
        if (k < 0) return ScdCutResult.Fail(ScdCutError.Malformed);

        // The new Ogg stream.
        int headerBytes = pages[headerPages].Offset;
        int removed = pages[k].Offset - headerBytes;
        int newOggLength = oggLength - removed;
        var newOgg = new byte[newOggLength];
        ogg[..headerBytes].CopyTo(newOgg);
        ogg[pages[k].Offset..oggLength].CopyTo(newOgg.AsSpan(headerBytes));
        var keptOffsets = new List<uint>();
        uint seq = 0;
        int at = 0;
        for (int i = 0; i < pages.Count; i++)
        {
            if (i >= headerPages && i < k) continue;
            var p = pages[i];
            if (i >= headerPages) keptOffsets.Add((uint)at);
            long g = p.Granule == -1 || i < headerPages ? p.Granule : p.Granule - baseGranule;
            OggPage.Rewrite(newOgg.AsSpan(at, p.Length), seq++, g);
            at += p.Length;
        }

        // The extradata.
        byte[] newExtra;
        if (layout == Layout.B) newExtra = extra.ToArray();
        else
        {
            newExtra = new byte[LayoutAMiniheader + 4 * (1 + keptOffsets.Count)];
            extra[..LayoutAMiniheader].CopyTo(newExtra);
            float seconds = BinaryPrimitives.ReadSingleLittleEndian(extra[0x0c..]);
            double firstPage = (double)pages[headerPages].Granule / rate;
            if (Math.Abs(seconds - firstPage) < 1e-3)   // it held the first audio page's duration: now the first kept page's
                BinaryPrimitives.WriteSingleLittleEndian(newExtra.AsSpan(0x0c), (float)((double)(pages[k].Granule - baseGranule) / rate));
            BinaryPrimitives.WriteUInt32LittleEndian(newExtra.AsSpan(0x10), (uint)(4 * (1 + keptOffsets.Count)));
            for (int i = 0; i < keptOffsets.Count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(newExtra.AsSpan(LayoutAMiniheader + 4 * (i + 1)), keptOffsets[i]);
        }

        // Loops are byte offsets into the stream.
        long cutAt = pages[k].Offset;
        uint newLoopStart = loopStart, newLoopEnd = loopEnd;
        if (loopEnd != 0)
        {
            if (loopEnd == (uint)oggLength) newLoopEnd = (uint)newOggLength;
            else if (loopEnd <= cutAt) { newLoopStart = 0; newLoopEnd = 0; }
            else newLoopEnd = (uint)(loopEnd - removed);
            if (newLoopEnd != 0) newLoopStart = loopStart < cutAt ? 0 : (uint)(loopStart - removed);
        }
        else if (loopStart != 0) newLoopStart = loopStart < cutAt ? 0 : (uint)(loopStart - removed);

        // Stream size keeps its layout's relation to the Ogg length (layout B: 16 less).
        long newStream = (long)streamSize - oggLength + newOggLength;
        if (newStream < 0 || newStream > uint.MaxValue) return ScdCutResult.Fail(ScdCutError.Malformed);

        int newOggStart = entry + EntryHeaderSize + newExtra.Length;
        int fileLength = (newOggStart + newOggLength + 15) & ~15;
        var output = new byte[fileLength];
        d[..entry].CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0x10), (uint)fileLength);
        var oh = output.AsSpan(entry);
        h[..EntryHeaderSize].CopyTo(oh);
        BinaryPrimitives.WriteUInt32LittleEndian(oh, (uint)newStream);
        BinaryPrimitives.WriteUInt32LittleEndian(oh[16..], newLoopStart);
        BinaryPrimitives.WriteUInt32LittleEndian(oh[20..], newLoopEnd);
        BinaryPrimitives.WriteUInt32LittleEndian(oh[24..], (uint)newExtra.Length);
        newExtra.CopyTo(output, entry + EntryHeaderSize);
        newOgg.CopyTo(output, newOggStart);
        return new ScdCutResult(output, TimeSpan.FromSeconds((double)baseGranule / rate), ScdCutError.None);
    }

    // A: 0x20 miniheader (0..0x0b zero, f32 at 0x0c, u32 table size at 0x10, u32 0 at 0x14, zeros) + the table.
    // B: 880 bytes, u32 0x78 at 0x08, the identification packet at 0x10.
    private static Layout? Detect(ReadOnlySpan<byte> x)
    {
        if (x.Length == LayoutBSize && BinaryPrimitives.ReadUInt32LittleEndian(x[0x08..]) == 0x78 && x[0x10..].StartsWith("\x01vorbis"u8))
            return Layout.B;
        if (x.Length < LayoutAMiniheader + 4) return null;
        if (!Zero(x[..0x0c]) || !Zero(x[0x18..0x20]) || BinaryPrimitives.ReadUInt32LittleEndian(x[0x14..]) != 0) return null;
        uint tableSize = BinaryPrimitives.ReadUInt32LittleEndian(x[0x10..]);
        if (tableSize % 4 != 0 || tableSize != (uint)(x.Length - LayoutAMiniheader)) return null;
        return Layout.A;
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
