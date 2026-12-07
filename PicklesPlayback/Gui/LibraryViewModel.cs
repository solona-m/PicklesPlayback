using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

/// <summary>Library filter and selection state. The filtered list is cached and rebuilt only when an input changes.</summary>
internal sealed class LibraryViewModel(Action<EditCommand> post)
{
    private readonly HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<SongKey> selected = new();
    private int version;
    private (SongLibrary? Library, int Version) cachedFor;
    private IReadOnlyList<Song> rows = Array.Empty<Song>();

    public string Name { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public int BpmMin { get; private set; }
    public int BpmMax { get; private set; }
    public string? Group { get; private set; }
    public bool Compatible { get; private set; }
    public SongSort Sort { get; private set; } = SongSort.Library;
    public bool Descending { get; private set; }
    public IReadOnlySet<string> Keys => keys;
    public IReadOnlySet<SongKey> Selected => selected;
    public int Recomputes { get; private set; }
    public string? Message { get; private set; }

    public void SetName(string v) { if (v != Name) { Name = v; version++; } }
    public void SetArtist(string v) { if (v != Artist) { Artist = v; version++; } }
    public void SetBpm(int min, int max)
    {
        min = Math.Clamp(min, 0, 999);
        max = Math.Clamp(max, 0, 999);
        if (min == BpmMin && max == BpmMax) return;
        (BpmMin, BpmMax) = (min, max);
        version++;
    }
    public void SetGroup(string? g) { if (g != Group) { Group = g; version++; } }
    public void SetCompatible(bool c) { if (c != Compatible) { Compatible = c; version++; } }
    public void SetSort(SongSort by, bool descending)
    {
        if (by == Sort && descending == Descending) return;
        (Sort, Descending) = (by, descending);
        version++;
    }

    public void ToggleKey(string code)
    {
        if (!keys.Remove(code)) keys.Add(code);
        version++;
    }

    public void ClearFilters()
    {
        Name = Artist = "";
        BpmMin = BpmMax = 0;
        Group = null;
        keys.Clear();
        Compatible = false;
        version++;
    }

    public LibraryFilter Filter => new(Name, Artist, BpmMin > 0 ? BpmMin : null, BpmMax > 0 ? BpmMax : null, Group,
                                       new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase), Compatible);

    /// <summary>Keys the compatible toggle adds (for the wheel's highlight).</summary>
    public IReadOnlySet<string> CompatibleKeys => Compatible ? Filter.EffectiveKeys() : new HashSet<string>();

    public IReadOnlyList<Song> Rows(SongLibrary library)
    {
        if (cachedFor.Library == library && cachedFor.Version == version) return rows;
        cachedFor = (library, version);
        Recomputes++;
        rows = SongSorter.Sort(Filter.Apply(library.Songs), Sort, Descending);
        selected.RemoveWhere(k => library.Get(k) == null);
        return rows;
    }

    public void ToggleSelected(SongKey key, bool additive)
    {
        if (!additive)
        {
            bool only = selected.Count == 1 && selected.Contains(key);
            selected.Clear();
            if (!only) selected.Add(key);
            return;
        }
        if (!selected.Remove(key)) selected.Add(key);
    }

    public void ClearSelection() => selected.Clear();

    public void Add(SongKey key) => post(new EditCommand.AddToQueue(new[] { key }));

    /// <summary>Adds the selected songs in the order they're shown.</summary>
    public void AddSelected(SongLibrary library)
    {
        var keysInOrder = Rows(library).Where(s => selected.Contains(s.Key)).Select(s => s.Key).ToList();
        if (keysInOrder.Count == 0) return;
        post(new EditCommand.AddToQueue(keysInOrder));
        selected.Clear();
    }

    public void AddAllShown(SongLibrary library)
    {
        var shown = Rows(library).Select(s => s.Key).ToList();
        if (shown.Count > 0) post(new EditCommand.AddToQueue(shown));
    }

    /// <summary>A hint while Penumbra hasn't loaded songs that are on disk, or null.</summary>
    public static string? NotLoadedHint(SongLibrary library)
    {
        int n = library.Songs.Count(s => s.Flags.HasFlag(SongFlag.NotLoaded));
        if (n == 0) return null;
        return (n == 1 ? "1 song isn't" : $"{n} songs aren't")
               + " loaded in Penumbra yet. Reload the mod in Penumbra (or turn on the editor's auto-reload).";
    }

    /// <summary>Why a song can't play, or null.</summary>
    public static string? Reason(Song s) =>
        s.Flags.HasFlag(SongFlag.DuplicateName) ? Messages.DuplicateName
        : s.Flags.HasFlag(SongFlag.NotLoaded) ? Messages.NotLoaded
        : null;

    public static string Safe(string text) => LogText.StripPaths(text);
}
