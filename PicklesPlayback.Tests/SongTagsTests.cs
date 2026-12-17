using System.Text;
using PicklesPlayback.Library;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests;

/// <summary>Song tags as data: the sanitiser, the parsed name, the library, sort and search (docs/design/song-tags.md).</summary>
public class SongTagsTests
{
    internal static OptionInfo T(string name, string file) =>
        new(name, new[] { "sound/bpmsolona.scd" }, FileKinds.Song, SongFiles: new Dictionary<string, string> { ["sound/bpmsolona.scd"] = file });

    internal static SongTagIndex Index(params (string Mod, string Source, string Title, string Artist)[] tags) =>
        new(tags.ToDictionary(t => (t.Mod, t.Source), t => SongTags.From(t.Title, t.Artist)!, SongTagIndex.KeyComparer));

    [Fact] // [AC-song-tags-9][EDGE-song-tags-17]
    public void From_StripsControlAndBidi_KeepsJoiners()
    {
        var t = SongTags.From("A\u0000B\tC\nD\u202Eevil\u2066x\u200By\uFEFFz\U000E0041", "👩\u200D💻 \u200Cok")!;
        Assert.Equal("A B C Devilxyz", t.Title);
        Assert.Equal("👩\u200D💻 \u200Cok", t.Artist);
        Assert.DoesNotContain(t.Title, c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
        Assert.Equal("x", SongTags.From("  x  ", "   ")!.Title);
        Assert.Equal("", SongTags.From("x", null)!.Artist);
    }

    [Fact] // [EDGE-song-tags-16]
    public void From_KoreanAccentsEmoji_Kept_NfdToNfc()
    {
        var t = SongTags.From("사랑해 Café 🇯🇵 👨‍👩‍👧", "Beyonce\u0301")!;   // the artist is NFD
        Assert.Equal("사랑해 Café 🇯🇵 👨‍👩‍👧", t.Title);
        Assert.Equal("Beyoncé", t.Artist);
        Assert.True(t.Artist.IsNormalized(NormalizationForm.FormC));
    }

    [Fact] // [EDGE-song-tags-18]
    public void From_Over200_CutOnTextElementBoundary()
    {
        var t = SongTags.From(new string('a', 199) + "😀😀", "x")!;
        Assert.Equal(199, t.Title.Length);   // the emoji pair doesn't fit: never half of it
        Assert.All(t.Title, c => Assert.False(char.IsSurrogate(c)));
        var flags = SongTags.From(string.Concat(Enumerable.Repeat("🇯🇵", 60)), null)!;
        Assert.True(flags.Title.Length <= SongTags.MaxChars);
        Assert.Equal(0, flags.Title.Length % 4);   // whole flags only
    }

    [Fact] // [EDGE-song-tags-14]
    public void From_EmptyOrControlOnlyTitle_Null_ArtistWithoutTitle_Null()
    {
        Assert.Null(SongTags.From("", "Artist"));
        Assert.Null(SongTags.From(null, "Artist"));
        Assert.Null(SongTags.From("\u0001\u202E \u200B", "Artist"));
    }

    [Fact] // [EDGE-song-tags-14] (QA: a title that shows nothing)
    public void From_InvisibleOnlyTitle_Null_InvisibleArtist_Empty()
    {
        foreach (var blank in new[] { "\u200D\u200D\u200D", "\u200C", "\u3164\u3164", "\u115F\u1160", "\u2800", "\u0301\u0301", "\uFFFC", "\uFFA0", "\uE000" })
            Assert.Null(SongTags.From(blank, "Artist"));
        Assert.Equal("", SongTags.From("Song", "\u3164\u200D")!.Artist);
        Assert.Equal("Song", SongNameParser.Parse("Name - Option").WithTags(SongTags.From("Song", "\u2800")).Display);
        // Something to see is kept, with its marks and joiners.
        Assert.Equal("e\u0301".Normalize(), SongTags.From("e\u0301", null)!.Title);
        Assert.Equal("👩\u200D💻", SongTags.From("👩\u200D💻", null)!.Title);
        Assert.Equal("-", SongTags.From("-", null)!.Title);
        Assert.NotNull(SongTags.From("\u3164ㄱ", null));   // a filler beside a letter: the letter shows
    }

    private const string Junk = "Artist Name - Song Title - Extra [E7] (128 BPM) [8A Am] (00:03:00)";

    [Fact] // [AC-song-tags-1][EDGE-song-tags-30]
    public void Parsed_WithTags_PrimaryRestDisplayFromTags_BaseAndStatsFromName()
    {
        var p = SongNameParser.Parse(Junk).WithTags(new SongTags("Song Title", "Artist Name"));
        Assert.Equal(("Song Title", "Artist Name", "Song Title - Artist Name"), (p.Primary, p.Rest, p.Display));
        Assert.Equal("Artist Name - Song Title - Extra", p.Base);
        Assert.Equal((128, "8A", TimeSpan.FromMinutes(3), (int?)7), (p.Bpm, p.CamelotCode, p.Length!.Value, p.Energy));
    }

    [Fact] // [AC-song-tags-3][EDGE-song-tags-1]
    public void Parsed_TitleOnlyTags_RestEmpty_DisplayTitle()
    {
        var p = SongNameParser.Parse(Junk).WithTags(SongTags.From("Only", null));
        Assert.Equal(("Only", "", "Only"), (p.Primary, p.Rest, p.Display));
    }

    [Theory] // [AC-song-tags-4]
    [InlineData("Title - Artist (00:01:00)")]
    [InlineData("A - B - C [8A Am]")]
    [InlineData("Plain")]
    [InlineData("")]
    public void Parsed_NoTags_UnchangedFromToday(string name)
    {
        var p = SongNameParser.Parse(name);
        Assert.Null(p.Tags);
        Assert.Equal(p.Segments.Count > 0 ? p.Segments[0] : p.Base, p.Primary);
        Assert.Equal(string.Join(" - ", p.Segments.Skip(1)), p.Rest);
        Assert.Equal(p.Base, p.Display);
        Assert.Same(p, p.WithTags(null));
    }

    private static SongLibrary Tagged(out SongLibrary plain)
    {
        plain = Lib(Mod("M", G("M", "P", OffOpt(), T("Wrong - Order (00:01:00)", "a.scd"), T("Untagged - Song", "b.scd"), T("Twin", "A.SCD"))));
        return plain.WithTags(Index(("M", "a.scd", "Right", "Order")));
    }

    [Fact] // [AC-song-tags-7][EDGE-song-tags-30]
    public void Library_WithTags_KeysBaseResolveOverridesUnchanged()
    {
        var lib = Tagged(out var plain);
        var key = new SongKey("M", "P", "Wrong - Order (00:01:00)");
        Assert.Equal("Right", lib.Get(key)!.Parsed.Primary);
        Assert.Equal(plain.Get(key)!.Key, lib.Get(key)!.Key);
        Assert.Equal("Wrong - Order", lib.Get(key)!.Parsed.Base);
        Assert.Same(lib.Get(key), lib.Resolve(new SongKey("M", "P", "Wrong - Order")).Song);   // renames still match by base
        var overrides = EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "Wrong - Order", Energy = 9 }]);
        Assert.Equal(9, overrides.EnergyOf(lib.Get(key)!));
        Assert.Equal(plain.Get(key)!.GamePaths, lib.Get(key)!.GamePaths);
    }

    [Fact] // [EDGE-song-tags-21]
    public void Library_TwoOptionsSameFile_SameTags_DistinctKeys()
    {
        var lib = Tagged(out _);
        var twin = lib.Get(new SongKey("M", "P", "Twin"))!;   // its source "A.SCD" is the same file, case aside
        Assert.Equal("Right - Order", twin.Parsed.Display);
        Assert.NotEqual(twin.Key, lib.Get(new SongKey("M", "P", "Wrong - Order (00:01:00)"))!.Key);
        var same = Lib(Mod("M", G("M", "P", OffOpt(), T("One", "x.scd"), T("Two", "x.scd")))).WithTags(Index(("M", "x.scd", "Shared", "Tag")));
        Assert.All(same.Songs, s => Assert.Equal("Shared - Tag", s.Parsed.Display));
        Assert.Equal(2, same.Songs.Select(s => s.Key).Distinct().Count());
        Assert.Single(same.SongSources());
    }

    [Fact] // [EDGE-song-tags-29]
    public void Library_WithLoadedStateKeepsTags_WithTagsKeepsFlags_NoReparse_NoChangeSameInstance()
    {
        var plain = Lib(Mod("M", G("M", "P", OffOpt(), T("a", "a.scd"), T("a", "a.scd"), T("b", "b.scd"))));
        Assert.Equal(SongFlag.DuplicateName, plain.Songs[1].Flags);
        var index = Index(("M", "a.scd", "Tag A", "X"));
        var lib = plain.WithTags(index);
        Assert.Same(index, lib.Tags);
        Assert.Equal(SongFlag.DuplicateName, lib.Songs[1].Flags);
        Assert.Same(plain.Songs[0].Parsed.Segments, lib.Songs[0].Parsed.Segments);   // no re-parse
        Assert.Same(plain.Songs[2], lib.Songs[2]);   // untouched song kept as is
        Assert.Same(lib, lib.WithTags(index));
        Assert.Same(lib, lib.WithTags(Index(("M", "a.scd", "Tag A", "X"))));   // equal tags: same instance
        Assert.Same(plain, plain.WithTags(SongTagIndex.Empty));
        var loaded = lib.WithLoadedState(_ => new Dictionary<string, (string[] Options, int Type)> { ["P"] = (["a"], 0) });
        Assert.NotSame(lib, loaded);
        Assert.Equal(SongFlag.NotLoaded, loaded.Get(new SongKey("M", "P", "b"))!.Flags);
        Assert.Equal("Tag A", loaded.Songs[0].Parsed.Primary);
        var retagged = loaded.WithTags(Index(("M", "a.scd", "New", "Y"), ("M", "b.scd", "B", "")));
        Assert.Equal(SongFlag.NotLoaded, retagged.Get(new SongKey("M", "P", "b"))!.Flags);
        Assert.Equal("B", retagged.Get(new SongKey("M", "P", "b"))!.Parsed.Display);
        Assert.Equal("a", new SongLibrary(new[] { Mod("M", G("M", "P", T("a", "a.scd"))) }).Songs[0].Parsed.Display);
    }

    [Fact] // [AC-song-tags-5][EDGE-song-tags-28]
    public void Sort_NameAndArtist_UseTags()
    {
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), T("Zed - Aaa", "1.scd"), T("Bee - Mmm", "2.scd"), T("Yak - Ccc", "3.scd"))))
            .WithTags(Index(("M", "1.scd", "Alpha", "Zulu"), ("M", "3.scd", "Charlie", "Bravo")));
        Assert.Equal(["Alpha", "Bee", "Charlie"], SongSorter.Sort(lib.Songs, SongSort.Name, false).Select(s => s.Parsed.Primary));
        Assert.Equal(["Charlie", "Bee", "Alpha"], SongSorter.Sort(lib.Songs, SongSort.Name, true).Select(s => s.Parsed.Primary));
        // artist: the tag artist, else the name's rest ("Mmm")
        Assert.Equal(["Bravo", "Mmm", "Zulu"], SongSorter.Sort(lib.Songs, SongSort.Artist, false).Select(s => s.Parsed.Rest));
        Assert.Equal(["Zulu", "Mmm", "Bravo"], SongSorter.Sort(lib.Songs, SongSort.Artist, true).Select(s => s.Parsed.Rest));
    }

    [Fact] // [AC-song-tags-6]
    public void Filter_NameMatchesTagTitleOrArtistOrBase_ArtistMatchesTagArtistOrSegments()
    {
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), T("junk_01", "1.scd"), T("Plain - Person", "2.scd"))))
            .WithTags(Index(("M", "1.scd", "Moonlight", "Kai")));
        IEnumerable<string> Names(LibraryFilter f) => f.Apply(lib.Songs).Select(s => s.Key.OptionName);
        var none = LibraryFilter.None;
        Assert.Equal(["junk_01"], Names(none with { Name = "moon" }));
        Assert.Equal(["junk_01"], Names(none with { Name = "kai" }));
        Assert.Equal(["junk_01"], Names(none with { Name = "junk" }));   // the option name still matches
        Assert.Equal(["junk_01"], Names(none with { Artist = "KAI" }));
        Assert.Equal(["Plain - Person"], Names(none with { Artist = "person" }));
        Assert.Empty(Names(none with { Artist = "moonlight" }));   // the artist field doesn't search the tag title
    }
}
