using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;

namespace PicklesPlayback.Tests;

/// <summary>One mod's dance entry and its file stamp (docs/design/installed-dances.md).</summary>
public class DanceIndexTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    private ModReadResult Read(string dir) => ModReader.Read(mods.Root, dir, CancellationToken.None);

    [Fact] // [AC-cue-all-dances-1] [EDGE-cue-all-dances-10] [EDGE-cue-all-dances-11]
    public void FromRead_ListsCatalogDanceGroups_SkipsRoutesSongsOneOptionDefaultOnly_RecordsHasOff()
    {
        mods.V4("M", "Mixed",
            Group("Dances", Off(), DanceOption("Run It Down"), DanceOption("PA: Shuffle"), DanceOption("Maitake")),
            Group("NoOffDances", DanceOption("A"), DanceOption("B")),
            TypedGroup("Idle Animation", "Multi", DanceOption("Idle 1"), DanceOption("Idle 2")),
            Group("Fog", Off(), VfxOption("Red")),
            Group("Songs", Off(), SongOption("Song", "a.scd")),
            Group("Solo", DanceOption("Only")),
            Group("Dances", DanceOption("Repeat 1"), DanceOption("Repeat 2")));
        mods.WriteFile("M", "default_mod.json", """{ "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap": "x.pap" } }""");
        var stamp = ModStamp.Of(mods.Root, "M")!.Value;

        var entry = DanceIndex.FromRead(Read("M"), stamp);

        Assert.Equal("Mixed", entry.Name);
        Assert.Equal(stamp, entry.Stamp);
        Assert.Equal(new[] { "Dances", "NoOffDances", "Idle Animation" }, entry.Groups.Select(g => g.Name));
        var dances = entry.Groups[0];
        Assert.Equal(new[] { "Run It Down", "PA: Shuffle", "Maitake" }, dances.Options);   // Off has no files
        Assert.True(dances.HasOff);
        Assert.False(entry.Groups[1].HasOff);
        Assert.Equal(GroupType.Multi, entry.Groups[2].Type);
    }

    [Fact] // [AC-cue-all-dances-1] [EDGE-cue-all-dances-10]
    public void FromRead_LayoutRouteNotListed()
    {
        mods.V4("L", "Layout",
            IdGroup("Pick", 1, "Single", null, null, IdOption("Off", 2), IdOption("Wave", 3)),
            Route("Wave route", Setting(3), "chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap"));
        var entry = DanceIndex.FromRead(Read("L"), default);
        Assert.DoesNotContain(entry.Groups, g => g.Name == "Wave route");
    }

    [Fact] // [AC-cue-all-dances-4] [EDGE-cue-all-dances-27]
    public void Stamp_StableUntouched_ChangesOnMetaOrGroupWriteAddRemoveRenameOrLength_NullWhenMissingOrOutsideRoot()
    {
        mods.V3("M", "Three", Group("Dances", Off(), DanceOption("A")), Group("Fog", Off(), VfxOption("Red")));
        var a = ModStamp.Of(mods.Root, "M");
        Assert.NotNull(a);
        Assert.Equal(a, ModStamp.Of(mods.Root, "M"));

        string g1 = Path.Combine(mods.Root, "M", "group_001_g0.json");
        // Same length, newer write.
        File.SetLastWriteTimeUtc(g1, DateTime.UtcNow.AddMinutes(5));
        var b = ModStamp.Of(mods.Root, "M");
        Assert.NotEqual(a, b);

        // Renamed with the same content and times: the name hash (and the folder's write) differ.
        var t = File.GetLastWriteTimeUtc(g1);
        File.Move(g1, Path.Combine(mods.Root, "M", "group_001_renamed.json"));
        File.SetLastWriteTimeUtc(Path.Combine(mods.Root, "M", "group_001_renamed.json"), t);
        Directory.SetLastWriteTimeUtc(Path.Combine(mods.Root, "M"), new DateTime(2020, 1, 1));
        var c = ModStamp.Of(mods.Root, "M");
        Assert.NotEqual(b, c);
        Assert.NotEqual(b!.Value.GroupNamesHash, c!.Value.GroupNamesHash);

        // Added and removed group files.
        mods.WriteFile("M", "group_003_new.json", Group("New", Off(), DanceOption("N")));
        var d = ModStamp.Of(mods.Root, "M");
        Assert.NotEqual(c, d);
        Assert.Equal(3, d!.Value.GroupFiles);

        // meta.json length.
        File.AppendAllText(Path.Combine(mods.Root, "M", "meta.json"), " ");
        Assert.NotEqual(d, ModStamp.Of(mods.Root, "M"));

        // Staged files don't count.
        var e = ModStamp.Of(mods.Root, "M");
        File.WriteAllText(Path.Combine(mods.Root, "M", "group_009_x.json.cu-new"), "{}");
        Assert.Equal(e!.Value.GroupFiles, ModStamp.Of(mods.Root, "M")!.Value.GroupFiles);

        Assert.Null(ModStamp.Of(mods.Root, "Missing"));
        Assert.Null(ModStamp.Of(mods.Root, "..\\outside"));
    }

    [Fact] // [EDGE-cue-all-dances-35]
    public void FromRead_AppliesCaps_SavedEntryLoadsUnchanged()
    {
        var options = Enumerable.Range(0, DanceIndex.Limits.MaxOptions + 5).Select(i => DanceOption("D" + i)).Prepend(Off()).ToArray();
        string longName = new('x', DanceIndex.Limits.MaxName + 1);
        mods.V4("Big", "Big", Group("Dances", options), Group(longName, Off(), DanceOption("A"), DanceOption("B")));

        var entry = DanceIndex.FromRead(Read("Big"), ModStamp.Of(mods.Root, "Big")!.Value);

        Assert.Single(entry.Groups);
        Assert.Equal(DanceIndex.Limits.MaxOptions, entry.Groups[0].Options.Count);
        Assert.True(DanceIndex.WithinLimits(entry));

        string path = Path.Combine(mods.Root, "cache", "dance-index.json");
        var file = new DanceIndexFile(path);
        var index = new DanceIndex(mods.Root, new[] { entry });
        file.Save(index);
        var loaded = file.Load();
        Assert.NotNull(loaded);
        Assert.True(loaded!.SameAs(index));
    }
}
