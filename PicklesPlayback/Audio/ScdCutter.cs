using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace PicklesPlayback.Audio;

/// <summary>Why a cut wasn't made. Everything but <see cref="PastEnd"/> means the file can't be cut at all.</summary>
internal enum ScdCutError { None, NotScd, NotOneEntry, NotVorbis, Encrypted, UnknownLayout, Malformed, PastEnd }

/// <summary>A cut: the new file, and where in the song it really starts (at or a little before the asked point).</summary>
internal readonly record struct ScdCutResult(byte[]? Data, TimeSpan Start, ScdCutError Error)
{
    /// <summary>How long the audio really is; known for a cut and for <see cref="ScdCutError.PastEnd"/>.</summary>
    public TimeSpan Length { get; init; }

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
    private const int EntryHeaderSize = ScdEntry.EntryHeaderSize;
    private const int LayoutAMiniheader = 0x20;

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
        // The header, entry, layout and Ogg page checks are shared with headphone mode (ScdEntry).
        if (ScdEntry.Parse(d, out var parseError) is not { } info) return ScdCutResult.Fail(parseError);
        int entry = info.Entry;
        var h = d[entry..];
        uint streamSize = info.StreamSize;
        int rate = info.Rate;
        uint loopStart = info.LoopStart;
        uint loopEnd = info.LoopEnd;
        var extra = d.Slice(info.ExtraStart, info.ExtraSize);
        var layout = info.Layout;
        var ogg = d[info.OggStart..];
        var pages = info.Pages;
        int oggLength = info.OggLength;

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
        var length = TimeSpan.FromSeconds((double)Math.Max(0, total) / rate);
        if (total <= 0 || target >= total) return ScdCutResult.Fail(ScdCutError.PastEnd) with { Length = length };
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
        if (layout == ScdExtradataLayout.B) newExtra = extra.ToArray();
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
        return new ScdCutResult(output, TimeSpan.FromSeconds((double)baseGranule / rate), ScdCutError.None) { Length = length };
    }
}
