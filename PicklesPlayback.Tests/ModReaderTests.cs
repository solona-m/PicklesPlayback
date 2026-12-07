using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;

namespace PicklesPlayback.Tests;

public class ModReaderTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    private ModReadResult Read(string dir, long max = ModReader.DefaultMaxFileBytes) => ModReader.Read(mods.Root, dir, CancellationToken.None, max);

    [Fact] // [AC-playback-plugin-2][EDGE-playback-plugin-30]
    public void V4Groups_SongOptionsDetected_OffIsNotASong()
    {
        // Shape copied from the user's Pickles Muzik meta.json.
        mods.V4("Muzik", "Gimme Pickle's DJ Muzik, Movez, and VFX",
            Group("Nov 28, 2026", Off(),
                SongOption("Fast car - Jonas Blue feat. Dakota ( Iaco remix ) (126 BPM) [11B A] (00:02:51)",
                           "Nov 28, 2026\\Fast car - Jonas Blue feat. Dakota ( Iaco remix ).scd")));
        var r = Read("Muzik");
        Assert.True(r.Found);
        Assert.Equal("Gimme Pickle's DJ Muzik, Movez, and VFX", r.ModName);
        var g = Assert.Single(r.Groups);
        Assert.Equal("Nov 28, 2026", g.Name);
        Assert.Equal("Off", g.OffOption);
        Assert.False(g.Options[0].IsSong);
        Assert.True(g.Options[1].IsSong);
        Assert.Equal(new[] { "sound/bpmsolona.scd" }, g.Options[1].GamePaths);
        Assert.Empty(r.Problems);
    }

    [Fact] // [AC-playback-plugin-2][EDGE-playback-plugin-30]
    public void V3GroupFiles_ReadInFileOrder()
    {
        mods.V3("Old", "Old Mod", Group("First", Off(), SongOption("A (00:01:00)", "a.scd")), Group("Second", Off(), SongOption("B", "b.scd")));
        var r = Read("Old");
        Assert.Equal(new[] { "First", "Second" }, r.Groups.Select(g => g.Name));
        Assert.True(r.HasSongs);
    }

    [Fact] // [EDGE-playback-plugin-30]
    public void V4WithoutGroups_NoSongs()
    {
        mods.WriteFile("Empty", "meta.json", """{ "FileVersion": 4, "Name": "Empty" }""");
        var r = Read("Empty");
        Assert.True(r.Found);
        Assert.Empty(r.Groups);
        Assert.False(r.HasSongs);
    }

    [Fact] // [EDGE-playback-plugin-30]
    public void MultiCombiningImcGroups_Skipped()
    {
        mods.V4("Mixed", "Mixed",
            TypedGroup("Multi", "Multi", SongOption("A", "a.scd")),
            TypedGroup("Comb", "Combining", SongOption("B", "b.scd")),
            TypedGroup("Imc", "Imc", SongOption("C", "c.scd")),
            Group("Single", Off(), SongOption("D", "d.scd")));
        Assert.Equal(new[] { "Single" }, Read("Mixed").Groups.Select(g => g.Name));
    }

    [Fact] // [EDGE-playback-plugin-30]
    public void UppercaseScd_IsSong()
    {
        mods.V4("Up", "Up", Group("G", Off(), SongOption("A", "a.scd", "SOUND/BPMSOLONA.SCD")));
        var o = Read("Up").Groups[0].Options[1];
        Assert.True(o.IsSong);
        Assert.Equal("sound/bpmsolona.scd", o.GamePaths[0]);
    }

    [Fact] // [EDGE-playback-plugin-30]
    public void OptionWithoutFiles_NotSong()
    {
        mods.V4("NoFiles", "NoFiles", Group("G", """{ "Name": "Nothing" }""", PlainOption("Texture")));
        var g = Read("NoFiles").Groups[0];
        Assert.All(g.Options, o => Assert.False(o.IsSong));
        Assert.Equal("Nothing", g.OffOption); // first non-song option stands in for Off
    }

    [Fact]
    public void BaseModWithoutScd_HasNoSongs()
    {
        mods.V4("Base", "DJ Pickles Base Mod Pack", Group("Dances", PlainOption("Dance 1"), PlainOption("Dance 2")));
        Assert.False(Read("Base").HasSongs);
    }

    [Fact] // [EDGE-playback-plugin-29]
    public void MalformedJson_GroupSkipped_OthersKept()
    {
        mods.V3("Broken", "Broken", Group("Good", Off(), SongOption("A", "a.scd")), "{ not json");
        var r = Read("Broken");
        Assert.Single(r.Groups);
        Assert.Single(r.Problems);
    }

    [Fact] // [EDGE-playback-plugin-29]
    public void MissingMeta_ModSkipped()
    {
        Directory.CreateDirectory(Path.Combine(mods.Root, "NoMeta"));
        var r = Read("NoMeta");
        Assert.Empty(r.Groups);
        Assert.Single(r.Problems);
    }

    [Fact] // [EDGE-playback-plugin-31]
    public void MissingFolder_NotFound()
    {
        var r = Read("Gone");
        Assert.False(r.Found);
        Assert.Empty(r.Problems);
    }

    [Fact] // [EDGE-playback-plugin-29]
    public void OversizeFile_Skipped()
    {
        mods.V4("Big", "Big", Group("G", Off(), SongOption("A", "a.scd")));
        var r = Read("Big", max: 10);
        Assert.Empty(r.Groups);
        Assert.Contains(r.Problems, p => p.Contains("too large"));
    }

    [Fact] // [EDGE-playback-plugin-29]
    public void WrongTypes_Skipped()
    {
        mods.V4("Types", "Types",
            """{ "Name": 5, "Type": "Single", "Options": [] }""",
            """{ "Name": "BadOptions", "Type": "Single", "Options": {} }""",
            """{ "Name": "BadFiles", "Type": "Single", "Options": [ { "Name": "X", "Files": [ "a" ] }, { "Name": 7 } ] }""",
            "42");
        var r = Read("Types");
        var g = Assert.Single(r.Groups);
        Assert.Equal("BadFiles", g.Name);
        Assert.Single(g.Options);
        Assert.False(g.Options[0].IsSong);
        Assert.Equal(3, r.Problems.Count);
    }

    [Fact] // [EDGE-playback-plugin-29]
    public void DeepNesting_Skipped()
    {
        string deep = new string('[', 100) + new string(']', 100);
        mods.WriteFile("Deep", "meta.json", $$"""{ "FileVersion": 4, "Name": "Deep", "Groups": {{deep}} }""");
        var r = Read("Deep");
        Assert.Empty(r.Groups);
        Assert.Single(r.Problems);
    }

    [Theory] // [EDGE-playback-plugin-29]
    [InlineData("..\\outside")]
    [InlineData("..")]
    [InlineData("C:\\Windows")]
    public void DirNameEscapingRoot_Rejected(string dir)
    {
        var r = Read(dir);
        Assert.False(r.Found);
        Assert.Single(r.Problems);
    }

    [Fact] // [EDGE-playback-plugin-29]
    public void SiblingWithSharedPrefix_Rejected()
    {
        string sibling = Path.GetFileName(mods.Root) + "2";
        Assert.False(ModReader.TryResolve(mods.Root, "..\\" + sibling, out _));
    }

    [Fact] // [EDGE-playback-plugin-49]
    public void Cancellation_ThrowsBeforeFiles()
    {
        mods.V3("Old", "Old", Group("A", Off(), SongOption("A", "a.scd")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ModReader.Read(mods.Root, "Old", cts.Token));
    }

    [Fact] // [EDGE-playback-plugin-42]
    public void Problems_DoNotContainAbsolutePaths()
    {
        mods.V3("Broken", "Broken", "{ not json");
        var r = Read("Broken");
        Assert.All(r.Problems, p => Assert.DoesNotContain(mods.Root, p, StringComparison.OrdinalIgnoreCase));
    }
}
