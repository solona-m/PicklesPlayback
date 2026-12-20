using System.Globalization;
using System.Text;
using PicklesPlayback.Library;

namespace PicklesPlayback.Honorific;

/// <summary>
/// A song's name as an Honorific title: the name the library shows (<see cref="ParsedSongName.Display"/>: "Title - Artist"
/// from the song file's tags, else the base name, no stats; docs/design/song-tags.md), with control characters
/// made spaces and invisible format characters (bidi overrides, zero-width spaces) dropped, so a mod's option name
/// can't reorder or hide text on the nameplate other players see; the joiners (ZWJ for emoji, ZWNJ for Persian and
/// Indic scripts) stay. Then cut to Honorific's limit (32 UTF-16 units; a longer or control-character title is silently not
/// shown). A long name keeps a short artist and shortens the part before it; otherwise its end is cut. Cuts never split
/// a text element (surrogate pair, flag, ZWJ sequence, combining mark) and end in ASCII "...".
/// </summary>
internal static class SongTitleText
{
    public const int MaxLength = 32;
    public const int MaxKeptArtist = 14;
    public const int MinTitleElements = 4;
    public const string Ellipsis = "...";
    private const string Separator = " - ";
    private const char ZeroWidthJoiner = '\u200D';
    private const char ZeroWidthNonJoiner = '\u200C';

    public static string? Format(ParsedSongName parsed) => Format(parsed.Display);

    /// <summary>
    /// The whole cleaned name the library shows ("Title - Artist"), not cut, for the title scroller; null when nothing is left. Cleaned
    /// as <see cref="Format(string)"/> cleans, so the scroller can't show reordered or hidden text either.
    /// </summary>
    public static string? Full(ParsedSongName parsed) => Full(parsed.Display);

    internal static string? Full(string baseName)
    {
        string text = Clean(baseName);
        return text.Length == 0 ? null : text;
    }

    /// <summary>The title for this base name, or null when nothing is left to show.</summary>
    internal static string? Format(string baseName)
    {
        string text = Clean(baseName);
        if (text.Length == 0) return null;
        if (text.Length <= MaxLength) return text;

        int split = text.LastIndexOf(Separator, System.StringComparison.Ordinal);
        if (split > 0)
        {
            string artist = text[(split + Separator.Length)..];
            if (artist.Length is > 0 and <= MaxKeptArtist)
            {
                string suffix = Separator + artist;
                var (head, elements) = Fit(text[..split], MaxLength - suffix.Length - Ellipsis.Length);
                if (elements >= MinTitleElements) return head + Ellipsis + suffix;
            }
        }

        var (kept, count) = Fit(text, MaxLength - Ellipsis.Length);
        return count == 0 ? null : kept + Ellipsis;
    }

    /// <summary>
    /// Control characters become spaces, format characters other than the joiners go (by code point, so tag characters
    /// outside the BMP go too), whitespace runs one space, trimmed; a dangling " -" left by an empty artist goes too.
    /// </summary>
    private static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        bool space = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }
            bool pair = char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]);
            var category = pair ? CharUnicodeInfo.GetUnicodeCategory(s, i) : CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.Format && c is not (ZeroWidthJoiner or ZeroWidthNonJoiner))
            {
                if (pair) i++;
                continue;
            }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(c);
            if (pair) sb.Append(s[++i]);
        }
        string text = sb.ToString();
        while (text.EndsWith(" -", System.StringComparison.Ordinal)) text = text[..^2].TrimEnd();
        return text == "-" ? "" : text;
    }

    /// <summary>Whole text elements of <paramref name="s"/> within <paramref name="budget"/> units, trailing spaces and dashes trimmed.</summary>
    private static (string Text, int Elements) Fit(string s, int budget)
    {
        var sb = new StringBuilder();
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext())
        {
            string element = e.GetTextElement();
            if (sb.Length + element.Length > budget) break;
            sb.Append(element);
        }
        string kept = sb.ToString().TrimEnd(' ', '-');
        return (kept, new StringInfo(kept).LengthInTextElements);
    }
}
