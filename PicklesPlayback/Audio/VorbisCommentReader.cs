using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace PicklesPlayback.Audio;

/// <summary>How a tag read ended: tags found, none (or unusable), or a comment header over the size cap.</summary>
internal enum VorbisReadOutcome { Tagged, NoTags, OverCap }

/// <summary>
/// Reads the TITLE and ARTIST Vorbis comments the playlist editor writes into a song (docs/design/song-tags.md): from an
/// SCD (one Ogg Vorbis entry, layout A or B) or a plain Ogg, whole or only its start. Ported from the editor's
/// VorbisComments (second packet joined across pages, split at the first "="), with caps: the input is untrusted, every
/// length is checked against what is left, nothing is allocated from a length or a count it reads, and nothing throws.
/// Not NVorbis, which cuts a value at a later "=".
/// </summary>
internal static class VorbisCommentReader
{
    public const int FirstReadBytes = 64 * 1024;
    public const int MaxHeaderBytes = 1024 * 1024;
    public const int MaxPageBytes = 27 + 255 + 255 * 255;   // 65,307: the largest Ogg page
    public const int MaxReadBytes = 2 * 1024 * 1024;        // absolute ceiling, extradata included
    public const int MaxComments = 1000;
    public const int MaxValueBytes = 800;                   // 4 × the 200 characters shown

    /// <summary>
    /// The raw TITLE and ARTIST (first occurrence of each, any key case) from a song file's bytes. Tagged: a TITLE or
    /// ARTIST was found. <paramref name="wantBytes"/> &gt; <c>file.Length</c>: the data ran out first, and the file's first
    /// <paramref name="wantBytes"/> bytes (already capped) may answer; otherwise it is 0. Never throws.
    /// </summary>
    public static VorbisReadOutcome TryRead(ReadOnlySpan<byte> file, out string? title, out string? artist, out int wantBytes)
    {
        title = artist = null;
        wantBytes = 0;
        try { return Read(file, out title, out artist, out wantBytes); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            title = artist = null;   // a check missed: never out of here
            wantBytes = 0;
            return VorbisReadOutcome.NoTags;
        }
    }

    private static VorbisReadOutcome Read(ReadOnlySpan<byte> file, out string? title, out string? artist, out int wantBytes)
    {
        title = artist = null;
        wantBytes = 0;
        int oggStart;
        if (file.StartsWith("OggS"u8)) oggStart = 0;
        else if (file.StartsWith("SEDBSSCF"u8))
        {
            if (!ScdEntry.TryLocateOgg(file, out oggStart, out int need, out _))
            {
                // A header that needs more than the read ceiling is corrupt, not a big comment header.
                if (need > file.Length && need <= MaxReadBytes) wantBytes = (int)Math.Min((long)need + FirstReadBytes, MaxReadBytes);
                return VorbisReadOutcome.NoTags;
            }
        }
        else return VorbisReadOutcome.NoTags;

        int cap = (int)Math.Min((long)oggStart + MaxHeaderBytes + MaxPageBytes, MaxReadBytes);
        var ranges = new List<(int Start, int Length)>();   // packet 1's body ranges, not copied
        int packet = 0, packetLength = 0, pos = oggStart;
        uint serial = 0;
        bool first = true;
        while (true)
        {
            if (pos > file.Length - OggPage.HeaderSize) return More(file, file.Length, cap, out wantBytes);
            var h = file[pos..];
            if (!h.StartsWith("OggS"u8) || h[4] != 0) return VorbisReadOutcome.NoTags;   // not a version-0 page: corrupt
            int segments = h[26];
            if (segments > h.Length - OggPage.HeaderSize) return More(file, file.Length, cap, out wantBytes);
            var lacing = h.Slice(OggPage.HeaderSize, segments);
            int body = 0;
            foreach (byte l in lacing) body += l;
            long pageEnd = (long)pos + OggPage.HeaderSize + segments + body;
            if (pageEnd > file.Length) return More(file, pageEnd, cap, out wantBytes);

            uint pageSerial = BinaryPrimitives.ReadUInt32LittleEndian(h[14..]);
            if (first) { serial = pageSerial; first = false; }
            if (pageSerial == serial)
            {
                int at = pos + OggPage.HeaderSize + segments;
                foreach (byte l in lacing)
                {
                    if (packet == 1 && l > 0)
                    {
                        packetLength += l;
                        if (packetLength > MaxHeaderBytes) return VorbisReadOutcome.OverCap;
                        if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Length == at) ranges[^1] = (ranges[^1].Start, ranges[^1].Length + l);
                        else ranges.Add((at, l));
                    }
                    at += l;
                    if (l < 255 && ++packet == 2) return Comments(Assemble(file, ranges, packetLength), out title, out artist);
                }
            }
            pos = (int)pageEnd;
        }
    }

    // The data ran out at a page: ask for the bytes up to `need` (at least FirstReadBytes more), within the cap; when
    // that is already here, it's over. The caller reads exactly this much, so the cap holds for the file read too.
    private static VorbisReadOutcome More(ReadOnlySpan<byte> file, long need, int cap, out int wantBytes)
    {
        wantBytes = 0;
        if (file.Length >= cap) return VorbisReadOutcome.OverCap;
        wantBytes = (int)Math.Min(Math.Max(need, (long)file.Length + FirstReadBytes), cap);
        return VorbisReadOutcome.NoTags;
    }

    // Packet 1 in one piece: a slice when it lies in one page's body, otherwise one copy (≤ MaxHeaderBytes).
    private static ReadOnlySpan<byte> Assemble(ReadOnlySpan<byte> file, List<(int Start, int Length)> ranges, int length)
    {
        if (ranges.Count == 0) return ReadOnlySpan<byte>.Empty;
        if (ranges.Count == 1) return file.Slice(ranges[0].Start, ranges[0].Length);
        var p = new byte[length];
        int at = 0;
        foreach (var (start, len) in ranges)
        {
            file.Slice(start, len).CopyTo(p.AsSpan(at));
            at += len;
        }
        return p;
    }

    private static VorbisReadOutcome Comments(ReadOnlySpan<byte> p, out string? title, out string? artist)
    {
        title = artist = null;
        if (p.Length < 7 || p[0] != 3 || !p[1..].StartsWith("vorbis"u8)) return VorbisReadOutcome.NoTags;
        int at = 7;
        if (!TryLength(p, ref at, out int vendor)) return VorbisReadOutcome.NoTags;
        at += vendor;
        if (at > p.Length - 4) return VorbisReadOutcome.NoTags;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(p[at..]);
        at += 4;
        if (count > MaxComments) return VorbisReadOutcome.NoTags;
        ReadOnlySpan<byte> rawTitle = default, rawArtist = default;
        bool hasTitle = false, hasArtist = false;
        for (uint i = 0; i < count; i++)
        {
            if (!TryLength(p, ref at, out int len)) return VorbisReadOutcome.NoTags;   // every length is checked, found or not
            var entry = p.Slice(at, len);
            at += len;
            int eq = entry.IndexOf((byte)'=');
            if (eq <= 0) continue;   // no key: skipped, as the editor does
            var key = entry[..eq];
            if (!hasTitle && KeyIs(key, "TITLE"u8)) { rawTitle = entry[(eq + 1)..]; hasTitle = true; }
            else if (!hasArtist && KeyIs(key, "ARTIST"u8)) { rawArtist = entry[(eq + 1)..]; hasArtist = true; }
        }
        if (hasTitle) title = Decode(rawTitle);
        if (hasArtist) artist = Decode(rawArtist);
        return hasTitle || hasArtist ? VorbisReadOutcome.Tagged : VorbisReadOutcome.NoTags;
    }

    // A u32 length, then that many bytes must remain.
    private static bool TryLength(ReadOnlySpan<byte> p, ref int at, out int length)
    {
        length = 0;
        if (at > p.Length - 4) return false;
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(p[at..]);
        at += 4;
        if (v > (uint)(p.Length - at)) return false;
        length = (int)v;
        return true;
    }

    // ASCII case-insensitive, on the raw bytes: nothing is decoded to compare (a picture's bytes never are).
    private static bool KeyIs(ReadOnlySpan<byte> key, ReadOnlySpan<byte> upper)
    {
        if (key.Length != upper.Length) return false;
        for (int i = 0; i < key.Length; i++)
        {
            byte b = key[i];
            if (b is >= (byte)'a' and <= (byte)'z') b -= 32;
            if (b != upper[i]) return false;
        }
        return true;
    }

    /// <summary>At most <see cref="MaxValueBytes"/> bytes, cut back to a UTF-8 boundary (looking back at most 3 bytes).</summary>
    internal static string Decode(ReadOnlySpan<byte> value)
    {
        if (value.Length > MaxValueBytes)
        {
            int cut = MaxValueBytes;
            // The last byte that starts a character, within the last 4; a sequence it starts that doesn't fit goes.
            for (int i = cut - 1; i >= cut - 4; i--)
            {
                byte b = value[i];
                if ((b & 0xC0) == 0x80) continue;   // a continuation byte
                int seq = b < 0x80 ? 1 : b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
                if (cut - i < seq) cut = i;
                break;
            }
            value = value[..cut];   // no start found within 3 bytes back: invalid UTF-8, left to the decoder's replacement
        }
        return Encoding.UTF8.GetString(value);
    }
}
