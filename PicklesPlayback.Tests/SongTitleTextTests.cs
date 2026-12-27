using System.Globalization;
using PicklesPlayback.Honorific;
using PicklesPlayback.Library;
using Xunit;

namespace PicklesPlayback.Tests;

public class SongTitleTextTests
{
    private static string? F(string baseName) => SongTitleText.Format(baseName);

    /// <summary>Honorific's own rules (CustomTitle.IsValid): at most 32 UTF-16 units, no control character.</summary>
    private static void AssertHonorificValid(string? title)
    {
        Assert.NotNull(title);
        Assert.InRange(title!.Length, 1, SongTitleText.MaxLength);
        Assert.DoesNotContain(title, char.IsControl);
    }

    private static bool HasLoneSurrogate(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return true;
                i++;
            }
            else if (char.IsLowSurrogate(s[i])) return true;
        }
        return false;
    }

    [Fact] // [AC-honorific-title-1][EDGE-honorific-title-1]
    public void Format_StripsStats_KeepsTitleDashArtist_NoArtistIsNameAlone()
    {
        Assert.Equal("Title - Artist", SongTitleText.Format(SongNameParser.Parse("Title - Artist (124 BPM) [8B C] (00:03:04)")));
        Assert.Equal("Song - Art", SongTitleText.Format(SongNameParser.Parse("Song - Art [E7] (128 BPM) [8A Am] (00:03:00)")));
        Assert.Equal("Solo", SongTitleText.Format(SongNameParser.Parse("Solo (00:01:00)")));
    }

    [Fact] // [AC-honorific-title-6][EDGE-honorific-title-3]
    public void Format_Exactly32Kept_33NoArtistEndCutTo32WithDots_TrailingDashTrimmed()
    {
        const string exactly32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ123456";
        Assert.Equal(32, exactly32.Length);
        Assert.Equal(exactly32, F(exactly32));

        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ123...", F(exactly32 + "7"));
        AssertHonorificValid(F(exactly32 + "7"));

        // artist over 14 units: the end cut lands on " - ", which is trimmed before the dots
        string title = F("abcdefghijklmnopqrstuvwxyz - Fifteen Letters")!;
        Assert.Equal("abcdefghijklmnopqrstuvwxyz...", title);
        Assert.DoesNotContain(" -...", title);
    }

    [Fact] // [AC-honorific-title-10]
    public void Format_LongTitleShortArtist_KeepsArtist()
    {
        string title = F("A Very Long Song Title That Goes On - Artist")!;
        Assert.Equal("A Very Long Song Tit... - Artist", title);
        Assert.Equal(32, title.Length);
        AssertHonorificValid(title);

        // a space before the cut is trimmed too
        Assert.Equal("A Very Long Song... - Nine Char", F("A Very Long Song Title That Goes On - Nine Char"));
        AssertHonorificValid(F("A Very Long Song Title That Goes On - Nine Char"));
    }

    [Fact] // [EDGE-honorific-title-22]
    public void Format_ArtistOver14_FallsBackToEndCut()
    {
        string title = F("Short Title Long Enough - An Artist Of Fifteen+")!;
        Assert.Equal("Short Title Long Enough - An...", title);
        AssertHonorificValid(title);
    }

    [Fact] // [EDGE-honorific-title-23]
    public void Format_TitlePartUnder4Elements_FallsBackToEndCut()
    {
        const string flag = "\U0001F1EF\U0001F1F5";   // one text element, 4 UTF-16 units
        Assert.Equal(1, new StringInfo(flag).LengthInTextElements);
        string flags = string.Concat(Enumerable.Repeat(flag, 6));
        string title = F(flags + " - Fourteen Chars")!;   // the artist is 14 units: the title budget is 12, so 3 flags < 4
        Assert.Equal(flags + " - Fo...", title);
        AssertHonorificValid(title);
        Assert.False(HasLoneSurrogate(title));

        const string family = "\U0001F468‍\U0001F469‍\U0001F467";   // a ZWJ family: one element, 8 units
        Assert.Equal(1, new StringInfo(family).LengthInTextElements);
        string families = string.Concat(Enumerable.Repeat(family, 3));
        Assert.Equal(families + " - Fo...", F(families + " - Fourteen Chars"));
    }

    [Fact] // [EDGE-honorific-title-24]
    public void Format_ThreeSegments_KeepsLastSegment()
    {
        Assert.Equal("Song Name That Is Quit... - DJ X", F("Song Name That Is Quite Long - Remix - DJ X"));
    }

    [Fact] // [AC-honorific-title-6][EDGE-honorific-title-4]
    public void Format_NeverSplitsSurrogateZwjFlagOrCombining_NothingFitsIsNull()
    {
        string a28 = new('a', 28);
        // end cut: the emoji would end at unit 30, so it is left out whole
        string emoji = F(a28 + "\U0001F600" + "bbbbb")!;
        Assert.Equal(a28 + "...", emoji);
        Assert.False(HasLoneSurrogate(emoji));
        // a combining sequence (e + acute) is one element: kept whole or not at all
        Assert.Equal(a28 + "...", F(a28 + "é" + "zzzz"));
        // artist-keeping cut: the title budget is 32 - 9 - 3 = 20 units, and the emoji would take units 20-21
        string head = new string('t', 19) + "\U0001F600" + "tail text";
        string kept = F(head + " - Artist")!;
        Assert.Equal(new string('t', 19) + "... - Artist", kept);
        Assert.False(HasLoneSurrogate(kept));

        // one text element longer than the end cut's 29 units: nothing fits
        Assert.Null(F("a" + new string('́', 40)));
    }

    [Fact] // [AC-honorific-title-6][EDGE-honorific-title-5]
    public void Format_ControlCharsToSpace_Collapsed_ResultPassesHonorificRules()
    {
        Assert.Equal("Title - Artist X", F("Title\n-\tArtist\u0002 X"));
        Assert.Equal("A B", F("  A \u0002\u0003  B \r\n"));
        var samples = new[]
        {
            "Title\n-\tArtist\u0002 X", "\u0002\u0003", "Long\u0002Long\u0002Long\u0002Long\u0002Long\u0002Long\u0002Long - Art",
            new string('x', 80), "x - " + new string('y', 80), new string('\n', 10) + "a", "Ça va - Café ☕ \u0007 bell",
            "Πολύ μεγάλος τίτλος τραγουδιού εδώ - Καλλιτέχνης", "とても長い曲のタイトルですとても長い曲のタイトルですとても長い - アーティスト",
        };
        foreach (var name in samples)
        {
            string? title = F(name);
            if (title == null) continue;
            AssertHonorificValid(title);
            Assert.False(title.StartsWith(' ') || title.EndsWith(' '));
            Assert.DoesNotContain("  ", title);
        }
        Assert.Null(F("\u0002\u0003"));
    }

    [Fact] // [AC-honorific-title-6][EDGE-honorific-title-23]
    public void Format_ExactlyFourTitleElements_KeepsArtist()
    {
        const string e = "e\u0301\u0301";   // one text element, 3 units: the title budget (12) keeps exactly 4
        Assert.Equal(1, new StringInfo(e).LengthInTextElements);
        string title = F(string.Concat(Enumerable.Repeat(e, 6)) + " - Fourteen Chars")!;
        Assert.Equal(string.Concat(Enumerable.Repeat(e, 4)) + "... - Fourteen Chars", title);
        Assert.Equal(32, title.Length);
    }

    [Fact] // [AC-honorific-title-6][EDGE-honorific-title-5]
    public void Format_DropsFormatCharacters_KeepsJoiners()
    {
        // bidi overrides and isolates, zero-width space, soft hyphen, BOM: dropped, so nothing reorders or hides text
        Assert.Equal("Title - Artist", F("\u202ETitle\u200B - \u2066Art\u00ADist\u2069\uFEFF\u202C"));
        Assert.Null(F("\u202E\u200B\u2066"));
        const string family = "\U0001F468\u200D\U0001F469\u200D\U0001F467";
        Assert.Equal(family + " - Fam", F(family + " - Fam"));   // the ZWJ emoji sequences need is kept
        Assert.Equal("\u0645\u06CC\u200C\u062E\u0648\u0627\u0645", F("\u0645\u06CC\u200C\u062E\u0648\u0627\u0645"));   // ZWNJ too (Persian)
    }

    [Fact] // [AC-honorific-title-6][EDGE-honorific-title-5]
    public void Format_DropsFormatCharactersOutsideBmp_KeepsOtherPairs()
    {
        // tag characters (U+E0041..) and musical beam marks (U+1D173) are format characters outside the BMP
        Assert.Equal("Song - Tagged", F("Song\U000E0041\U000E0042 - Tag\U0001D173ged"));
        Assert.Equal("\U0001F600 - A", F("\U0001F600 - A"));   // an ordinary surrogate pair stays whole
    }

    [Fact] // [EDGE-honorific-title-1]
    public void Format_EmptyArtist_NoDanglingDash()
    {
        Assert.Equal("My Song", SongTitleText.Format(SongNameParser.Parse("My Song - (128 BPM) (00:01:00)")));
        Assert.Equal("My Song", F("My Song - - "));
        Assert.Null(F(" - "));
        Assert.Equal("A-", F("A-"));   // a dash that is part of the name stays
    }

    [Theory] // sync servers refuse all of a player's data while the title looks like a URL
    [InlineData("P.I.M.P.", "PIMP")]
    [InlineData("P.I.M.P", "PIMP")]
    [InlineData("S.O.S", "SOS")]
    [InlineData("Mr.Blue", "Mr Blue")]
    [InlineData("will.i.am", "will i am")]
    [InlineData("10,000", "10 000")]
    [InlineData("example.com/abc", "example com/abc")]
    [InlineData("Wait\u2026What", "Wait What")]                       // the servers normalize first: one ellipsis is three dots
    [InlineData("\uFF33\uFF0E\uFF2F\uFF0E\uFF33", "SOS")]            // full-width S.O.S
    [InlineData("Abcdefghijklmnopqrstuvwxyz.Brightside Two", "Abcdefghijklmnopqrstuvwxyz Br...")]   // only the cut makes it one
    public void Format_NameLikeUrl_LosesTheDots(string name, string expected)
    {
        string title = F(name)!;
        Assert.Equal(expected, title);
        Assert.False(SongTitleText.LooksLikeUrl(title, out _));
        AssertHonorificValid(title);
    }

    [Theory]
    [InlineData("PIMP")]
    [InlineData("P.I.M.P. - 50 Cent")]
    [InlineData("Mr. Brightside")]
    [InlineData("Mr.Brightside")]   // over six letters after the dot: the servers let it through
    [InlineData("Wait...")]
    [InlineData("a.b\uD800")]   // a lone surrogate can't be normalized
    public void Format_NameNotLikeUrl_KeepsTheDots(string name) => Assert.Equal(name, F(name));

    [Fact] // [EDGE-honorific-title-2]
    public void Format_EmptyOrWhitespace_IsNull()
    {
        Assert.Null(F(""));
        Assert.Null(F(" "));
        Assert.Equal("", SongNameParser.Parse(" (00:01:00)").Base);
        Assert.Null(SongTitleText.Format(SongNameParser.Parse(" (00:01:00)")));
    }
}
