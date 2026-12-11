using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class SongSourceTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    [Fact] // [EDGE-waveform-2]
    public void PickSource_BpmloopPresentNotOrdinallyFirst_BpmloopWins()
    {
        var files = new Dictionary<string, string> { ["music/a.scd"] = "a.scd", ["sound/bpmloop.scd"] = "loop.scd" };
        Assert.Equal("loop.scd", SongSource.PickSource(files));
    }

    [Fact] // [EDGE-waveform-2]
    public void PickSource_BpmloopAbsent_OrdinalFirst()
    {
        var files = new Dictionary<string, string> { ["sound/z.scd"] = "z.scd", ["sound/b.scd"] = "b.scd", ["sound/_x.scd"] = "x.scd" };
        Assert.Equal("x.scd", SongSource.PickSource(files));   // '_' (0x5F) before 'b': ordinal, not culture order
        var upper = new Dictionary<string, string> { ["sound/b.scd"] = "b.scd", ["sound/Z.scd"] = "Z.scd" };
        Assert.Equal("Z.scd", SongSource.PickSource(upper));
    }

    [Fact] // [EDGE-waveform-1][EDGE-waveform-2]
    public void PickSource_NullOrEmpty_Null()
    {
        Assert.Null(SongSource.PickSource(null));
        Assert.Null(SongSource.PickSource(new Dictionary<string, string>()));
    }

    [Fact] // [EDGE-waveform-2]
    public void PickSource_BpmloopEmptyOrNonStringInFiles_AbsentFromSongFiles_OrdinalFirstWins()
    {
        mods.V4("M", "M", ModFixtures.Group("G",
            """{ "Name": "S", "Files": { "sound/bpmloop.scd": "", "sound/b.scd": "b.scd", "sound/c.scd": "c.scd" } }""",
            """{ "Name": "T", "Files": { "sound/bpmloop.scd": 5, "sound/c.scd": "c.scd" } }"""));
        var read = ModReader.Read(mods.Root, "M", CancellationToken.None);
        var options = read.Groups.Single().Options;
        Assert.Equal("b.scd", SongSource.PickSource(options[0].SongFiles));
        Assert.Equal("c.scd", SongSource.PickSource(options[1].SongFiles));
    }

    [Fact] // [EDGE-waveform-2]
    public void PickSource_BackslashBpmloopKey_NotMatched()
    {
        // a backslash key is a different game path: it doesn't match bpmloop
        var back = new Dictionary<string, string> { ["sound\\bpmloop.scd"] = "x.scd", ["sound/a.scd"] = "a.scd" };
        Assert.Equal("a.scd", SongSource.PickSource(back));   // no bpmloop match, so the ordinal first: '/' (0x2F) before '\' (0x5C)
    }

    [Fact] // [EDGE-waveform-3][EDGE-waveform-4]
    public void TryResolve_SameRulesAsSeek()
    {
        mods.WriteFile("M", "a.scd", "x");
        Assert.True(SongSource.TryResolve(mods.Root, "M", "a.scd", out string full));
        Assert.Equal(Path.GetFullPath(Path.Combine(mods.Root, "M", "a.scd")), full);
        foreach (var bad in new[] { "C:\\x.scd", "\\x.scd", "/x.scd", "..\\x.scd", "sub\\..\\..\\x.scd", "a:b.scd", "" })
            Assert.False(SongSource.TryResolve(mods.Root, "M", bad, out _), bad);
        Assert.False(SongSource.TryResolve(mods.Root, "..", "a.scd", out _));
    }
}
