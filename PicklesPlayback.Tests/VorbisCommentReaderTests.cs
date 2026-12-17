using System.Buffers.Binary;
using System.Text;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.OggTagFixtures;

namespace PicklesPlayback.Tests;

/// <summary>The song-tag reader (docs/design/song-tags.md): TITLE/ARTIST from an SCD or Ogg, capped, never throwing.</summary>
public class VorbisCommentReaderTests
{
    private static (VorbisReadOutcome Outcome, string? Title, string? Artist, int Want) Read(byte[] file)
    {
        var o = VorbisCommentReader.TryRead(file, out var t, out var a, out int want);
        return (o, t, a, want);
    }

    private static readonly string[] Editor = ["ENCODER=Pickles Playlist Editor", "LoopStart=0", "TITLE=Neon Rain", "ARTIST=Kai, Mio", "ALBUM=Night"];

    [Fact] // [AC-song-tags-1]
    public void TryRead_EditorLayoutAScd_TitleAndArtist()
    {
        var ogg = Retag(VorbisFixture.Ogg(), CommentPacket(Editor));
        using (var nv = new NVorbis.VorbisReader(new MemoryStream(ogg), closeOnDispose: true))
            Assert.Equal("Neon Rain", nv.Tags.Title);   // the fixture is real, decodable Vorbis
        var scd = ScdFixtures.Wrap(ogg, ScdLayout.A).Data;
        Assert.NotNull(ScdEntry.Parse(scd, out _));
        var r = Read(scd);
        Assert.Equal((VorbisReadOutcome.Tagged, "Neon Rain", "Kai, Mio"), (r.Outcome, r.Title, r.Artist));
    }

    [Fact] // [AC-song-tags-1]
    public void TryRead_LayoutBScd_TitleAndArtist()
    {
        var r = Read(ToneScd(ScdLayout.B, Editor));
        Assert.Equal((VorbisReadOutcome.Tagged, "Neon Rain", "Kai, Mio"), (r.Outcome, r.Title, r.Artist));
    }

    [Fact] // [EDGE-song-tags-1]
    public void TryRead_TitleOnly_ArtistNull()
    {
        var r = Read(ToneScd(ScdLayout.A, "TITLE=Solo"));
        Assert.Equal((VorbisReadOutcome.Tagged, "Solo", (string?)null), (r.Outcome, r.Title, r.Artist));
    }

    [Fact] // [EDGE-song-tags-2]
    public void TryRead_LowerAndMixedCaseKeys_Matched()
    {
        var r = Read(ToneScd(ScdLayout.A, "title=Low", "ArTiSt=Mixed"));
        Assert.Equal(("Low", "Mixed"), (r.Title, r.Artist));
    }

    [Fact] // [EDGE-song-tags-3]
    public void TryRead_ValueWithEquals_KeptWhole()
    {
        var r = Read(ToneScd(ScdLayout.A, "TITLE=a=b", "ARTIST==x="));
        Assert.Equal(("a=b", "=x="), (r.Title, r.Artist));
    }

    [Fact] // [EDGE-song-tags-4]
    public void TryRead_CommentSplitAcrossPages_Joined()
    {
        var comment = CommentPacket(["ENCODER=" + new string('e', 2000), "TITLE=Split", "ARTIST=Pages"]);
        foreach (int segs in new[] { 1, 2, 3, 7 })
        {
            var r = Read(Stream(comment, new OggTagLayout { MaxSegments = segs }));
            Assert.Equal((VorbisReadOutcome.Tagged, "Split", "Pages"), (r.Outcome, r.Title, r.Artist));
            r = Read(Scd(comment, new OggTagLayout { MaxSegments = segs }));
            Assert.Equal("Split", r.Title);
        }
    }

    [Fact] // [EDGE-song-tags-5]
    public void TryRead_PacketMultipleOf255_InPageAndAcrossPages()
    {
        var comment = PacketOfLength(255 * 4, "TITLE=Exact", "ARTIST=Multiple");
        Assert.Equal(1020, comment.Length);
        var inPage = Stream(comment);   // lacing 255,255,255,255,0 on one page
        Assert.Equal("Exact", Read(inPage).Title);
        var across = Stream(comment, new OggTagLayout { MaxSegments = 4 });   // the 0 lacing value opens the next page
        var pages = ScdFixtures.ReadPages(across);
        Assert.Equal(0, pages[2].Lacing[0]);
        Assert.True((pages[2].Flags & 1) != 0);
        var r = Read(across);
        Assert.Equal(("Exact", "Multiple"), (r.Title, r.Artist));
    }

    [Fact] // [EDGE-song-tags-6]
    public void TryRead_PictureBeforeTags_PrefixWantsPageEnd_WholeFinds()
    {
        var scd = Scd(CommentPacket([Picture(120_000), "TITLE=Art", "ARTIST=Cover"]));
        var info = ScdEntry.Parse(scd, out _)!;
        int cap = info.OggStart + VorbisCommentReader.MaxHeaderBytes + VorbisCommentReader.MaxPageBytes;
        var prefix = scd.AsSpan(0, VorbisCommentReader.FirstReadBytes).ToArray();
        var p = Read(prefix);
        Assert.Equal(VorbisReadOutcome.NoTags, p.Outcome);
        // the end of the page the prefix cut (read with the test's own page reader), at least 64 KB more, within the cap
        var cutPage = ScdFixtures.ReadPages(scd.AsSpan(info.OggStart, info.OggLength)).First(pg => info.OggStart + pg.Offset + pg.Length > prefix.Length);
        int pageEnd = info.OggStart + cutPage.Offset + cutPage.Length;
        Assert.Equal(Math.Min(Math.Max(pageEnd, prefix.Length + VorbisCommentReader.FirstReadBytes), cap), p.Want);
        var whole = Read(scd);
        Assert.Equal((VorbisReadOutcome.Tagged, "Art", "Cover"), (whole.Outcome, whole.Title, whole.Artist));
    }

    [Fact] // [EDGE-song-tags-7]
    public void TryRead_PlainOggFullPages_WantNeverPastCap()
    {
        // Full 65,307-byte pages after a 58-byte first page: 64 KB steps straddle the cap unless the reader holds them to it.
        var ogg = Stream(CommentPacket([Picture(VorbisCommentReader.MaxHeaderBytes + 100_000), "TITLE=Never"]));
        int cap = VorbisCommentReader.MaxHeaderBytes + VorbisCommentReader.MaxPageBytes;
        int have = VorbisCommentReader.FirstReadBytes;
        VorbisReadOutcome last = VorbisReadOutcome.NoTags;
        for (int i = 0; i < 100; i++)
        {
            var step = Read(ogg.AsSpan(0, have).ToArray());
            last = step.Outcome;
            if (step.Want <= have) break;
            Assert.True(step.Want <= cap, $"want {step.Want} > cap {cap}");
            Assert.True(step.Want >= have + VorbisCommentReader.FirstReadBytes || step.Want == cap, $"step {step.Want - have}");
            have = step.Want;
        }
        Assert.Equal(VorbisReadOutcome.OverCap, last);
        Assert.True(have <= cap);
    }

    [Fact] // [EDGE-song-tags-7]
    public void TryRead_HeaderOver1MB_OverCap_WantNeverPastCap()
    {
        var scd = Scd(CommentPacket([Picture(VorbisCommentReader.MaxHeaderBytes + 10_000), "TITLE=Never"]));
        int oggStart = ScdEntry.Parse(scd, out _)!.OggStart;
        int cap = oggStart + VorbisCommentReader.MaxHeaderBytes + VorbisCommentReader.MaxPageBytes;
        var r = Read(scd);
        Assert.Equal(VorbisReadOutcome.OverCap, r.Outcome);
        Assert.Null(r.Title);
        // Growing as asked never asks past the cap.
        int have = VorbisCommentReader.FirstReadBytes;
        for (int i = 0; i < 100; i++)
        {
            var step = Read(scd.AsSpan(0, Math.Min(have, scd.Length)).ToArray());
            if (step.Want <= have) { Assert.Equal(VorbisReadOutcome.OverCap, step.Outcome); break; }
            Assert.True(step.Want <= cap, $"want {step.Want} > cap {cap}");
            have = step.Want;
        }
    }

    public static TheoryData<int> Cuts() => new() { 1, 4, 8, 30, 0x40, 0x70, 0x90, 200, 400, 600, 900, 1200 };

    [Theory] // [EDGE-song-tags-8]
    [MemberData(nameof(Cuts))]
    public void TryRead_TruncatedOrCorrupt_NoTagsNoThrow(int cut)
    {
        var scd = Scd(CommentPacket(["ENCODER=" + new string('e', 600), "TITLE=Cut"]));
        var r = Read(scd.AsSpan(0, Math.Min(cut, scd.Length)).ToArray());   // read as if it were the whole file
        Assert.NotEqual(VorbisReadOutcome.Tagged, r.Outcome);
        var rng = new Random(11);
        for (int i = 0; i < 200; i++)
        {
            var junk = new byte[rng.Next(1, 3000)];
            rng.NextBytes(junk);
            if (i % 3 == 0) "OggS"u8.CopyTo(junk);
            if (i % 3 == 1 && junk.Length >= 8) "SEDBSSCF"u8.CopyTo(junk);
            var j = Read(junk);
            Assert.NotEqual(VorbisReadOutcome.Tagged, j.Outcome);
        }
        var bad = Stream(CommentPacket(["TITLE=Version"]));
        bad[4] = 1;   // an Ogg version other than 0
        Assert.Equal(VorbisReadOutcome.NoTags, Read(bad).Outcome);
    }

    [Fact] // [EDGE-song-tags-9]
    public void TryRead_LengthPastEnd_NoTags()
    {
        // vendor length past the packet
        var p = CommentPacket(["TITLE=x"]);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(7), (uint)p.Length);
        Assert.Equal(VorbisReadOutcome.NoTags, Read(Stream(p)).Outcome);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(7), 0xFFFFFFF0);   // over int.MaxValue
        Assert.Equal(VorbisReadOutcome.NoTags, Read(Stream(p)).Outcome);
        // an entry length past the packet, after a good TITLE: every length is checked
        var q = CommentPacketRaw([Encoding.UTF8.GetBytes("TITLE=ok"), Encoding.UTF8.GetBytes("ARTIST=y")]);
        int last = q.Length - 1 - "ARTIST=y".Length - 4;
        BinaryPrimitives.WriteUInt32LittleEndian(q.AsSpan(last), 5000);
        Assert.Equal(VorbisReadOutcome.NoTags, Read(Stream(q)).Outcome);
        BinaryPrimitives.WriteUInt32LittleEndian(q.AsSpan(last), 0x80000001);
        Assert.Equal(VorbisReadOutcome.NoTags, Read(Stream(q)).Outcome);
    }

    [Fact] // [EDGE-song-tags-10]
    public void TryRead_HugeCommentCount_NoTags_SmallAllocation()
    {
        foreach (uint count in new uint[] { 1001, 0xFFFFFFFF })
        {
            var file = Stream(CommentPacket(["TITLE=x"], count: count));
            long before = GC.GetAllocatedBytesForCurrentThread();
            var r = Read(file);
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(VorbisReadOutcome.NoTags, r.Outcome);
            Assert.True(used < 2 * 1024 * 1024, $"{used} bytes");
        }
        Assert.Equal(VorbisReadOutcome.Tagged, Read(Stream(CommentPacket(Enumerable.Repeat("K=v", 999).Append("TITLE=x")))).Outcome);
    }

    [Fact] // [EDGE-song-tags-11]
    public void TryRead_NonVorbisSecondPacket_NoTags()
    {
        var opus = Encoding.ASCII.GetBytes("OpusTags").Concat(new byte[12]).ToArray();
        Assert.Equal(VorbisReadOutcome.NoTags, Read(Stream(opus)).Outcome);
        var wrongType = CommentPacket(["TITLE=x"]);
        wrongType[0] = 5;
        Assert.Equal(VorbisReadOutcome.NoTags, Read(Stream(wrongType)).Outcome);
        // only the identification packet: the stream ends before a second one
        var one = Stream(CommentPacket(["TITLE=x"]));
        var first = ScdFixtures.ReadPages(one)[0].Raw;
        Assert.Equal(VorbisReadOutcome.NoTags, Read(first).Outcome);
    }

    [Fact] // [EDGE-song-tags-12]
    public void TryRead_AdpcmMultiEntryEncryptedUnknownLayout_NoTags()
    {
        foreach (var spec in new[] { new ScdSpec { Codec = 0x0C }, new ScdSpec { Entries = 2 }, new ScdSpec { VersionByte = 2 } })
            Assert.Equal(VorbisReadOutcome.NoTags, Read(ScdFixtures.Build(spec).Data).Outcome);
        var unknown = ToneScd(ScdLayout.A, "TITLE=x");
        int entry = (int)BinaryPrimitives.ReadUInt32LittleEndian(unknown.AsSpan(0x60));
        unknown[entry + 0x20 + 0x18] = 9;   // breaks layout A's zero run
        Assert.Equal(VorbisReadOutcome.NoTags, Read(unknown).Outcome);
        Assert.Equal(VorbisReadOutcome.NoTags, Read(Encoding.ASCII.GetBytes("RIFF....WAVEfmt ")).Outcome);
    }

    [Fact] // [EDGE-song-tags-15]
    public void TryRead_RepeatedKey_FirstWins()
    {
        var r = Read(ToneScd(ScdLayout.A, "TITLE=First", "ARTIST=One", "TITLE=Second", "ARTIST=Two"));
        Assert.Equal(("First", "One"), (r.Title, r.Artist));
    }

    [Fact] // [EDGE-song-tags-18]
    public void TryRead_LongMultibyteValue_CutAtUtf8Boundary_NoReplacementChar()
    {
        string korean = string.Concat(Enumerable.Repeat("한", 400));   // 3 bytes each: 1,200 bytes
        var r = Read(ToneScd(ScdLayout.A, "TITLE=" + korean));
        Assert.Equal(266, r.Title!.Length);   // 798 bytes: 800 backed up to a boundary
        Assert.DoesNotContain('\uFFFD', r.Title!);
        string emoji = "a" + string.Concat(Enumerable.Repeat("😀", 300));   // 1 + 4n bytes
        var e = Read(ToneScd(ScdLayout.A, "TITLE=" + emoji));
        Assert.DoesNotContain('\uFFFD', e.Title!);
        Assert.True(Encoding.UTF8.GetByteCount(e.Title!) <= VorbisCommentReader.MaxValueBytes);
        // invalid UTF-8: only continuation bytes. The back-up stops after 3; the decoder replaces them.
        var bad = Enumerable.Repeat((byte)0x80, 2000).ToArray();
        var file = Stream(CommentPacketRaw([Encoding.ASCII.GetBytes("TITLE=").Concat(bad).ToArray()]));
        var b = Read(file);
        Assert.Equal(VorbisReadOutcome.Tagged, b.Outcome);
        Assert.Equal(VorbisCommentReader.MaxValueBytes, b.Title!.Length);   // no back-up past 3 bytes: 800 replaced bytes
        Assert.All(b.Title, c => Assert.Equal('\uFFFD', c));
        Assert.True(SongTags.From(b.Title, null)!.Title.Length <= SongTags.MaxChars);
    }

    [Fact] // [EDGE-song-tags-22]
    public void TryRead_PlainOgg_TitleAndArtist()
    {
        var r = Read(Retag(VorbisFixture.Ogg(), CommentPacket(Editor)));
        Assert.Equal((VorbisReadOutcome.Tagged, "Neon Rain", "Kai, Mio"), (r.Outcome, r.Title, r.Artist));
        Assert.Equal(VorbisReadOutcome.NoTags, Read(VorbisFixture.Ogg()).Outcome);   // the committed tone has ENCODER only
    }

    [Fact] // [EDGE-song-tags-23]
    public void TryRead_OtherSerialPagesInterleaved_FirstStreamOnly()
    {
        var comment = CommentPacket(["ENCODER=" + new string('e', 1000), "TITLE=Ours"]);
        var r = Read(Stream(comment, new OggTagLayout { MaxSegments = 2, ForeignBefore = [0, 1, 2] }));
        Assert.Equal("Ours", r.Title);
    }

    [Fact] // [EDGE-song-tags-31]
    public void TryRead_EmptyKeyOrNoEquals_SkippedLaterEntriesRead()
    {
        var r = Read(ToneScd(ScdLayout.A, "=TITLE", "=value", "NOEQUALS", "", "TITLE=Real", "ARTIST=Later"));
        Assert.Equal(("Real", "Later"), (r.Title, r.Artist));
    }

    [Fact] // [EDGE-song-tags-32]
    public void TryLocateOgg_ShortPrefix_NeedBytesNotMalformed_WholeFileParseUnchanged()
    {
        foreach (var layout in new[] { ScdLayout.A, ScdLayout.B })
        {
            var scd = ToneScd(layout, "TITLE=x");
            var info = ScdEntry.Parse(scd, out _)!;
            Assert.True(ScdEntry.TryLocateOgg(scd, out int oggStart, out int need, out var err));
            Assert.Equal((info.OggStart, 0, ScdCutError.None), (oggStart, need, err));
            // a prefix that ends inside the extradata asks for more; Parse of that same buffer as a whole file is Malformed
            var cut = scd.AsSpan(0, info.OggStart - 4).ToArray();
            Assert.False(ScdEntry.TryLocateOgg(cut, out _, out need, out err));
            Assert.Equal(ScdCutError.None, err);
            Assert.True(need > cut.Length);
            Assert.Null(ScdEntry.Parse(cut, out var parseErr));
            Assert.Equal(ScdCutError.Malformed, parseErr);
            var r = Read(cut);
            Assert.Equal(VorbisReadOutcome.NoTags, r.Outcome);
            Assert.True(r.Want >= need);
        }
        var tiny = "SEDBSSCF\0\0\0\0"u8.ToArray();
        Assert.False(ScdEntry.TryLocateOgg(tiny, out _, out int n, out var e));
        Assert.Equal((0x40, ScdCutError.None), (n, e));
        Assert.Null(ScdEntry.Parse(tiny, out var pe));
        Assert.Equal(ScdCutError.NotScd, pe);
        // A header that would need more than the read ceiling is corrupt: no tags, nothing asked.
        var huge = ToneScd(ScdLayout.A, "TITLE=x");
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(0x60), 0x7FFF0000);
        var h = Read(huge);
        Assert.Equal((VorbisReadOutcome.NoTags, 0), (h.Outcome, h.Want));
        // An entry offset whose end is past int range: corrupt, never a size to read.
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(0x60), 0xFFFFFFF0);
        Assert.False(ScdEntry.TryLocateOgg(huge, out _, out int over, out var overErr));
        Assert.Equal((0, ScdCutError.Malformed), (over, overErr));
        Assert.Equal((VorbisReadOutcome.NoTags, 0), (Read(huge).Outcome, Read(huge).Want));
    }
}
