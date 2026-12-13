using PicklesPlayback.Audio;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The SCD parse headphone mode shares with seeking (docs/design/headphone-mode.md).</summary>
public class ScdEntryTests
{
    [Theory] // [AC-headphone-mode-7][EDGE-headphone-mode-12]
    [InlineData("magic", "NotScd")]
    [InlineData("short", "NotScd")]
    [InlineData("entries", "NotOneEntry")]
    [InlineData("codec", "NotVorbis")]
    [InlineData("version2", "Encrypted")]
    [InlineData("layout", "UnknownLayout")]
    [InlineData("truncated", "Malformed")]
    [InlineData("trailing", "Malformed")]
    public void TryFindOgg_RefusesLikeTheCutter(string kind, string expectedName)
    {
        var expected = Enum.Parse<ScdCutError>(expectedName);
        var f = ScdFixtures.Build(new ScdSpec());
        byte[] d = kind switch
        {
            "entries" => ScdFixtures.Build(new ScdSpec { Entries = 2 }).Data,
            "codec" => ScdFixtures.Build(new ScdSpec { Codec = 7 }).Data,
            "version2" => ScdFixtures.Build(new ScdSpec { VersionByte = 2 }).Data,
            "short" => f.Data[..0x30],
            "truncated" => f.Data[..(f.OggOffset + f.OggLength - 40)],
            "trailing" => [.. f.Data, .. new byte[32]],
            _ => (byte[])f.Data.Clone(),
        };
        if (kind == "magic") d[0] = (byte)'X';
        if (kind == "layout") d[f.EntryOffset + 0x20 + 0x14] = 4;
        Assert.False(ScdEntry.TryFindOgg(d, out _, out _, out var error));
        Assert.Equal(expected, error);
        // the cutter refuses the same files for the same reason
        Assert.Equal(expected, ScdCutter.Cut(d, TimeSpan.FromSeconds(1)).Error);
    }

    [Theory] // [AC-headphone-mode-7][EDGE-headphone-mode-12]
    [InlineData("A")]
    [InlineData("B")]
    public void TryFindOgg_LayoutsAB_ReturnsOggRange(string layoutName)
    {
        var layout = Enum.Parse<ScdLayout>(layoutName);
        var f = ScdFixtures.Build(new ScdSpec { Layout = layout });
        Assert.True(ScdEntry.TryFindOgg(f.Data, out int start, out int length, out var error));
        Assert.Equal(ScdCutError.None, error);
        Assert.Equal(f.OggOffset, start);
        Assert.Equal(f.OggLength, length);

        var (data, oggOffset, oggLength) = ScdFixtures.Wrap(VorbisFixture.Ogg(), layout);
        Assert.True(ScdEntry.TryFindOgg(data, out start, out length, out _));
        Assert.Equal(oggOffset, start);
        Assert.Equal(oggLength, length);
        Assert.Equal(layoutName, ScdEntry.Parse(data, out _)!.Layout.ToString());   // B stays B: 880-byte extradata
    }

    [Fact] // [EDGE-headphone-mode-12]
    public void TryFindOgg_Garbage_NeverThrows()
    {
        var rng = new Random(3);
        var f = ScdFixtures.Build(new ScdSpec());
        for (int i = 0; i < 300; i++)
        {
            var d = (byte[])f.Data.Clone();
            for (int k = 0; k < 6; k++) d[rng.Next(d.Length)] = (byte)rng.Next(256);
            ScdEntry.TryFindOgg(d, out _, out _, out _);   // any answer, never an exception
        }
    }
}
