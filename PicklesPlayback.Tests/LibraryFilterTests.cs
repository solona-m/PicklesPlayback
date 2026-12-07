using PicklesPlayback.Library;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests;

// [AC-playback-plugin-3]
public class LibraryFilterTests
{
    private static readonly SongLibrary Lib = SongLibraryTests.Lib(
        Mod("M",
            G("M", "Love", OffOpt(),
                S("Taylor Swift - You Belong With Me (130 BPM) [6B A#] (00:03:52)"),
                S("Fast car - Jonas Blue feat. Dakota ( Iaco remix ) (126 BPM) [11B A] (00:02:51)")),
            G("M", "Next", OffOpt(),
                S("Total Eclipse of the Heart – Bonnie Tyler Remix Style_2358902819 - Junior DJ (129 BPM) [1A G#m] (00:04:55)"),
                S("No Stats Song"),
                S("Am Only - Someone [Am]"))));

    private static LibraryFilter F(string name = "", string artist = "", int? min = null, int? max = null, string? group = null,
                                   string[]? keys = null, bool compat = false) =>
        new(name, artist, min, max, group, new HashSet<string>(keys ?? Array.Empty<string>()), compat);

    private static string[] Names(LibraryFilter f) => f.Apply(Lib.Songs).Select(s => s.Parsed.Primary).ToArray();

    [Fact]
    public void Name_CaseInsensitiveSubstring() => Assert.Equal(new[] { "Fast car" }, Names(F(name: "FAST")));

    [Fact] // [EDGE-playback-plugin-38]
    public void Artist_MatchesAnySegment_ArtistFirstOrLast()
    {
        Assert.Equal(new[] { "Taylor Swift" }, Names(F(artist: "taylor swift")));
        Assert.Equal(new[] { "Fast car" }, Names(F(artist: "jonas blue")));
        Assert.Single(Names(F(artist: "junior dj")));
    }

    [Fact] // [EDGE-playback-plugin-38]
    public void Artist_UnsplittableName_MatchesWholeName() => Assert.Equal(new[] { "No Stats Song" }, Names(F(artist: "stats")));

    [Fact] // [EDGE-playback-plugin-10]
    public void BpmRange_InclusiveEitherBoundOptional_ExcludesNullBpm()
    {
        Assert.Equal(new[] { "Fast car" }, Names(F(min: 126, max: 126)));
        Assert.Equal(2, Names(F(min: 129)).Length);
        Assert.Equal(new[] { "Fast car" }, Names(F(max: 128)));
        Assert.DoesNotContain("No Stats Song", Names(F(max: 999)));
    }

    [Fact]
    public void Playlist_FiltersByGroup() => Assert.Equal(3, Names(F(group: "Next")).Length);

    [Fact]
    public void Keys_MultiSelect() => Assert.Equal(2, Names(F(keys: new[] { "6B", "11B" })).Length);

    [Fact]
    public void Compatible_ExpandsEachSelectedKey()
    {
        // 12A's compatible set includes 1A (wrap) and 12B; 8A is itself.
        var names = Names(F(keys: new[] { "12A", "8A" }, compat: true));
        Assert.Contains("Total Eclipse of the Heart – Bonnie Tyler Remix Style_2358902819", names);
        Assert.Contains("Am Only", names);
        Assert.Equal(new[] { "12A", "11A", "1A", "12B", "8A", "7A", "9A", "8B" }.ToHashSet(), F(keys: new[] { "12A", "8A" }, compat: true).EffectiveKeys());
    }

    [Fact] // [EDGE-playback-plugin-10]
    public void NoKeySong_ExcludedWhenKeysActive() => Assert.DoesNotContain("No Stats Song", Names(F(keys: new[] { "1A", "8A", "6B", "11B" })));

    [Fact]
    public void AllFilters_Combine()
    {
        Assert.Equal(new[] { "Taylor Swift" }, Names(F(name: "belong", artist: "swift", min: 100, max: 140, group: "Love", keys: new[] { "6B" })));
        Assert.Empty(Names(F(name: "belong", group: "Next")));
    }

    [Fact]
    public void NoFilter_IsInactive_ReturnsAll()
    {
        Assert.False(LibraryFilter.None.IsActive);
        Assert.Equal(Lib.Songs.Count, LibraryFilter.None.Apply(Lib.Songs).Count());
    }

    [Fact]
    public void Sort_BpmMissingLast_Stable()
    {
        var sorted = SongSorter.Sort(Lib.Songs, SongSort.Bpm, descending: false);
        Assert.Equal(126, sorted[0].Parsed.Bpm);
        Assert.Null(sorted[^1].Parsed.Bpm);
    }
}
