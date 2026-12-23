using PicklesPlayback.Library;
using Xunit;

namespace PicklesPlayback.Tests;

// [AC-playback-plugin-2][EDGE-playback-plugin-8][EDGE-playback-plugin-9][EDGE-playback-plugin-10][EDGE-playback-plugin-11][EDGE-playback-plugin-38]
public class SongNameParserTests
{
    [Fact]
    public void RealPicklesName_FastCar()
    {
        var p = SongNameParser.Parse("Fast car - Jonas Blue feat. Dakota ( Iaco remix ) (126 BPM) [11B A] (00:02:51)");
        Assert.Equal("Fast car - Jonas Blue feat. Dakota ( Iaco remix )", p.Base);
        Assert.Equal("Fast car", p.Primary);
        Assert.Equal("Jonas Blue feat. Dakota ( Iaco remix )", p.Rest);
        Assert.Equal(126, p.Bpm);
        Assert.Equal("11B", p.CamelotCode);
        Assert.Equal("A", p.KeyName);
        Assert.Equal(new TimeSpan(0, 2, 51), p.Length);
    }

    [Fact]
    public void RealPicklesName_Paramore_MultipleSegments()
    {
        var p = SongNameParser.Parse("PARAMORE x WILLIAM BLACK - STILL INTO YOU x BUTTERFLIES (PVNDVMONIUM Mashup)_1531226431 - pvndvmonium (93 BPM) [2B F#] (00:03:40)");
        Assert.Equal(3, p.Segments.Count);
        Assert.Equal("PARAMORE x WILLIAM BLACK", p.Primary);
        Assert.Equal("pvndvmonium", p.Segments[2]);
        Assert.Equal(93, p.Bpm);
        Assert.Equal("2B", p.CamelotCode);
        Assert.Equal(new TimeSpan(0, 3, 40), p.Length);
    }

    [Fact]
    public void RealPicklesName_EnDashIsNotASplit()
    {
        var p = SongNameParser.Parse("Total Eclipse of the Heart – Bonnie Tyler Remix Style_2358902819 - Junior DJ (129 BPM) [1A G#m] (00:04:55)");
        Assert.Equal(2, p.Segments.Count);
        Assert.Equal("Total Eclipse of the Heart – Bonnie Tyler Remix Style_2358902819", p.Primary);
        Assert.Equal("1A", p.CamelotCode);
        Assert.Equal(new TimeSpan(0, 4, 55), p.Length);
    }

    [Fact]
    public void ArtistFirstName_TaylorSwift()
    {
        var p = SongNameParser.Parse("Taylor Swift - You Belong With Me (130 BPM) [6B A#] (00:03:52)");
        Assert.Equal("Taylor Swift", p.Primary);
        Assert.Equal("You Belong With Me", p.Rest);
    }

    [Fact]
    public void EnDashOnly_SingleSegment()
    {
        var p = SongNameParser.Parse("Song – Artist");
        Assert.Single(p.Segments);
        Assert.Equal("", p.Rest);
    }

    [Theory]
    [InlineData("Song [Am]", "8A", "Am")]
    [InlineData("Song [11A]", "11A", "F#m")]
    [InlineData("Song [8A Am]", "8A", "Am")]
    [InlineData("Song [3B C# Major]", "3B", "C# Major")]
    public void KeySpellings(string name, string code, string key)
    {
        var p = SongNameParser.Parse(name);
        Assert.Equal(code, p.CamelotCode);
        Assert.Equal(key, p.KeyName);
        Assert.Equal("Song", p.Base);
    }

    [Theory] // [AC-cue-issues-26]
    [InlineData("Song [8a]", "8A", null, null)]
    [InlineData("Song [8A] (120 BPM)", "8A", 120, null)]
    [InlineData("Song (120 BPM) [E5]", null, 120, 5)]
    [InlineData("Song (00:03:00) [e5] [12b Db] (99 BPM)", "12B", 99, 5)]
    public void LowercaseAndAnyOrder(string name, string? code, int? bpm, int? energy)
    {
        var p = SongNameParser.Parse(name);
        Assert.Equal(("Song", code, bpm, energy), (p.Base, p.CamelotCode, p.Bpm, p.Energy));
    }

    [Theory] // [EDGE-cue-issues-29]
    [InlineData("Song [8A] [9A]", "Song [8A]")]
    [InlineData("Song (100 BPM) [8A] (120 BPM)", "Song (100 BPM)")]
    [InlineData("Song [E5] [Remix] (120 BPM)", "Song [E5] [Remix]")]
    public void RepeatedOrUnknownTag_StaysInBase(string name, string expected) => Assert.Equal(expected, SongNameParser.Parse(name).Base);

    [Fact]
    public void ExplicitCodeWinsOverDisagreeingName()
    {
        var p = SongNameParser.Parse("Song [5A Am]");
        Assert.Equal("5A", p.CamelotCode);
    }

    [Fact]
    public void NonKeyBracket_StaysInBase_NoKeyNoBpm()
    {
        var p = SongNameParser.Parse("Song [Remix] (00:03:00)");
        Assert.Null(p.CamelotCode);
        Assert.Null(p.Bpm);
        Assert.Equal("Song [Remix]", p.Base);
        Assert.Equal(TimeSpan.FromMinutes(3), p.Length);
    }

    [Theory]
    [InlineData("Song (00:75:00)")]
    [InlineData("Song (00:00:00)")]
    [InlineData("Song (00:03:00) extra")]
    [InlineData("Song")]
    public void BadOrMissingLength_IsUnknown(string name) => Assert.Null(SongNameParser.Parse(name).Length);

    [Fact]
    public void HourLongLength()
    {
        Assert.Equal(new TimeSpan(1, 2, 3), SongNameParser.Parse("Mix (01:02:03)").Length);
    }

    [Fact]
    public void OffOption_HasNoStats()
    {
        var p = SongNameParser.Parse("Off");
        Assert.Equal("Off", p.Base);
        Assert.Null(p.Length);
    }

    [Fact]
    public void BaseName_StripsStatsOnly()
    {
        Assert.Equal("I love you always forever", SongNameParser.BaseName("I love you always forever (124 BPM) [8B C] (00:03:04)"));
    }
}
