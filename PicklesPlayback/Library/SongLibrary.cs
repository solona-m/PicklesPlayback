using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Library;

/// <summary>A conflicting group, the option that silences it (null when it has none), and the option it had selected.</summary>
internal sealed record Conflict(SongGroup Group, string? OffOption, string? Selected = null);

/// <summary>
/// Immutable index over the selected song mods. Penumbra selects the first option with a given name, so the first
/// occurrence is the playable song and later same-name options are kept but flagged <see cref="SongFlag.DuplicateName"/>.
/// </summary>
internal sealed class SongLibrary
{
    public static readonly SongLibrary Empty = new(Array.Empty<ModReadResult>());

    private readonly Dictionary<SongKey, Song> index = new();
    private readonly Dictionary<(string Mod, string Group, string Base), List<Song>> byBase = new();
    private readonly Dictionary<(string Mod, string Group), SongGroup> groups = new();

    public IReadOnlyList<Song> Songs { get; }
    public IReadOnlyList<SongGroup> Groups { get; }
    public IReadOnlyList<ModReadResult> Mods { get; }

    /// <summary>The song files' tags this library shows (docs/design/song-tags.md).</summary>
    public SongTagIndex Tags { get; }

    public SongLibrary(IEnumerable<ModReadResult> mods) : this(mods.ToList(), null, SongTagIndex.Empty) { }

    public SongLibrary(IEnumerable<ModReadResult> mods, SongTagIndex tags) : this(mods.ToList(), null, tags) { }

    private SongLibrary(IReadOnlyList<ModReadResult> mods, Func<SongKey, bool>? notLoaded, SongTagIndex tags)
    {
        Mods = mods;
        Tags = tags;
        var songs = new List<Song>();
        var groupList = new List<SongGroup>();
        foreach (var mod in mods)
        {
            foreach (var g in mod.Groups)
            {
                if (g.Type != GroupType.Single || !g.Options.Any(o => o.IsSong)) continue;   // Multi groups never hold songs
                if (!groups.TryAdd((g.ModDirectory, g.Name), g)) continue; // a repeated group name: Penumbra uses the first
                groupList.Add(g);
                foreach (var o in g.Options)
                {
                    if (!o.IsSong) continue;
                    var key = new SongKey(g.ModDirectory, g.Name, o.Name);
                    var flags = SongFlag.None;
                    if (index.ContainsKey(key)) flags |= SongFlag.DuplicateName;
                    if (notLoaded != null && notLoaded(key)) flags |= SongFlag.NotLoaded;
                    var parsed = SongNameParser.Parse(o.Name).WithTags(tags.For(g.ModDirectory, o.SongFiles));
                    var song = new Song(key, mod.ModName, parsed, o.GamePaths, flags, o.SongFiles);
                    songs.Add(song);
                    Index(song);
                }
            }
        }
        Songs = songs;
        Groups = groupList;
    }

    // A copy with other tags: the same songs, groups and flags, each name given its file's tags without parsing it again.
    private SongLibrary(SongLibrary from, SongTagIndex tags)
    {
        Mods = from.Mods;
        Groups = from.Groups;
        Tags = tags;
        foreach (var (k, g) in from.groups) groups[k] = g;
        var songs = new List<Song>(from.Songs.Count);
        foreach (var s in from.Songs)
        {
            var parsed = s.Parsed.WithTags(tags.For(s.Key.ModDirectory, s.SongFiles));
            var song = ReferenceEquals(parsed, s.Parsed) ? s : s with { Parsed = parsed };
            songs.Add(song);
            Index(song);
        }
        Songs = songs;
    }

    // The first song with a key is the playable one; only it is found by base name.
    private void Index(Song song)
    {
        if (!index.TryAdd(song.Key, song)) return;
        var b = (song.Key.ModDirectory, song.Key.GroupName, song.Parsed.Base);
        if (!byBase.TryGetValue(b, out var list)) byBase[b] = list = new List<Song>();
        list.Add(song);
    }

    /// <summary>A copy showing these tags; this instance when no song's tags change.</summary>
    public SongLibrary WithTags(SongTagIndex tags)
    {
        if (ReferenceEquals(tags, Tags)) return this;
        bool changed = false;
        foreach (var s in Songs)
            if (!Equals(s.Parsed.Tags, tags.For(s.Key.ModDirectory, s.SongFiles))) { changed = true; break; }
        return changed ? new SongLibrary(this, tags) : this;
    }

    /// <summary>Each song file once: (mod folder, source as written), by <see cref="SongSource.PickSource"/>.</summary>
    public IReadOnlyList<(string Mod, string Source)> SongSources()
    {
        var seen = new HashSet<(string Mod, string Source)>(SongTagIndex.KeyComparer);
        var list = new List<(string Mod, string Source)>();
        foreach (var s in Songs)
            if (SongSource.PickSource(s.SongFiles) is { } source && seen.Add((s.Key.ModDirectory, source)))
                list.Add((s.Key.ModDirectory, source));
        return list;
    }

    /// <summary>The playable (first) song for a key, or null.</summary>
    public Song? Get(SongKey key) => index.TryGetValue(key, out var s) ? s : null;

    public SongGroup? GroupOf(SongKey key) => groups.TryGetValue((key.ModDirectory, key.GroupName), out var g) ? g : null;

    /// <summary>Exact match first; otherwise a unique match on the base name (stats suffixes added later), returned as the new key.</summary>
    public (Song? Song, SongKey? RenamedTo) Resolve(SongKey key)
    {
        if (index.TryGetValue(key, out var exact)) return (exact, null);
        var b = (key.ModDirectory, key.GroupName, SongNameParser.BaseName(key.OptionName));
        if (byBase.TryGetValue(b, out var list) && list.Count == 1) return (list[0], list[0].Key);
        return (null, null);
    }

    /// <summary>Song groups with no Off option and no non-song option: a song switch can't turn them off as a conflict.</summary>
    public IReadOnlyList<SongGroup> GroupsWithoutOff => Groups.Where(g => g.OffOption == null).ToList();

    /// <summary>
    /// Groups other than the song's own whose current selection is a song on a game path the song also uses. Only mods
    /// enabled in the collection count (null settings = no settings there = disabled).
    /// </summary>
    public IReadOnlyList<Conflict> ConflictingGroups(Song song, Func<string, ModState?> settings)
    {
        var result = new List<Conflict>();
        var paths = new HashSet<string>(song.GamePaths, StringComparer.OrdinalIgnoreCase);
        var cache = new Dictionary<string, ModState?>(StringComparer.Ordinal);
        foreach (var g in Groups)
        {
            if (g.ModDirectory == song.Key.ModDirectory && g.Name == song.Key.GroupName) continue;
            if (!cache.TryGetValue(g.ModDirectory, out var state)) cache[g.ModDirectory] = state = settings(g.ModDirectory);
            if (state is not { Enabled: true }) continue;
            string? selected = state.SelectedIn(g.Name);
            if (selected == null || !g.IsSongOption(selected)) continue;
            if (!g.PathsOf(selected).Any(paths.Contains)) continue;
            result.Add(new Conflict(g, g.OffOption, selected));
        }
        return result;
    }

    /// <summary>A copy that flags songs Penumbra doesn't know (the mod wasn't reloaded after an edit).</summary>
    public SongLibrary WithLoadedState(Func<string, IReadOnlyDictionary<string, (string[] Options, int Type)>?> available)
    {
        var lookup = new Dictionary<string, IReadOnlyDictionary<string, (string[] Options, int Type)>?>(StringComparer.Ordinal);
        foreach (var m in Mods) lookup[m.ModDirectory] = available(m.ModDirectory);
        bool NotLoaded(SongKey key)
        {
            if (!lookup.TryGetValue(key.ModDirectory, out var groupsOf) || groupsOf == null) return false; // unknown: don't guess
            return !groupsOf.TryGetValue(key.GroupName, out var g) || !g.Options.Contains(key.OptionName, StringComparer.Ordinal);
        }
        // Same answer as now: keep this instance, so views and queue rows aren't rebuilt every recheck.
        if (Songs.All(s => s.Flags.HasFlag(SongFlag.NotLoaded) == NotLoaded(s.Key))) return this;
        return new SongLibrary(Mods, NotLoaded, Tags);
    }
}
