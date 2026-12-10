using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class SongLibraryTests
{
    internal static SongLibrary Lib(params ModReadResult[] mods) => new(mods);

    internal static ModReadResult Mod(string dir, params SongGroup[] groups) => new(dir, dir + " name", true, groups, Array.Empty<string>());

    internal static SongGroup G(string mod, string name, params OptionInfo[] options) => new(mod, name, options, SongGroup.FindOff(options));

    internal static OptionInfo S(string name, string path = "sound/bpmsolona.scd") => new(name, new[] { path });

    internal static OptionInfo OffOpt() => new("Off", Array.Empty<string>());

    private static readonly SongKey LoveKey = new("M", "Love Songs", "I love you always forever (124 BPM) [8B C] (00:03:04)");

    [Fact] // [EDGE-playback-plugin-43]
    public void DuplicateNames_FirstWins_LaterFlagged_NoThrow()
    {
        // Verbatim pair from the user's "Love Songs" playlist: same name, different .scd files.
        var lib = Lib(Mod("M", G("M", "Love Songs", OffOpt(), S(LoveKey.OptionName), S(LoveKey.OptionName))));
        Assert.Equal(2, lib.Songs.Count);
        Assert.True(lib.Songs[0].IsPlayable);
        Assert.Equal(SongFlag.DuplicateName, lib.Songs[1].Flags);
        Assert.Same(lib.Songs[0], lib.Get(LoveKey));
    }

    [Fact] // [AC-playback-plugin-9][EDGE-playback-plugin-13]
    public void Resolve_ExactThenUniqueBaseName_AmbiguousIsStale()
    {
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("Song A (120 BPM) [8A Am] (00:03:00)"), S("Twin (00:01:00)"), S("Twin [Remix] (00:02:00)"),
                                                     S("Dup (00:01:00)"), S("Dup (00:02:00)"))));
        var exact = lib.Resolve(new SongKey("M", "P", "Song A (120 BPM) [8A Am] (00:03:00)"));
        Assert.NotNull(exact.Song);
        Assert.Null(exact.RenamedTo);

        var renamed = lib.Resolve(new SongKey("M", "P", "Song A"));
        Assert.Equal("Song A (120 BPM) [8A Am] (00:03:00)", renamed.RenamedTo!.OptionName);

        Assert.Null(lib.Resolve(new SongKey("M", "P", "Dup")).Song); // two options share the base name
        Assert.Null(lib.Resolve(new SongKey("M", "Other", "Song A")).Song);
    }

    [Fact] // [EDGE-playback-plugin-18]
    public void GroupsWithoutOff_Listed()
    {
        var lib = Lib(Mod("M", G("M", "HasOff", OffOpt(), S("a")), G("M", "NoOff", S("b"), S("c"))));
        Assert.Equal(new[] { "NoOff" }, lib.GroupsWithoutOff.Select(g => g.Name));
    }

    [Fact] // [EDGE-playback-plugin-17]
    public void Conflicts_SamePathOnly_EnabledModsOnly_OwnGroupExcluded()
    {
        var lib = Lib(
            Mod("M", G("M", "A", OffOpt(), S("a1"), S("a2")), G("M", "B", OffOpt(), S("b1")), G("M", "C", OffOpt(), S("c1", "sound/other.scd"))),
            Mod("N", G("N", "X", OffOpt(), S("x1"))),
            Mod("D", G("D", "Y", OffOpt(), S("y1"))));
        var song = lib.Get(new SongKey("M", "A", "a1"))!;
        ModState? Settings(string mod) => mod switch
        {
            "M" => new ModState(true, Sel(("A", "a2"), ("B", "b1"), ("C", "c1"))),
            "N" => new ModState(true, Sel(("X", "x1"))),
            "D" => new ModState(false, Sel(("Y", "y1"))),
            _ => null,
        };
        var conflicts = lib.ConflictingGroups(song, Settings);
        Assert.Equal(new[] { "B", "X" }, conflicts.Select(c => c.Group.Name));
        Assert.All(conflicts, c => Assert.Equal("Off", c.OffOption));
    }

    [Fact] // [EDGE-playback-plugin-17]
    public void Conflicts_GroupAlreadyOff_NoConflict_NullSettingsMeansDisabled()
    {
        var lib = Lib(Mod("M", G("M", "A", OffOpt(), S("a1")), G("M", "B", OffOpt(), S("b1"))), Mod("N", G("N", "X", OffOpt(), S("x1"))));
        var song = lib.Get(new SongKey("M", "A", "a1"))!;
        var conflicts = lib.ConflictingGroups(song, m => m == "M" ? new ModState(true, Sel(("B", "Off"))) : null);
        Assert.Empty(conflicts);
    }

    [Fact] // [EDGE-playback-plugin-16]
    public void OptionUnknownToPenumbra_FlaggedNotLoaded()
    {
        var lib = Lib(Mod("M", G("M", "A", OffOpt(), S("known"), S("new"))));
        var flagged = lib.WithLoadedState(_ => new Dictionary<string, (string[], int)> { ["A"] = (new[] { "Off", "known" }, 0) });
        Assert.True(flagged.Get(new SongKey("M", "A", "known"))!.IsPlayable);
        Assert.Equal(SongFlag.NotLoaded, flagged.Get(new SongKey("M", "A", "new"))!.Flags);
    }

    [Fact]
    public void NotLoaded_WholeGroupMissing()
    {
        var lib = Lib(Mod("M", G("M", "A", OffOpt(), S("x"))));
        var flagged = lib.WithLoadedState(_ => new Dictionary<string, (string[], int)>());
        Assert.Equal(SongFlag.NotLoaded, flagged.Songs[0].Flags);
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> Sel(params (string Group, string Option)[] pairs) =>
        pairs.ToDictionary(p => p.Group, p => (IReadOnlyList<string>)new[] { p.Option });

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-79]
    public void WithLoadedState_SameNotLoadedSet_ReturnsSameInstance()
    {
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("a (00:01:00)"), S("b (00:01:00)"))));
        IReadOnlyDictionary<string, (string[] Options, int Type)> onlyA = new Dictionary<string, (string[], int)> { ["P"] = (new[] { "Off", "a (00:01:00)" }, 0) };
        var checkedOnce = lib.WithLoadedState(_ => onlyA);
        Assert.NotSame(lib, checkedOnce);
        Assert.Same(checkedOnce, checkedOnce.WithLoadedState(_ => onlyA));
        IReadOnlyDictionary<string, (string[] Options, int Type)> both = new Dictionary<string, (string[], int)> { ["P"] = (new[] { "Off", "a (00:01:00)", "b (00:01:00)" }, 0) };
        var loaded = checkedOnce.WithLoadedState(_ => both);
        Assert.NotSame(checkedOnce, loaded);
        Assert.All(loaded.Songs, x => Assert.False(x.Flags.HasFlag(SongFlag.NotLoaded)));
    }

    [Fact] // [AC-dances-vfx-2]
    public void SongLibrary_IgnoresMultiGroups_SongCountsUnchanged()
    {
        var single = G("M", "Love", OffOpt(), S("a"), S("b"));
        var multi = new SongGroup("M", "Mega", new[] { S("c"), S("d") }, null, GroupType.Multi);
        var lib = Lib(Mod("M", single, multi));
        Assert.Equal(new[] { "a", "b" }, lib.Songs.Select(x => x.Key.OptionName));
        Assert.Equal(new[] { "Love" }, lib.Groups.Select(g => g.Name));
        Assert.True(Mod("M", single, multi).HasSongs);
        Assert.False(Mod("M", multi).HasSongs);
    }
}
