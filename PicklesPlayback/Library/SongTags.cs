using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PicklesPlayback.Library;

/// <summary>
/// A song's title and artist from its file's own TITLE/ARTIST tags (docs/design/song-tags.md), cleaned for display:
/// <see cref="Artist"/> is "" when the file has none. Display data only: a song's identity stays its option name.
/// </summary>
internal sealed record SongTags(string Title, string Artist)
{
    public const int MaxChars = 200;
    private const char ZeroWidthJoiner = '\u200D';
    private const char ZeroWidthNonJoiner = '\u200C';

    /// <summary>
    /// The cleaned tags, or null when the title is empty after cleaning or shows nothing (the name is used then); an
    /// artist that shows nothing is "".
    /// </summary>
    public static SongTags? From(string? title, string? artist)
    {
        string t = Clean(title);
        if (!Visible(t)) return null;
        string a = Clean(artist);
        return new SongTags(t, Visible(a) ? a : "");
    }

    // Blank-looking letters and symbols: Hangul fillers, the Braille blank, the object replacement character.
    private static bool Blank(int cp) => cp is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800 or 0xFFFC;

    /// <summary>
    /// True when the text has something to see: a letter, digit, punctuation or symbol that isn't a blank one. Joiners,
    /// combining marks on nothing, fillers and spaces alone show as an empty row or nameplate.
    /// </summary>
    internal static bool Visible(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsSurrogate(s, i) && !char.IsSurrogatePair(s, i)) continue;
            int cp = char.ConvertToUtf32(s, i);
            if (cp > 0xFFFF) i++;
            switch (CharUnicodeInfo.GetUnicodeCategory(cp))
            {
                case UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                    or UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                    or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                    or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark:
                    continue;
                default:
                    if (!Blank(cp)) return true;
                    break;
            }
        }
        return false;
    }

    /// <summary>
    /// Untrusted text made safe to show, by the rules of SongTitleText.Clean (kept apart: that one also trims a dangling
    /// " -" for the Honorific title): control characters become spaces, format characters other than the joiners go
    /// (bidi embeddings, overrides and isolates, zero-width spaces, BOM, tag characters; by code point, so those outside
    /// the BMP go too), whitespace runs become one space, trimmed, NFC, then at most <see cref="MaxChars"/> UTF-16 units
    /// without splitting a text element.
    /// </summary>
    internal static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, 4 * MaxChars));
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
        try { text = text.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { }   // a lone surrogate: keep the text as it is
        return Fit(text);
    }

    // Whole text elements within MaxChars units.
    private static string Fit(string s)
    {
        if (s.Length <= MaxChars) return s;
        var sb = new StringBuilder(MaxChars);
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext())
        {
            string element = e.GetTextElement();
            if (sb.Length + element.Length > MaxChars) break;
            sb.Append(element);
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>The tags of the library's song files, by (mod folder, source as written). Immutable.</summary>
internal sealed class SongTagIndex
{
    public static readonly SongTagIndex Empty = new(new Dictionary<(string, string), SongTags>());

    private readonly IReadOnlyDictionary<(string Mod, string Source), SongTags> tags;

    public SongTagIndex(IReadOnlyDictionary<(string Mod, string Source), SongTags> tags) => this.tags = tags;

    public int Count => tags.Count;

    /// <summary>The same tags for the same files (a pass that found nothing new publishes nothing).</summary>
    public bool SameAs(SongTagIndex other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other.Count != Count) return false;
        foreach (var (k, v) in tags)
            if (!other.tags.TryGetValue(k, out var o) || !Equals(o, v)) return false;
        return true;
    }

    /// <summary>The source comparer the index keys use: the mod folder ordinal, the source path ignoring case.</summary>
    public static readonly IEqualityComparer<(string Mod, string Source)> KeyComparer = new Comparer();

    /// <summary>The tags of a song's file (its <see cref="SongSource.PickSource"/>), or null.</summary>
    public SongTags? For(string modDirectory, IReadOnlyDictionary<string, string>? songFiles)
    {
        if (tags.Count == 0 || SongSource.PickSource(songFiles) is not { } source) return null;
        return tags.TryGetValue((modDirectory, source), out var t) ? t : null;
    }

    private sealed class Comparer : IEqualityComparer<(string Mod, string Source)>
    {
        public bool Equals((string Mod, string Source) x, (string Mod, string Source) y) =>
            string.Equals(x.Mod, y.Mod, StringComparison.Ordinal) && string.Equals(x.Source, y.Source, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Mod, string Source) k) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(k.Mod), StringComparer.OrdinalIgnoreCase.GetHashCode(k.Source));
    }
}
