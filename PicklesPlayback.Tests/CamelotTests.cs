using PicklesPlayback.Library;
using Xunit;

namespace PicklesPlayback.Tests;

public class CamelotTests
{
    [Theory] // [AC-playback-plugin-2]
    [InlineData("Am", "8A")]
    [InlineData("C", "8B")]
    [InlineData("F#m", "11A")]
    [InlineData("F# Minor", "11A")]
    [InlineData("G#m", "1A")]
    [InlineData("A", "11B")]
    [InlineData("F#", "2B")]
    [InlineData("Db", "3B")]
    public void Code_FromKeyName(string key, string code) => Assert.Equal(code, Camelot.Code(key));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("H")]
    [InlineData("Remix")]
    public void Code_UnknownIsNull(string? key) => Assert.Null(Camelot.Code(key));

    [Theory]
    [InlineData("0A")]
    [InlineData("13B")]
    [InlineData("8C")]
    [InlineData("A")]
    [InlineData("")]
    public void TryParseCode_RejectsOutOfRange(string code) => Assert.False(Camelot.TryParseCode(code, out _, out _));

    [Fact]
    public void AllCodes_24_InOrder()
    {
        Assert.Equal(24, Camelot.AllCodes.Count);
        Assert.Equal("1A", Camelot.AllCodes[0]);
        Assert.Equal("1B", Camelot.AllCodes[1]);
        Assert.Equal("12B", Camelot.AllCodes[23]);
    }

    [Fact] // [EDGE-playback-plugin-39]
    public void Compatible_WrapsAroundTheWheel()
    {
        Assert.Equal(new[] { "1A", "12A", "2A", "1B" }, Camelot.Compatible("1A"));
        Assert.Equal(new[] { "12B", "11B", "1B", "12A" }, Camelot.Compatible("12B"));
        Assert.Empty(Camelot.Compatible("nope"));
    }

    [Theory]
    [InlineData("8A", "Am")]
    [InlineData("8B", "C")]
    [InlineData("11A", "F#m")]
    public void KeyName_FromCode(string code, string name) => Assert.Equal(name, Camelot.KeyName(code));

    [Fact]
    public void WheelColor_HueFormula_MinorPaler()
    {
        Assert.Equal(150.0, Camelot.Hue(1));
        Assert.Equal(180.0, Camelot.Hue(12));
        var major = Camelot.WheelColor(5, false);
        var minor = Camelot.WheelColor(5, true);
        float Lum(System.Numerics.Vector4 c) => c.X + c.Y + c.Z;
        Assert.True(Lum(minor) > Lum(major));
    }
}
