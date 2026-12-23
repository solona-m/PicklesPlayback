using System.Buffers.Binary;
using PicklesPlayback.Audio;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class ScdCutterTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static (ScdCutResult Result, ScdFixtures.Parsed Out, List<TestPage> Pages) CutOk(ScdFixture f, double seconds)
    {
        var r = ScdCutter.Cut(f.Data, S(seconds));
        Assert.Equal(ScdCutError.None, r.Error);
        Assert.NotNull(r.Data);
        var parsed = ScdFixtures.Parse(r.Data!);
        return (r, parsed, ScdFixtures.ReadPages(parsed.Ogg));
    }

    [Theory] // [EDGE-song-seek-17]
    [InlineData("A")]
    [InlineData("B")]
    public void ScdCutter_Output_ValidPagesSequentialCrcsGranulesRebased_SizesConsistent(string layoutName)
    {
        var layout = Enum.Parse<ScdLayout>(layoutName);
        var f = ScdFixtures.Build(new ScdSpec { Layout = layout });
        var inPages = ScdFixtures.ReadPages(f.Data.AsSpan(f.OggOffset, f.OggLength));
        var (r, o, pages) = CutOk(f, 1.05);   // page 10 starts at 1.0 s, page 11 at 1.1 s

        Assert.Equal(S(1.0), r.Start);
        Assert.Equal((uint)r.Data!.Length, o.FileSize);
        Assert.Equal(0, r.Data.Length % 16);
        Assert.InRange(o.Padding, 0, 15);
        Assert.Equal(f.Data.AsSpan(0, f.EntryOffset).ToArray()[..0x10], r.Data.AsSpan(0, 0x10).ToArray());   // the header before the size is untouched
        Assert.Equal(f.Data.AsSpan(0x14, f.EntryOffset - 0x14).ToArray(), r.Data.AsSpan(0x14, f.EntryOffset - 0x14).ToArray());
        int diff = layout == ScdLayout.A ? 0 : -16;
        Assert.Equal((uint)(o.Ogg.Length + diff), o.StreamSize);
        Assert.Equal((2, 44100, 6), (o.Channels, o.Rate, o.Codec));

        // header pages identical; then audio pages 10..19
        Assert.Equal(f.HeaderPages + 10, pages.Count);
        for (int i = 0; i < f.HeaderPages; i++) Assert.Equal(inPages[i].Raw, pages[i].Raw);
        for (int i = 0; i < pages.Count; i++)
        {
            Assert.Equal((uint)i, pages[i].Sequence);
            Assert.Equal(ScdFixtures.BitwiseCrc(pages[i].Raw), pages[i].Crc);
            Assert.Equal(inPages[0].Serial, pages[i].Serial);
        }
        for (int j = 0; j < 10; j++)
        {
            var src = inPages[f.HeaderPages + 10 + j];
            var dst = pages[f.HeaderPages + j];
            Assert.Equal(src.Body, dst.Body);
            Assert.Equal(src.Lacing, dst.Lacing);
            Assert.Equal(src.Flags, dst.Flags);
            Assert.Equal(src.Granule - 44100, dst.Granule);   // base = granule of page 9 = 10 · 4410
        }
    }

    [Fact] // [EDGE-song-seek-17]
    public void ScdCutter_LayoutA_TableRebuilt_StreamSizeEqualsOgg()
    {
        var f = ScdFixtures.Build(new ScdSpec { Layout = ScdLayout.A, SparseTable = true });
        var (_, o, pages) = CutOk(f, 0.75);   // page 7
        Assert.Equal((uint)o.Ogg.Length, o.StreamSize);
        var x = o.Extradata;
        Assert.Equal(new byte[12], x[..12]);
        uint tableSize = BinaryPrimitives.ReadUInt32LittleEndian(x.AsSpan(0x10));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(x.AsSpan(0x14)));
        Assert.Equal(new byte[8], x[0x18..0x20]);
        Assert.Equal(0x20 + (int)tableSize, x.Length);
        var table = Enumerable.Range(0, (int)tableSize / 4).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(x.AsSpan(0x20 + 4 * i))).ToArray();
        var expected = new[] { 0u }.Concat(pages.Skip(f.HeaderPages).Select(p => (uint)p.Offset)).ToArray();
        Assert.Equal(expected, table);   // [0, every kept audio page]
        Assert.Equal(0.1f, BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(0x0c)), 4);   // the first kept page's duration
    }

    [Fact] // [EDGE-song-seek-48]
    public void ScdCutter_LayoutA_MiniheaderSecondsKeptWhenItWasntTheFirstPageDuration()
    {
        // first page lasts 0.1 s; three real files store something else there (0.1 when pages last 0.083 s)
        var odd = ScdFixtures.Build(new ScdSpec { Layout = ScdLayout.A, SamplesPerPage = 3648, MiniheaderSeconds = 0.1f });
        var (_, o1, _) = CutOk(odd, 1.0);
        Assert.Equal(0.1f, BinaryPrimitives.ReadSingleLittleEndian(o1.Extradata.AsSpan(0x0c)));

        // when it was the first page's duration, it becomes the first kept page's (pages here vary: 0.1 s each, so check another length)
        var normal = ScdFixtures.Build(new ScdSpec { Layout = ScdLayout.A, SamplesPerPage = 3648 });
        var (_, o2, _) = CutOk(normal, 1.0);
        Assert.Equal(3648f / 44100, BinaryPrimitives.ReadSingleLittleEndian(o2.Extradata.AsSpan(0x0c)), 5);
    }

    [Fact] // [EDGE-song-seek-48]
    public void ScdCutter_LayoutA_0x0cRewrittenOnlyWhenItMatchedFirstPageDuration()
    {
        // the first audio page is short (2000 samples), the rest 0.1 s: a rewrite and a kept value differ
        var matched = ScdFixtures.Build(new ScdSpec { Layout = ScdLayout.A, FirstPageSamples = 2000 });
        Assert.Equal(2000f / 44100, BinaryPrimitives.ReadSingleLittleEndian(matched.Extradata.AsSpan(0x0c)), 6);
        var (_, o1, _) = CutOk(matched, 1.0);
        Assert.Equal(0.1f, BinaryPrimitives.ReadSingleLittleEndian(o1.Extradata.AsSpan(0x0c)), 5);   // the first kept page's

        var odd = ScdFixtures.Build(new ScdSpec { Layout = ScdLayout.A, FirstPageSamples = 2000, MiniheaderSeconds = 0.25f });
        var (_, o2, _) = CutOk(odd, 1.0);
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(o2.Extradata.AsSpan(0x0c)));   // not the first page's: kept
    }

    [Fact] // [EDGE-song-seek-17]
    public void ScdCutter_LayoutB_ExtradataVerbatim_StreamSizeOggMinus16()
    {
        var f = ScdFixtures.Build(new ScdSpec { Layout = ScdLayout.B });
        var (_, o, _) = CutOk(f, 0.75);
        Assert.Equal(f.Extradata, o.Extradata);
        Assert.Equal((uint)o.Ogg.Length - 16, o.StreamSize);
        Assert.Equal(0u, o.LoopStart);
        Assert.Equal((uint)o.Ogg.Length, o.LoopEnd);   // looped the whole song: still loops the whole remainder
    }

    [Fact] // [EDGE-song-seek-14]
    public void ScdCutter_ContinuedPage_StepsBackToFreshPage_StartReported()
    {
        // page 9 ends with an open packet, so page 10 starts with a continued one: a cut aimed at page 10 starts at page 9
        var f = ScdFixtures.Build(new ScdSpec { OpenEnd = [9] });
        var (r, _, pages) = CutOk(f, 1.05);
        Assert.Equal(S(0.9), r.Start);
        Assert.Equal(0, pages[f.HeaderPages].Flags & 1);
        Assert.Equal(4410, pages[f.HeaderPages].Granule);

        // a page with no granule (only a packet's middle) and the page after it are never cut points
        var g = ScdFixtures.Build(new ScdSpec { OpenEnd = [8], PureContinuation = [9] });
        var (r2, _, pages2) = CutOk(g, 1.05);
        Assert.Equal(S(0.8), r2.Start);
        Assert.Contains(pages2, p => p.Granule == -1);   // -1 stays -1
    }

    [Fact] // [EDGE-song-seek-15]
    public void ScdCutter_TargetInFirstAudioPage_StartZero()
    {
        var f = ScdFixtures.Build(new ScdSpec());
        var inPages = ScdFixtures.ReadPages(f.Data.AsSpan(f.OggOffset, f.OggLength));
        var (r, o, pages) = CutOk(f, 0.05);
        Assert.Equal(TimeSpan.Zero, r.Start);
        Assert.Equal(inPages.Count, pages.Count);
        Assert.Equal(f.OggLength, o.Ogg.Length);
    }

    [Fact] // [EDGE-song-seek-16]
    public void ScdCutter_LoopsRebasedOrCleared()
    {
        var probe = ScdFixtures.Build(new ScdSpec());
        int cutAt = probe.PageOffsets[probe.HeaderPages + 10];   // the cut's first audio page, as an Ogg offset
        int removed = cutAt - probe.PageOffsets[probe.HeaderPages];

        // loop start before the cut → 0; a loop end inside the remainder moves back by the bytes removed
        var f = ScdFixtures.Build(new ScdSpec { LoopStart = 100, LoopEnd = (uint)(cutAt + 500) });
        var (_, o, _) = CutOk(f, 1.05);
        Assert.Equal(0u, o.LoopStart);
        Assert.Equal((uint)(cutAt + 500 - removed), o.LoopEnd);

        // a loop start after the cut moves back too
        var g = ScdFixtures.Build(new ScdSpec { LoopStart = (uint)(cutAt + 200), LoopEnd = (uint)(cutAt + 500) });
        var (_, o2, _) = CutOk(g, 1.05);
        Assert.Equal((uint)(cutAt + 200 - removed), o2.LoopStart);

        // a loop end at or before the cut clears both
        var h = ScdFixtures.Build(new ScdSpec { LoopStart = 0, LoopEnd = (uint)cutAt });
        var (_, o3, _) = CutOk(h, 1.05);
        Assert.Equal((0u, 0u), (o3.LoopStart, o3.LoopEnd));

        // a loop end at the old Ogg length becomes the new length
        var k = ScdFixtures.Build(new ScdSpec { LoopStart = 0, LoopEnd = (uint)probe.OggLength });
        var (_, o4, _) = CutOk(k, 1.05);
        Assert.Equal((uint)o4.Ogg.Length, o4.LoopEnd);
    }

    [Theory] // [EDGE-song-seek-3]
    [InlineData(2.0)]
    [InlineData(5.0)]
    public void ScdCutter_PastEnd(double seconds)
    {
        var f = ScdFixtures.Build(new ScdSpec());   // 20 pages of 0.1 s: 2.0 s in all
        var r = ScdCutter.Cut(f.Data, S(seconds));
        Assert.Equal(ScdCutError.PastEnd, r.Error);
        Assert.Null(r.Data);
        Assert.Equal(S(2.0), r.Length);   // where a jump this far lands is counted from it
        Assert.Equal(S(2.0), ScdCutter.Cut(f.Data, S(0.5)).Length);
    }

    [Fact] // [EDGE-song-seek-3]
    public void ScdCutter_LastPage_StillCuts()
    {
        var f = ScdFixtures.Build(new ScdSpec());
        var (r, _, pages) = CutOk(f, 1.95);
        Assert.Equal(S(1.9), r.Start);
        Assert.Equal(f.HeaderPages + 1, pages.Count);
        Assert.Equal(4, pages[^1].Flags & 4);   // EOS kept
    }

    [Theory] // [AC-song-seek-5][EDGE-song-seek-9]
    [InlineData("magic", "NotScd")]
    [InlineData("entries", "NotOneEntry")]
    [InlineData("codec", "NotVorbis")]
    [InlineData("version2", "Encrypted")]
    [InlineData("version3B", "Encrypted")]
    [InlineData("layout", "UnknownLayout")]
    public void ScdCutter_Unsupported_EachReason(string kind, string expectedName)
    {
        var expected = Enum.Parse<ScdCutError>(expectedName);
        byte[] d = kind switch
        {
            "entries" => ScdFixtures.Build(new ScdSpec { Entries = 5 }).Data,
            "codec" => ScdFixtures.Build(new ScdSpec { Codec = 12 }).Data,
            "version2" => ScdFixtures.Build(new ScdSpec { VersionByte = 2 }).Data,
            "version3B" => ScdFixtures.Build(new ScdSpec { Layout = ScdLayout.B, VersionByte = 3 }).Data,
            _ => ScdFixtures.Build(new ScdSpec()).Data,
        };
        if (kind == "magic") d[0] = (byte)'X';
        if (kind == "layout")
        {
            var f = ScdFixtures.Build(new ScdSpec());
            d = f.Data;
            d[f.EntryOffset + 0x20 + 0x14] = 4;   // a Vorbis-header size layout A never has
        }
        var r = ScdCutter.Cut(d, S(1.0));
        Assert.Equal(expected, r.Error);
        Assert.Null(r.Data);
    }

    [Fact] // [EDGE-song-seek-10]
    public void ScdCutter_Malformed_NeverThrows()
    {
        foreach (var layout in new[] { ScdLayout.A, ScdLayout.B })
        {
            var f = ScdFixtures.Build(new ScdSpec { Layout = layout, AudioPages = 6 });
            // every truncation
            for (int n = 0; n < f.Data.Length; n += 7)
            {
                var r = ScdCutter.Cut(f.Data.AsSpan(0, n), S(0.35));
                Assert.True(r.Error != ScdCutError.None || r.Data != null);
            }
            Assert.Equal(ScdCutError.None, ScdCutter.Cut(f.Data, S(0.35)).Error);

            // hostile fields
            void Hostile(int offset, uint value)
            {
                var d = (byte[])f.Data.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(offset), value);
                var r = ScdCutter.Cut(d, S(0.35));
                Assert.True(r.Error != ScdCutError.None || r.Data != null);
            }
            Hostile(0x3c, uint.MaxValue);                    // offset table past the end
            Hostile(0x60, 0x7FFFFFF0);                       // entry past the end
            Hostile(f.EntryOffset + 24, uint.MaxValue);      // extradata size overflows
            Hostile(f.EntryOffset + 0x20 + 0x10, 0xFFFFFFF0); // seek table size overflows (layout A)
            Hostile(f.OggOffset, 0);                         // no OggS
            var lace = (byte[])f.Data.Clone();
            lace[f.OggOffset + 26] = 255;                    // a lacing table running past the end of the page data
            Assert.NotEqual(ScdCutError.None, ScdCutter.Cut(lace, S(0.35)).Error);

            // seeded random mutations
            var rng = new Random(1234 + (int)layout);
            for (int i = 0; i < 2000; i++)
            {
                var d = (byte[])f.Data.Clone();
                int edits = rng.Next(1, 6);
                for (int e = 0; e < edits; e++) d[rng.Next(d.Length)] = (byte)rng.Next(256);
                var r = ScdCutter.Cut(d, S(rng.NextDouble() * 0.7));
                Assert.True(r.Error != ScdCutError.None || r.Data != null);
            }
        }
    }

    [Fact] // [EDGE-song-seek-10]
    public void ScdCutter_HeaderPacketsIncomplete_Malformed()
    {
        var f = ScdFixtures.Build(new ScdSpec { AudioPages = 3 });
        var d = f.Data.AsSpan(0, f.OggOffset + f.PageOffsets[1]).ToArray();   // only the identification page
        Assert.NotEqual(ScdCutError.None, ScdCutter.Cut(d, S(0.05)).Error);
    }
}
