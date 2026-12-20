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

    [Fact] // [AC-song-seek-1]
    public void ModReader_ReadOption_KeepsScdSourcePaths()
    {
        mods.V4("Muzik", "Muzik",
            Group("G", Off(),
                SongOption("A", "Nov 28, 2026\\A.scd", "Sound/BpmSolona.scd"),
                """{ "Name": "B", "Files": { "sound/bpmsolona.scd": 7, "sound/other.scd": "b.scd", "chara/x.tex": "x.tex" } }""",
                """{ "Name": "C", "FileSwaps": { "sound/bpmsolona.scd": "sound/swap.scd" } }"""));
        var read = Read("Muzik");
        var g = Assert.Single(read.Groups);
        Assert.Null(g.Options[0].SongFiles);   // Off
        Assert.Equal(new Dictionary<string, string> { ["sound/bpmsolona.scd"] = "Nov 28, 2026\\A.scd" }, g.Options[1].SongFiles);
        Assert.Equal(new Dictionary<string, string> { ["sound/other.scd"] = "b.scd" }, g.Options[2].SongFiles);   // a non-string value is skipped
        Assert.Null(g.Options[3].SongFiles);   // swaps aren't files of the mod

        var song = new SongLibrary(new[] { read }).Get(new SongKey("Muzik", "G", "A"));
        Assert.Equal("Nov 28, 2026\\A.scd", song!.SongFiles!["sound/bpmsolona.scd"]);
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

    [Fact] // [EDGE-playback-plugin-30][AC-dances-vfx-2][EDGE-dances-vfx-44]
    public void MultiCombiningImcGroups_Skipped()
    {
        // Multi groups are now kept (they hold dances and VFX); Combining and Imc are still skipped.
        mods.V4("Mixed", "Mixed",
            TypedGroup("Multi", "Multi", SongOption("A", "a.scd")),
            TypedGroup("Comb", "Combining", SongOption("B", "b.scd")),
            TypedGroup("Imc", "Imc", SongOption("C", "c.scd")),
            Group("Single", Off(), SongOption("D", "d.scd")));
        var r = Read("Mixed");
        Assert.Equal(new[] { "Multi", "Single" }, r.Groups.Select(g => g.Name));
        Assert.Equal(new[] { GroupType.Multi, GroupType.Single }, r.Groups.Select(g => g.Type));
        // A Multi group with .scd options never gives songs.
        mods.V4("MultiOnly", "MultiOnly", TypedGroup("Multi", "Multi", SongOption("A", "a.scd"), SongOption("B", "b.scd")));
        var m = Read("MultiOnly");
        Assert.False(m.HasSongs);
        Assert.Empty(new SongLibrary(new[] { m }).Songs);
        Assert.False(m.HasCueGroups);   // songs: never a dance or VFX group
    }

    [Fact] // [AC-dances-vfx-2]
    public void ModReader_FileKindsDancePathsFileSwaps_V4AndV3()
    {
        string[] groups =
        {
            Group("Dances", DanceOption("PA: Run It Down"), SwapOption("Swap Dance")),
            TypedGroup("VFX", "Multi", VfxOption("Snow"), PlainOption("Tex")),
        };
        mods.V4("V4", "V4", groups);
        mods.V3("V3", "V3", groups);
        foreach (var dir in new[] { "V4", "V3" })
        {
            var r = Read(dir);
            var dance = r.Groups[0].Options[0];
            Assert.Equal(FileKinds.Dance, dance.Kinds);
            Assert.Contains("chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap", dance.Dances);
            Assert.Contains("chara/action/emote/dance_male_loop.tmb", dance.Dances);
            Assert.Empty(dance.GamePaths);
            var swap = r.Groups[0].Options[1];
            Assert.Equal(FileKinds.Dance, swap.Kinds);   // FileSwaps keys count
            Assert.Single(swap.Dances);
            Assert.Equal(FileKinds.Vfx, r.Groups[1].Options[0].Kinds);
            Assert.Equal(FileKinds.Other, r.Groups[1].Options[1].Kinds);
            Assert.Equal(2, r.CueGroupCount);
            Assert.False(r.HasSongs);
        }
    }

    [Fact] // [EDGE-dances-vfx-73]
    public void ModReader_HasFiles_FilesSwapsManipulations()
    {
        mods.V4("H", "H", Group("G", PlainOption("Files"), SwapOption("Swaps"), ManipOption("Manips"), EmptyOption("Empty"), """{ "Name": "Bare" }"""));
        var o = Read("H").Groups[0].Options;
        Assert.Equal(new[] { true, true, true, false, false }, o.Select(x => x.HasFiles));
    }

    [Fact] // [EDGE-song-swap-17]
    public void ReadOption_HasManipulations_And_SoundOnly()
    {
        mods.V4("SW", "SW", Group("G", SongOption("Song", "a.scd"), ManipOption("Manips"), PlainOption("Files"), EmptyOption("Empty")));
        var o = Read("SW").Groups[0].Options;
        Assert.Equal(new[] { false, true, false, false }, o.Select(x => x.HasManipulations));
        Assert.Equal(new[] { true, false, false, true }, o.Select(x => x.SoundOnly));   // an empty option counts as sound-only
    }

    [Fact] // [EDGE-dances-vfx-61]
    public void ModReader_DefaultSettings_SingleTryGetInt32_MultiTryGetUInt64_Bit63Ignored_InvalidFallBack_PicklesFirstOption()
    {
        string[] three = { VfxOption("A"), VfxOption("B"), VfxOption("C") };
        mods.V4("D", "D",
            DefaultsGroup("S2", "Single", "2", three),
            DefaultsGroup("SNeg", "Single", "-1", three),
            DefaultsGroup("SBig", "Single", "7", three),
            DefaultsGroup("SFrac", "Single", "1.5", three),
            DefaultsGroup("SStr", "Single", "\"1\"", three),
            Group("SNone", three),
            DefaultsGroup("M5", "Multi", "5", three),
            DefaultsGroup("M63", "Multi", "9223372036854775808", three),
            DefaultsGroup("MAll", "Multi", "18446744073709551615", three),
            DefaultsGroup("MNeg", "Multi", "-1", three),
            DefaultsGroup("MFrac", "Multi", "2.5", three),
            DefaultsGroup("MStr", "Multi", "\"3\"", three),
            TypedGroup("MNone", "Multi", three));
        var d = Read("D").Groups.ToDictionary(g => g.Name, g => g.DefaultOptions!);
        Assert.Equal(new[] { "C" }, d["S2"]);
        foreach (var k in new[] { "SNeg", "SBig", "SFrac", "SStr", "SNone" }) Assert.Equal(new[] { "A" }, d[k]);
        Assert.Equal(new[] { "A", "C" }, d["M5"]);
        Assert.Empty(d["M63"]);   // bit 63 on a 3-option group: past the options, ignored
        Assert.Equal(new[] { "A", "B", "C" }, d["MAll"]);
        foreach (var k in new[] { "MNeg", "MFrac", "MStr", "MNone" }) Assert.Empty(d[k]);
        // Pickles' shape: Single groups without DefaultSettings default to their first option.
        mods.V4("P", "P", Group("Dances", DanceOption("Maitake"), DanceOption("Run It Down")), Group("Flame", Off(), VfxOption("Red")));
        Assert.Equal(new[] { "Maitake" }, Read("P").Groups[0].DefaultOptions);
        Assert.Equal(new[] { "Off" }, Read("P").Groups[1].DefaultOptions);
    }

    [Fact] // [EDGE-dances-vfx-31]
    public void ModReader_BadMultiGroup_SkippedCounted_DancePathsCapped()
    {
        var many = string.Join(",", Enumerable.Range(0, 400).Select(i => $"\"chara/x/emote/d{i}.pap\": \"d.pap\""));
        mods.V4("Big", "Big",
            """{ "Name": "Bad", "Type": "Multi", "Options": 5 }""",
            TypedGroup("Many", "Multi", $$"""{ "Name": "Lots", "Files": { {{many}} } }""", VfxOption("V")));
        var r = Read("Big");
        Assert.Equal(new[] { "Many" }, r.Groups.Select(g => g.Name));
        Assert.Single(r.Problems);
        Assert.Equal(ModReader.MaxDancePaths, r.Groups[0].Options[0].Dances.Count);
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

    [Theory] // [EDGE-waveform-41]
    [InlineData(true)]
    [InlineData(false)]
    public void ModReader_ReadOption_CaseCollidingBpmloop_OrdinallyFirstOriginalKeyWins(bool upperFirst)
    {
        string upper = "\"Sound/BpmLoop.scd\": \"upper.scd\"", lower = "\"sound/bpmloop.scd\": \"lower.scd\"";
        string files = upperFirst ? upper + ", " + lower : lower + ", " + upper;
        mods.V4("Muzik", "Muzik", Group("G", Off(), "{ \"Name\": \"S\", \"Files\": { " + files + " } }"));
        var song = Read("Muzik").Groups.Single().Options[1];
        Assert.Equal("upper.scd", song.SongFiles!["sound/bpmloop.scd"]);
        Assert.Equal("upper.scd", PicklesPlayback.Library.SongSource.PickSource(song.SongFiles));
    }

    [Theory] // [EDGE-waveform-41]
    [InlineData(true)]
    [InlineData(false)]
    public void ModReader_ReadOption_CaseCollidingOtherScd_OrdinallyFirstOriginalKeyWins(bool upperFirst)
    {
        string upper = "\"Sound/Song.scd\": \"upper.scd\"", lower = "\"sound/song.scd\": \"lower.scd\"";
        string files = upperFirst ? upper + ", " + lower : lower + ", " + upper;
        mods.V4("Muzik", "Muzik", Group("G", Off(), "{ \"Name\": \"S\", \"Files\": { " + files + " } }"));
        var song = Read("Muzik").Groups.Single().Options[1];
        Assert.Equal(new Dictionary<string, string> { ["sound/song.scd"] = "upper.scd" }, song.SongFiles);
    }

    [Fact] // [EDGE-waveform-41][EDGE-waveform-2]
    public void ModReader_ReadOption_CaseCollision_EmptyValueDoesNotShadow()
    {
        mods.V4("Muzik", "Muzik", Group("G", Off(),
            """{ "Name": "S", "Files": { "Sound/BpmLoop.scd": "", "sound/bpmloop.scd": "b.scd" } }""",
            """{ "Name": "T", "Files": { "sound/bpmloop.scd": "b.scd", "Sound/BpmLoop.scd": 5 } }"""));
        var options = Read("Muzik").Groups.Single().Options;
        Assert.Equal("b.scd", options[1].SongFiles!["sound/bpmloop.scd"]);
        Assert.Equal("b.scd", options[2].SongFiles!["sound/bpmloop.scd"]);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-69]
    public void IgnoresCuFiles()
    {
        mods.V3("Old", "Old Mod", Group("First", Off(), SongOption("A", "a.scd")));
        mods.WriteFile("Old", "group_002_second.json.cu-new", Group("Staged", Off()));
        Assert.Equal(new[] { "First" }, Read("Old").Groups.Select(g => g.Name));
    }
}
