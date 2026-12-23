using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PicklesPlayback.Library;

/// <summary>
/// A song option's name split into its base and the stats the editor appends, plus the song file's own
/// <see cref="Tags"/> when it has them (docs/design/song-tags.md). Tags change only what is shown: <see cref="Base"/>
/// stays the option name's base (energy overrides and renames match on it), and the stats always come from the name.
/// </summary>
internal sealed record ParsedSongName(string Base, IReadOnlyList<string> Segments, int? Bpm, string? CamelotCode,
                                      string? KeyName, TimeSpan? Length, int? Energy = null)
{
    /// <summary>The song file's TITLE/ARTIST, cleaned; null when it has none (the name is used then).</summary>
    public SongTags? Tags { get; init; }

    /// <summary>The tag title; without tags the first " - " part (often the title, sometimes the artist).</summary>
    public string Primary => Tags?.Title ?? (Segments.Count > 0 ? Segments[0] : Base);

    /// <summary>The tag artist ("" when the file has a title only); without tags every part after the first, joined back with " - ".</summary>
    public string Rest => Tags != null ? Tags.Artist : string.Join(" - ", Segments.Skip(1));

    /// <summary>The name as rows show it: "Title - Artist" (or the title alone) from the tags, else the base name.</summary>
    public string Display => Tags is { } t ? (t.Artist.Length > 0 ? t.Title + " - " + t.Artist : t.Title) : Base;

    /// <summary>This name with other tags; the same instance when they are equal.</summary>
    public ParsedSongName WithTags(SongTags? tags) => Equals(Tags, tags) ? this : this with { Tags = tags };
}

/// <summary>
/// Reads the suffixes the editor writes: " [E7]", " (128 BPM)", then " [8A Am]" (code and/or key), then " (hh:mm:ss)".
/// Names written by hand have them in any order, so they are peeled from the end as they come, each kind once; the first
/// ending that isn't one of them, or repeats one, stays in the base with everything before it. A trailing [...] only
/// counts when it reads as an energy or a key.
/// </summary>
internal static class SongNameParser
{
    private static readonly Regex TrailingLength = new(@" \((\d{2}):(\d{2}):(\d{2})\)$", RegexOptions.CultureInvariant);
    private static readonly Regex TrailingBracket = new(@" \[([^\[\]]+)\]$", RegexOptions.CultureInvariant);
    private static readonly Regex TrailingBpm = new(@" \((\d+) BPM\)$", RegexOptions.CultureInvariant);
    private static readonly Regex CamelotCodePattern = new(@"^(1[0-2]|[1-9])[ABab]$", RegexOptions.CultureInvariant);
    private static readonly Regex TrailingEnergy = new(@" \[[Ee](10|[1-9])\]$", RegexOptions.CultureInvariant);

    public static ParsedSongName Parse(string? name)
    {
        string s = name ?? "";
        TimeSpan? length = null;
        string? code = null, key = null;
        int? bpm = null, energy = null;

        bool hadLength = false, hadBpm = false;
        while (true)
        {
            Match m;
            if (!hadLength && (m = TrailingLength.Match(s)).Success)
            {
                hadLength = true;
                length = TryParseLength(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
            }
            else if (!hadBpm && (m = TrailingBpm.Match(s)).Success)
            {
                hadBpm = true;
                if (int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, null, out int b) && b is >= 1 and <= 999)
                    bpm = b;
            }
            else if (energy == null && (m = TrailingEnergy.Match(s)).Success)
                energy = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            else if (code == null && (m = TrailingBracket.Match(s)).Success && TryReadKey(m.Groups[1].Value, out var c, out var k)) (code, key) = (c, k);
            else break;
            s = s[..m.Index];
        }

        string baseName = s.Trim();
        var segments = baseName.Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return new ParsedSongName(baseName, segments.Length == 0 ? new[] { baseName } : segments, bpm, code, key, length, energy);
    }

    /// <summary>The base name only: stats suffixes removed.</summary>
    public static string BaseName(string? name) => Parse(name).Base;

    private static TimeSpan? TryParseLength(string h, string mi, string se)
    {
        int hours = int.Parse(h, System.Globalization.CultureInfo.InvariantCulture);
        int minutes = int.Parse(mi, System.Globalization.CultureInfo.InvariantCulture);
        int seconds = int.Parse(se, System.Globalization.CultureInfo.InvariantCulture);
        if (minutes > 59 || seconds > 59) return null;
        var t = new TimeSpan(hours, minutes, seconds);
        return t > TimeSpan.Zero ? t : null;
    }

    /// <summary>"8A Am", "3B C# Major", "Am" or "11A" read as a key; "Remix" doesn't. An explicit code wins over the name.</summary>
    internal static bool TryReadKey(string inner, out string? code, out string? keyName)
    {
        code = null;
        keyName = null;
        string t = (inner ?? "").Trim();
        if (t.Length == 0) return false;
        int space = t.IndexOf(' ');
        string first = space < 0 ? t : t[..space];
        string rest = t;
        if (CamelotCodePattern.IsMatch(first))
        {
            code = first.ToUpperInvariant();
            rest = space < 0 ? "" : t[(space + 1)..].Trim();
            if (rest.Length == 0) { keyName = Camelot.KeyName(code); return true; }
            if (Camelot.Code(rest) == null) { code = null; return false; }
            keyName = rest;
            return true;
        }
        string? fromName = Camelot.Code(rest);
        if (fromName == null) return false;
        code = fromName;
        keyName = rest;
        return true;
    }
}
