using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

/// <summary>Library filter and selection state. The filtered list is cached and rebuilt only when an input changes.</summary>
/// <summary>A library row: a folder (one Penumbra group) or a song inside an open folder.</summary>
internal sealed record LibraryRow(string FolderKey, string Label, int Count, bool Open, Song? Song)
{
    public bool IsFolder => Song == null;
}

internal sealed class LibraryViewModel(Action<EditCommand> post)
{
    private readonly HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<SongKey> selected = new();
    private SongKey? anchor;   // the last song clicked into the selection: where a Shift-click range starts
    private int version;
    private (SongLibrary? Library, int Version) cachedFor;
    private IReadOnlyList<Song> rows = Array.Empty<Song>();
    private readonly HashSet<string> openFolders = new(StringComparer.Ordinal);
    // folders the DJ closed while a filter shows its matches open; a filter change the DJ makes opens them again
    private readonly HashSet<string> filterClosed = new(StringComparer.Ordinal);
    private bool anyFolderOpen;   // set with the cached folder rows
    private int foldersVersion;
    private (SongLibrary? Library, int Version, int Folders) folderCacheFor;
    private IReadOnlyList<LibraryRow> folderRows = Array.Empty<LibraryRow>();

    public string Name { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public int BpmMin { get; private set; }
    public int BpmMax { get; private set; }
    public string? Group { get; private set; }
    public bool Compatible { get; private set; }
    public int EnergyMin { get; private set; }
    public int EnergyMax { get; private set; }
    private EnergyOverrides energies = EnergyOverrides.Empty;
    public SongSort Sort { get; private set; } = SongSort.Library;
    public bool Descending { get; private set; }
    public IReadOnlySet<string> Keys => keys;
    public IReadOnlySet<SongKey> Selected => selected;
    public int Recomputes { get; private set; }
    public string? Message { get; private set; }

    public void SetName(string v) { if (v != Name) { Name = v; FilterChanged(); } }
    public void SetArtist(string v) { if (v != Artist) { Artist = v; FilterChanged(); } }
    public void SetBpm(int min, int max)
    {
        min = Math.Clamp(min, 0, 999);
        max = Math.Clamp(max, 0, 999);
        if (min == BpmMin && max == BpmMax) return;
        (BpmMin, BpmMax) = (min, max);
        FilterChanged();
    }
    /// <summary>0 means no limit.</summary>
    public void SetEnergy(int min, int max)
    {
        min = Math.Clamp(min, 0, 10);
        max = Math.Clamp(max, 0, 10);
        if (min == EnergyMin && max == EnergyMax) return;
        (EnergyMin, EnergyMax) = (min, max);
        FilterChanged();
    }

    /// <summary>The snapshot's overrides; a new set (only made on a change) re-filters and re-sorts.</summary>
    public void UseOverrides(EnergyOverrides? overrides)
    {
        overrides ??= EnergyOverrides.Empty;
        if (ReferenceEquals(overrides, energies)) return;
        energies = overrides;
        version++;
    }

    public int? EnergyOf(Song s) => energies.EnergyOf(s);
    public bool IsOverridden(Song s) => energies.OverrideOf(s) != null;

    /// <summary>The song's energy and whether it's the DJ's own, with one lookup.</summary>
    public (int? Energy, bool Own) EnergyCell(Song s) => energies.OverrideOf(s) is { } own ? (own, true) : (s.Parsed.Energy, false);

    public static string EnergyTooltip(int? energy, bool overridden) =>
        energy is not { } e ? Strings.Library.EnergyTipNone
        : overridden ? string.Format(Strings.Library.EnergyTipOwnFmt, e)
        : string.Format(Strings.Library.EnergyTipNameFmt, e);

    public void SetGroup(string? g) { if (g != Group) { Group = g; FilterChanged(); } }
    public void SetCompatible(bool c) { if (c != Compatible) { Compatible = c; FilterChanged(); } }
    /// <summary>Whether the songs are in Penumbra's order (no column sort).</summary>
    public bool InPenumbraOrder => Sort == SongSort.Library && !Descending;

    private bool sortResetPending;

    /// <summary>Back to Penumbra's order; the table clears its own sort when it next takes <see cref="TakeSortReset"/>.</summary>
    public void ResetSort()
    {
        SetSort(SongSort.Library, false);
        sortResetPending = true;
    }

    /// <summary>Whether a reset waits for the table to clear its sort; true once per <see cref="ResetSort"/>.</summary>
    public bool TakeSortReset()
    {
        bool r = sortResetPending;
        sortResetPending = false;
        return r;
    }

    public void SetSort(SongSort by, bool descending)
    {
        if (by == Sort && descending == Descending) return;
        (Sort, Descending) = (by, descending);
        version++;
    }

    public void ToggleKey(string code)
    {
        if (!keys.Remove(code)) keys.Add(code);
        FilterChanged();
    }

    public void ClearFilters()
    {
        Name = Artist = "";
        BpmMin = BpmMax = 0;
        EnergyMin = EnergyMax = 0;
        Group = null;
        keys.Clear();
        Compatible = false;
        FilterChanged();
    }

    /// <summary>Re-filters; unless <paramref name="reopen"/> is false, folders closed under the old filter open again.</summary>
    private void FilterChanged(bool reopen = true)
    {
        version++;
        if (reopen) filterClosed.Clear();
    }

    private bool Filtering => Filter.IsActive;

    public const int CompatibleBpmRange = 10;
    public const int CompatibleWidenBelow = 20;

    /// <summary>One step wider than the set range, for when few songs show.</summary>
    public static int WideEnergyRange(int range) => Math.Clamp(range + 1, 1, 10);

    public static string? CompatibleBlockedReason(int? bpm, string? code, int? energy) =>
        bpm == null && !ValidCode(code) && ValidEnergy(energy) == null ? Messages.NoBpmKeyOrEnergy : null;

    /// <summary>What Filter compatible will set, clear and hide, and what stays.</summary>
    public static string? CompatibleHint(int? bpm, string? code, int? energy, int range)
    {
        range = Configuration.ClampEnergyRange(range);
        if (CompatibleBlockedReason(bpm, code, energy) != null) return null;
        bool key = ValidCode(code);
        int? e = ValidEnergy(energy);
        var h = Strings.Library;
        var sets = new List<string>();
        var hidden = new List<string>();
        if (bpm is { } b) { sets.Add(string.Format(h.HintSetsBpmFmt, Math.Max(0, b - CompatibleBpmRange), Math.Min(999, b + CompatibleBpmRange))); hidden.Add(h.HintHiddenBpm); }
        if (e is { } en)
        {
            var (narrow, wide) = (EnergyBounds(en, range), EnergyBounds(en, WideEnergyRange(range)));
            sets.Add(wide != narrow
                ? string.Format(h.HintSetsEnergyWideFmt, EnergyText(narrow), wide.Min, wide.Max, CompatibleWidenBelow)
                : string.Format(h.HintSetsEnergyFmt, EnergyText(narrow)));
        }
        if (key) { sets.Add(string.Format(h.HintSetsKeysFmt, code)); hidden.Add(h.HintHiddenKey); }
        if (e != null) hidden.Add(h.HintHiddenEnergy);
        string text = string.Format(h.HintSetsFmt, Join(sets, h.HintJoinAndFmt, h.HintListSeparator));
        if (bpm == null) text += h.HintNoBpm;
        if (!key) text += h.HintNoKey;
        if (e == null) text += h.HintNoEnergy;
        text += string.Format(h.HintHiddenFmt, Join(hidden, h.HintJoinOrFmt, h.HintListSeparator));
        return text + h.HintStay;
    }

    // "a", "a and b", "a, b and c"
    private static string Join(List<string> parts, string joinFmt, string separator) =>
        parts.Count == 1 ? parts[0] : string.Format(joinFmt, string.Join(separator, parts.Take(parts.Count - 1)), parts[^1]);

    private static bool ValidCode(string? code) => code != null && Camelot.Compatible(code).Count > 0;
    private static int? ValidEnergy(int? e) => e is >= 1 and <= 10 ? e : null;
    private static (int Min, int Max) EnergyBounds(int e, int range) => (Math.Max(1, e - range), Math.Min(10, e + range));
    private static string EnergyText((int Min, int Max) b) => b.Min == b.Max ? $"{b.Min}" : $"{b.Min}-{b.Max}";

    /// <summary>
    /// BPM within ±10, the song's key plus compatible keys, and energy within the set range (one wider when that shows
    /// fewer than 20 songs; cleared when the song has none). Name and artist are left alone. The width is decided once, here.
    /// </summary>
    public void FilterCompatible(SongLibrary library, int? bpm, string? code, int? energy, int range, bool reopen = true)
    {
        range = Configuration.ClampEnergyRange(range);
        if (CompatibleBlockedReason(bpm, code, energy) != null) return;
        if (bpm is { } b) (BpmMin, BpmMax) = (Math.Max(0, b - CompatibleBpmRange), Math.Min(999, b + CompatibleBpmRange));
        else (BpmMin, BpmMax) = (0, 0);   // as for energy below: an old filter would hide this song
        keys.Clear();
        if (ValidCode(code))
        {
            keys.Add(code!);
            Compatible = true;
        }
        if (ValidEnergy(energy) is { } e)
        {
            var narrow = EnergyBounds(e, range);
            var wide = EnergyBounds(e, WideEnergyRange(range));
            (EnergyMin, EnergyMax) = narrow;
            // counted after BPM and keys are set, with every other filter as it is
            if (wide != narrow && library.Songs.Count > 0 && Filter.Apply(library.Songs, energies).Take(CompatibleWidenBelow).Count() < CompatibleWidenBelow)
                (EnergyMin, EnergyMax) = wide;
        }
        else (EnergyMin, EnergyMax) = (0, 0);   // an old range would hide this song
        FilterChanged(reopen);
    }

    private bool autoFilterCompatible;
    private int queued;
    private bool nextLandsAtEnd;
    private int energyRange = Configuration.DefaultCompatibleEnergyRange;

    /// <summary>This frame's settings and queue state, for the filter that follows an add.</summary>
    public void UseQueueState(bool autoFilterCompatible, int energyRange, int queued, bool nextLandsAtEnd) =>
        (this.autoFilterCompatible, this.energyRange, this.queued, this.nextLandsAtEnd) = (autoFilterCompatible, energyRange, queued, nextLandsAtEnd);

    // the last posted song is now the end of the queue, unless the queue would refuse the add
    private void AfterAdd(SongLibrary library, IReadOnlyList<SongKey> posted)
    {
        if (!autoFilterCompatible || posted.Count == 0 || queued + posted.Count > QueueModel.MaxEntries) return;
        if (library.Get(posted[^1]) is { } song) FilterCompatible(library, song.Parsed.Bpm, song.Parsed.CamelotCode, EnergyOf(song), energyRange, reopen: false);   // folders the DJ closed stay closed
    }

    // right-click menu
    private bool menuRequested;
    private bool menuOnSelected;
    public LibraryRow? MenuRow { get; private set; }
    public void OpenMenu(LibraryRow row)
    {
        if (Dragging) return;
        MenuRow = row;
        menuOnSelected = row.Song != null && selected.Contains(row.Song.Key);
        menuRequested = true;
    }
    public bool TakeMenuRequest() { bool r = menuRequested; menuRequested = false; return r; }
    public void CloseMenu() { MenuRow = null; menuRequested = false; }

    /// <summary>The songs the menu acts on: the selection when the clicked song is in it, else that song, or a folder's shown songs.</summary>
    public IReadOnlyList<SongKey> MenuKeys(SongLibrary library) =>
        MenuRow is { } row ? KeysFor(library, row, menuOnSelected) : Array.Empty<SongKey>();

    // a folder's shown songs, the shown selection when the song is in it, else that song
    private IReadOnlyList<SongKey> KeysFor(SongLibrary library, LibraryRow row, bool onSelected)
    {
        if (row.Song == null) return Rows(library).Where(s => FolderKeyOf(s.Key) == row.FolderKey).Select(s => s.Key).ToList();
        if (onSelected) return Rows(library).Where(s => selected.Contains(s.Key)).Select(s => s.Key).ToList();
        return new[] { row.Song.Key };
    }

    // ---- drag songs into the queue

    private bool pressUsed;     // this press already added by double-click
    private bool dragOnSelected;
    public bool Dragging { get; private set; }
    public IReadOnlyList<SongKey> DragKeys { get; private set; } = Array.Empty<SongKey>();
    public string DragLabel { get; private set; } = "";
    public int? DropSlot { get; private set; }

    public void BeginDrag(SongLibrary library, LibraryRow row)
    {
        if (Dragging || pressUsed) return;
        bool onSelected = row.Song != null && selected.Contains(row.Song.Key);
        var keys = KeysFor(library, row, onSelected);
        if (keys.Count == 0) return;
        (Dragging, DragKeys, dragOnSelected, DropSlot) = (true, keys, onSelected, null);
        DragLabel = keys.Count == 1 ? Safe(library.Get(keys[0])?.Parsed.Display ?? row.Label) : string.Format(Strings.Library.DragLabelFmt, keys.Count);
    }

    public void HoverSlot(int slot) { if (Dragging) DropSlot = slot; }
    public void ClearDropSlot() => DropSlot = null;

    /// <summary>Drops at the hovered slot, if any; always ends the drag and the press.</summary>
    public void MouseUp(SongLibrary library, IReadOnlyList<QueueRow> queue, bool libraryLoaded)
    {
        if (Dragging && DropSlot is { } slot && libraryLoaded)
        {
            bool atEnd = slot >= queue.Count;
            post(new EditCommand.InsertBefore(DragKeys, atEnd ? null : queue[slot].EntryId));
            if (atEnd) AfterAdd(library, DragKeys);
            if (dragOnSelected) foreach (var k in DragKeys) selected.Remove(k);
        }
        CancelDrag();
    }

    public void CancelDrag()
    {
        (Dragging, DragKeys, DragLabel, DropSlot, dragOnSelected, pressUsed) = (false, Array.Empty<SongKey>(), "", null, false, false);
    }

    public static string MenuLabel(string verb, int count) => count > 1 ? string.Format(Strings.Library.MenuLabelFmt, verb, count) : verb;

    public void QueueAtEnd(SongLibrary library) => PostMenu(library, keys => new EditCommand.AddToQueue(keys), true);
    public void QueueNext(SongLibrary library) => PostMenu(library, keys => new EditCommand.QueueNext(keys), nextLandsAtEnd);

    /// <summary>Sets (1..10) or clears the DJ's energy on the menu's songs; the selection stays.</summary>
    public void SetMenuEnergy(SongLibrary library, int? energy)
    {
        var keysToPost = MenuKeys(library);
        if (keysToPost.Count > 0) post(new EditCommand.SetEnergyOverride(keysToPost, energy));
        CloseMenu();
    }

    public bool MenuHasOverride(SongLibrary library) =>
        MenuKeys(library).Any(k => library.Get(k) is { } s && energies.OverrideOf(s) != null);

    private void PostMenu(SongLibrary library, Func<IReadOnlyList<SongKey>, EditCommand> make, bool atEnd)
    {
        var keysToPost = MenuKeys(library);
        if (keysToPost.Count > 0) post(make(keysToPost));
        if (atEnd) AfterAdd(library, keysToPost);
        if (menuOnSelected) foreach (var k in keysToPost) selected.Remove(k);   // picks the filters hide stay, like Add selected
        CloseMenu();
    }

    public LibraryFilter Filter => new(Name, Artist, BpmMin > 0 ? BpmMin : null, BpmMax > 0 ? BpmMax : null, Group,
                                       new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase), Compatible,
                                       EnergyMin > 0 ? EnergyMin : null, EnergyMax > 0 ? EnergyMax : null);

    /// <summary>Keys the compatible toggle adds (for the wheel's highlight).</summary>
    public IReadOnlySet<string> CompatibleKeys => Compatible ? Filter.EffectiveKeys() : new HashSet<string>();

    public IReadOnlyList<Song> Rows(SongLibrary library)
    {
        if (cachedFor.Library == library && cachedFor.Version == version) return rows;
        cachedFor = (library, version);
        Recomputes++;
        rows = SongSorter.Sort(Filter.Apply(library.Songs, energies), Sort, Descending, energies);
        selected.RemoveWhere(k => library.Get(k) == null);
        return rows;
    }

    public static string FolderKeyOf(SongKey key) => key.ModDirectory + "/" + key.GroupName;

    /// <summary>
    /// Opens or closes a folder. While a filter is on, folders with matches start open, and this closes (or reopens) one
    /// until the DJ changes the filter; the folders opened without a filter come back when it is cleared.
    /// </summary>
    public void ToggleFolder(string folderKey)
    {
        var set = Filtering ? filterClosed : openFolders;
        if (!set.Remove(folderKey)) set.Add(folderKey);
        foldersVersion++;
    }

    /// <summary>Whether any folder is shown open.</summary>
    public bool AnyFolderOpen(SongLibrary library)
    {
        FolderRows(library);
        return anyFolderOpen;
    }

    /// <summary>Closes every folder, the ones a filter shows open too (until the DJ changes the filter).</summary>
    public void CollapseAll(SongLibrary library)
    {
        bool changed = openFolders.Count > 0;
        openFolders.Clear();
        if (Filtering)
            foreach (var row in FolderRows(library))
                if (row.IsFolder && row.Open) changed |= filterClosed.Add(row.FolderKey);
        if (changed) foldersVersion++;
    }

    /// <summary>The filtered songs grouped into folders, one per Penumbra group, in the mod's group order.</summary>
    public IReadOnlyList<LibraryRow> FolderRows(SongLibrary library)
    {
        var songs = Rows(library);
        if (folderCacheFor.Library == library && folderCacheFor.Version == version && folderCacheFor.Folders == foldersVersion) return folderRows;
        folderCacheFor = (library, version, foldersVersion);
        bool filtering = Filtering;
        bool manyMods = library.Groups.Select(g => g.ModDirectory).Distinct().Count() > 1;
        var byFolder = songs.GroupBy(s => FolderKeyOf(s.Key)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var list = new List<LibraryRow>();
        anyFolderOpen = false;
        foreach (var g in library.Groups)
        {
            string key = g.ModDirectory + "/" + g.Name;
            if (!byFolder.TryGetValue(key, out var inFolder) || inFolder.Count == 0) continue;
            bool open = filtering ? !filterClosed.Contains(key) : openFolders.Contains(key);
            anyFolderOpen |= open;
            string label = manyMods ? $"{g.Name}  ·  {inFolder[0].ModName}" : g.Name;
            list.Add(new LibraryRow(key, label, inFolder.Count, open, null));
            if (open) list.AddRange(inFolder.Select(s => new LibraryRow(key, s.Parsed.Display, 1, true, s)));
        }
        return folderRows = list;
    }

    /// <summary>Adds a folder's shown songs, in the order they're shown.</summary>
    public void AddFolder(SongLibrary library, string folderKey)
    {
        pressUsed = true;
        var shown = Rows(library).Where(s => FolderKeyOf(s.Key) == folderKey).Select(s => s.Key).ToList();
        if (shown.Count > 0) post(new EditCommand.AddToQueue(shown));
        AfterAdd(library, shown);
    }

    public void ToggleSelected(SongKey key, bool additive)
    {
        if (!additive)
        {
            bool only = selected.Count == 1 && selected.Contains(key);
            selected.Clear();
            if (!only) { selected.Add(key); anchor = key; }
            return;
        }
        if (!selected.Remove(key)) selected.Add(key);
        if (selected.Contains(key)) anchor = key;
    }

    /// <summary>
    /// Shift-click: adds every shown song from the last one selected (the anchor) to this one, keeping the rest of the
    /// selection. The anchor counts only while it's still selected and shown; otherwise just this song is added.
    /// </summary>
    public void SelectRange(SongLibrary library, SongKey key)
    {
        var shown = FolderRows(library).Where(r => r.Song != null).Select(r => r.Song!.Key).ToList();
        int to = shown.IndexOf(key);
        if (to < 0) { selected.Add(key); anchor = key; return; }
        int from = anchor is { } a && selected.Contains(a) && shown.IndexOf(a) is >= 0 and var i ? i : to;
        for (int j = Math.Min(from, to); j <= Math.Max(from, to); j++) selected.Add(shown[j]);
        anchor = key;
    }

    public void ClearSelection() => selected.Clear();

    public void Add(SongLibrary library, SongKey key)
    {
        pressUsed = true;
        var keysToPost = new[] { key };
        post(new EditCommand.AddToQueue(keysToPost));
        AfterAdd(library, keysToPost);
    }

    /// <summary>Selected songs the filters show (the ones Add selected adds).</summary>
    public int SelectedShown(SongLibrary library) => selected.Count == 0 ? 0 : Rows(library).Count(s => selected.Contains(s.Key));

    /// <summary>Adds the selected songs in the order they're shown; ones hidden by the filters stay selected.</summary>
    public void AddSelected(SongLibrary library)
    {
        var keysInOrder = Rows(library).Where(s => selected.Contains(s.Key)).Select(s => s.Key).ToList();
        if (keysInOrder.Count == 0) return;
        post(new EditCommand.AddToQueue(keysInOrder));
        foreach (var k in keysInOrder) selected.Remove(k);
        AfterAdd(library, keysInOrder);
    }

    /// <summary>ImGui treats "##" in a label as the start of its ID; keep it visible.</summary>
    public static string Label(string text)
    {
        var s = text;
        while (s.Contains("##", StringComparison.Ordinal)) s = s.Replace("##", "# #", StringComparison.Ordinal);
        return s.EndsWith('#') ? s + " " : s;   // an appended "##id" mustn't join a trailing '#'
    }

    public void AddAllShown(SongLibrary library)
    {
        var shown = Rows(library).Select(s => s.Key).ToList();
        if (shown.Count > 0) post(new EditCommand.AddToQueue(shown));
        AfterAdd(library, shown);
    }

    /// <summary>A hint while Penumbra hasn't loaded songs that are on disk, or null.</summary>
    private (SongLibrary? Library, int Generation, string? Hint) hintFor;

    /// <summary>The not-loaded hint, worked out once per library instance and language.</summary>
    public string? CachedNotLoadedHint(SongLibrary library)
    {
        if (hintFor.Library != library || hintFor.Generation != Strings.Generation)
            hintFor = (library, Strings.Generation, NotLoadedHint(library));
        return hintFor.Hint;
    }

    public static string? NotLoadedHint(SongLibrary library)
    {
        int n = library.Songs.Count(s => s.Flags.HasFlag(SongFlag.NotLoaded));
        if (n == 0) return null;
        return n == 1 ? Strings.Library.NotLoadedOne : string.Format(Strings.Library.NotLoadedManyFmt, n);
    }

    /// <summary>Why a song can't play, or null.</summary>
    public static string? Reason(Song s) =>
        s.Flags.HasFlag(SongFlag.DuplicateName) ? Messages.DuplicateName
        : s.Flags.HasFlag(SongFlag.NotLoaded) ? Messages.NotLoaded
        : null;

    public static string Safe(string text) => LogText.StripPaths(text);
}
