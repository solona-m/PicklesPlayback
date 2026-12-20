using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Library;

/// <summary>
/// Library filters; every active one must match. The name text matches the option's base name or the song file's tag
/// title or artist; the artist text matches any " - " part of the name (names are "Title - Artist" as often as
/// "Artist - Title") or the tag artist (docs/design/song-tags.md).
/// </summary>
internal sealed record LibraryFilter(string Name, string Artist, int? BpmMin, int? BpmMax, string? Group,
                                     IReadOnlySet<string> Keys, bool Compatible, int? EnergyMin = null, int? EnergyMax = null)
{
    public static readonly LibraryFilter None = new("", "", null, null, null, new HashSet<string>(), false);

    public bool IsActive =>
        Name.Trim().Length > 0 || Artist.Trim().Length > 0 || BpmMin.HasValue || BpmMax.HasValue || Group != null || Keys.Count > 0
        || EnergyMin.HasValue || EnergyMax.HasValue;

    /// <summary>The selected keys, plus each one's compatible keys when the toggle is on.</summary>
    public IReadOnlySet<string> EffectiveKeys()
    {
        var set = new HashSet<string>(Keys, StringComparer.OrdinalIgnoreCase);
        if (Compatible)
            foreach (var k in Keys) set.UnionWith(Camelot.Compatible(k));
        return set;
    }

    public IEnumerable<Song> Apply(IEnumerable<Song> songs, EnergyOverrides? overrides = null)
    {
        var energies = overrides ?? EnergyOverrides.Empty;
        string name = Name.Trim(), artist = Artist.Trim();
        var keys = Keys.Count > 0 ? EffectiveKeys() : null;
        foreach (var s in songs)
        {
            var p = s.Parsed;
            if (name.Length > 0 && !p.Base.Contains(name, StringComparison.OrdinalIgnoreCase)
                && p.Tags?.Title.Contains(name, StringComparison.OrdinalIgnoreCase) != true
                && p.Tags?.Artist.Contains(name, StringComparison.OrdinalIgnoreCase) != true) continue;
            if (artist.Length > 0 && !p.Segments.Any(seg => seg.Contains(artist, StringComparison.OrdinalIgnoreCase))
                && p.Tags?.Artist.Contains(artist, StringComparison.OrdinalIgnoreCase) != true) continue;
            if ((BpmMin.HasValue || BpmMax.HasValue) && p.Bpm == null) continue;
            if (BpmMin.HasValue && p.Bpm < BpmMin) continue;
            if (BpmMax.HasValue && p.Bpm > BpmMax) continue;
            if (Group != null && !string.Equals(s.Key.GroupName, Group, StringComparison.Ordinal)) continue;
            if (keys != null && (p.CamelotCode == null || !keys.Contains(p.CamelotCode))) continue;
            if (EnergyMin.HasValue || EnergyMax.HasValue)
            {
                int? e = energies.EnergyOf(s);
                if (e == null || e < EnergyMin || e > EnergyMax) continue;
            }
            yield return s;
        }
    }
}

public enum SongSort { Library, Name, Artist, Bpm, Key, Length, Playlist, Energy }

internal static class SongSorter
{
    /// <summary>Stable sort; songs missing the sorted value go last.</summary>
    public static IReadOnlyList<Song> Sort(IEnumerable<Song> songs, SongSort by, bool descending, EnergyOverrides? overrides = null)
    {
        var energies = overrides ?? EnergyOverrides.Empty;
        var list = songs.ToList();
        if (by == SongSort.Library) { if (descending) list.Reverse(); return list; }
        IOrderedEnumerable<Song> ordered = by switch
        {
            SongSort.Name => Order(list, s => s.Parsed.Primary, descending, StringComparer.OrdinalIgnoreCase),
            SongSort.Artist => Order(list, s => s.Parsed.Rest, descending, StringComparer.OrdinalIgnoreCase),
            SongSort.Playlist => Order(list, s => s.Key.GroupName, descending, StringComparer.OrdinalIgnoreCase),
            SongSort.Bpm => list.OrderBy(s => s.Parsed.Bpm == null).ThenBy(s => descending ? -(s.Parsed.Bpm ?? 0) : s.Parsed.Bpm ?? 0),
            SongSort.Key => list.OrderBy(s => s.Parsed.CamelotCode == null)
                                .ThenBy(s => descending ? -Camelot.SortIndex(s.Parsed.CamelotCode) : Camelot.SortIndex(s.Parsed.CamelotCode)),
            SongSort.Energy => list.OrderBy(s => energies.EnergyOf(s) == null)
                                   .ThenBy(s => descending ? -(energies.EnergyOf(s) ?? 0) : energies.EnergyOf(s) ?? 0),
            SongSort.Length => list.OrderBy(s => s.Parsed.Length == null)
                                   .ThenBy(s => descending ? -(s.Parsed.Length ?? TimeSpan.Zero).Ticks : (s.Parsed.Length ?? TimeSpan.Zero).Ticks),
            _ => list.OrderBy(_ => 0),
        };
        return ordered.ToList();
    }

    private static IOrderedEnumerable<Song> Order(List<Song> list, Func<Song, string> key, bool desc, IComparer<string> cmp) =>
        desc ? list.OrderByDescending(key, cmp) : list.OrderBy(key, cmp);
}
