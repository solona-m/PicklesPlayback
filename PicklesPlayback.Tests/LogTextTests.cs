using PicklesPlayback.Logging;
using Xunit;

namespace PicklesPlayback.Tests;

public class LogTextTests
{
    [Fact] // [EDGE-playback-plugin-42]
    public void Describe_StripsFullPaths()
    {
        var e = new IOException(@"Could not find file 'C:\Users\someone\mods\Muzik\meta.json'.");
        string text = LogText.Describe(e);
        Assert.DoesNotContain("someone", text);
        Assert.Contains("meta.json", text);
        Assert.StartsWith("IOException:", text);
    }

    [Theory]
    [InlineData(@"at E:\Penumbradt\Mod\group_001.json done", "group_001.json")]
    [InlineData(@"\\server\share\x.json", "x.json")]
    public void StripPaths_KeepsLeaf(string input, string leaf)
    {
        string s = LogText.StripPaths(input);
        Assert.Contains(leaf, s);
        Assert.DoesNotContain(@"Penumbradt\Mod", s);
        Assert.DoesNotContain("share", s);
    }

    [Fact]
    public void StripPaths_LeavesPlainTextAlone() => Assert.Equal("nothing here", LogText.StripPaths("nothing here"));
}
