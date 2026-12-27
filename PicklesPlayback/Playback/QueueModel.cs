using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Playback;

public enum EntryStatus { Ok, Stale, Unplayable, Failed }

/// <summary>An Auto mix: whether the order changed, how many songs were mixed, and the known key or BPM jumps left.</summary>
internal sealed record MixResult(bool Changed, int Mixed, int Jumps);

public sealed class QueueEntry(Guid entryId, SongKey key)
{
    public Guid EntryId { get; } = entryId;
    public SongKey Key { get; internal set; } = key;
    public EntryStatus Status { get; internal set; } = EntryStatus.Ok;
    public string? Reason { get; internal set; }
    public bool Playable => Status == EntryStatus.Ok;

    /// <summary>The dances and VFX this song changes when it starts. A new entry has none.</summary>
    internal Cue Cue { get; set; } = Cue.Empty;
}

/// <summary>
/// The queue: a list with a pointer (held by the engine), not a pop. Entries stay after they play, every entry has
/// its own id so duplicates are distinct, and the playing entry can't be removed.
/// </summary>
internal sealed class QueueModel
{
    public const int MaxEntries = 2000;

    private readonly List<QueueEntry> entries = new();

    public IReadOnlyList<QueueEntry> Entries => entries;
    public int Count => entries.Count;

    /// <summary>Bumped on every change that should be saved (order, keys, membership).</summary>
    public int Version { get; private set; }

    /// <summary>Bumped when an entry's status changes (not saved, but the UI redraws its rows).</summary>
    public int StatusVersion { get; private set; }

    public QueueEntry? Find(Guid id) => entries.FirstOrDefault(e => e.EntryId == id);

    public int IndexOf(Guid id) => entries.FindIndex(e => e.EntryId == id);

    /// <summary>Adds at the end. Refused as a whole (null message = ok) when it would pass the cap.</summary>
    public string? Add(IEnumerable<SongKey> keys)
    {
        var list = keys.ToList();
        if (entries.Count + list.Count > MaxEntries) return string.Format(Strings.Queue.CapFmt, MaxEntries);
        if (list.Count == 0) return null;
        foreach (var k in list) entries.Add(new QueueEntry(Guid.NewGuid(), k));
        Version++;
        return null;
    }

    /// <summary>Inserts the keys as a block right after <paramref name="anchor"/> (at the top when it's null or unknown).</summary>
    public string? InsertAfter(Guid? anchor, IEnumerable<SongKey> keys)
    {
        var list = keys.ToList();
        if (entries.Count + list.Count > MaxEntries) return string.Format(Strings.Queue.CapFmt, MaxEntries);
        if (list.Count == 0) return null;
        int at = anchor is { } a && IndexOf(a) is var i and >= 0 ? i + 1 : 0;
        entries.InsertRange(at, list.Select(k => new QueueEntry(Guid.NewGuid(), k)));
        Version++;
        return null;
    }

    /// <summary>Inserts before an entry; null or a gone id means the end. Refused as a whole past the cap.</summary>
    public string? InsertBefore(Guid? before, IEnumerable<SongKey> keys)
    {
        var list = keys.ToList();
        if (entries.Count + list.Count > MaxEntries) return string.Format(Strings.Queue.CapFmt, MaxEntries);
        if (list.Count == 0) return null;
        int at = before is { } b && IndexOf(b) is var i and >= 0 ? i : entries.Count;
        entries.InsertRange(at, list.Select(k => new QueueEntry(Guid.NewGuid(), k)));
        Version++;
        return null;
    }

    public bool Move(Guid id, int delta)
    {
        int i = IndexOf(id), j = i + delta;
        if (i < 0 || j < 0 || j >= entries.Count) return false;
        (entries[i], entries[j]) = (entries[j], entries[i]);
        Version++;
        return true;
    }

    /// <summary>Sorts the queue by a column (stable; songs without the value go last). Entry ids, and so the playing song, are kept.</summary>
    public bool SortBy(SongSort by, bool descending, EnergyOverrides? overrides = null)
    {
        var bySong = new Dictionary<Song, QueueEntry>(ReferenceEqualityComparer.Instance);
        foreach (var e in entries)
            bySong[new Song(e.Key, "", SongNameParser.Parse(e.Key.OptionName), Array.Empty<string>(), SongFlag.None)] = e;
        var sorted = SongSorter.Sort(bySong.Keys, by, descending, overrides).Select(s => bySong[s]).ToList();
        if (sorted.SequenceEqual(entries)) return false;
        entries.Clear();
        entries.AddRange(sorted);
        Version++;
        return true;
    }

    /// <summary>
    /// Auto mix: reorders the playable entries after <paramref name="after"/> (the whole queue when it's null or gone) so
    /// each mixes into the next (<see cref="MixPlanner"/>). The anchor and everything above it stay; entries that can't
    /// play keep their exact rows (a pending failure retry still finds its place); playable songs with no key, BPM or
    /// energy follow the mixed ones in their old order (so two copies of such a song can end up side by side). Entry ids are kept. Null, and nothing changes, with fewer than 2 songs to mix.
    /// <paramref name="shape"/> is how the energy moves through the mixed songs.
    /// </summary>
    public MixResult? MixAfter(Guid? after, EnergyOverrides? overrides = null, MixShape shape = MixShape.Mountain)
    {
        var energies = overrides ?? EnergyOverrides.Empty;
        int anchor = after is { } a ? IndexOf(a) : -1;
        var slots = new List<int>();
        var chained = new List<QueueEntry>();
        var tracks = new List<MixTrack>();
        var noData = new List<QueueEntry>();
        for (int i = anchor + 1; i < entries.Count; i++)
        {
            var e = entries[i];
            if (!e.Playable) continue;
            slots.Add(i);
            var t = TrackOf(e.Key, energies);
            if (t.HasData) { chained.Add(e); tracks.Add(t); }
            else noData.Add(e);
        }
        if (chained.Count < 2) return null;

        var mix = MixPlanner.Order(anchor >= 0 ? TrackOf(entries[anchor].Key, energies) : null, tracks, shape, KeyRunUpTo(anchor, energies));
        var placed = mix.Order.Select(k => chained[k]).Concat(noData).ToList();
        bool changed = false;
        for (int s = 0; s < slots.Count; s++)
        {
            if (ReferenceEquals(entries[slots[s]], placed[s])) continue;
            entries[slots[s]] = placed[s];
            changed = true;
        }
        if (changed) Version++;
        return new MixResult(changed, chained.Count, mix.Jumps);
    }

    /// <summary>How many songs in a row, ending with the anchor, share its key. Rows that can't play weren't heard, so they don't count.</summary>
    private int KeyRunUpTo(int anchor, EnergyOverrides energies)
    {
        if (anchor < 0 || TrackOf(entries[anchor].Key, energies).Code is not { } code) return 1;
        int run = 1;
        for (int i = anchor - 1; i >= 0; i--)
        {
            if (!entries[i].Playable) continue;
            if (TrackOf(entries[i].Key, energies).Code != code) break;
            run++;
        }
        return run;
    }

    private static MixTrack TrackOf(SongKey key, EnergyOverrides energies)
    {
        var p = SongNameParser.Parse(key.OptionName);
        return MixTrack.Of(p.CamelotCode, p.Bpm, energies.OverrideOf(key.ModDirectory, key.GroupName, p.Base) ?? p.Energy, key);
    }

    /// <summary>Moves an entry so it ends up at <paramref name="index"/> (clamped). Drag and drop.</summary>
    public bool MoveTo(Guid id, int index)
    {
        int i = IndexOf(id);
        if (i < 0) return false;
        index = Math.Clamp(index, 0, entries.Count - 1);
        if (index == i) return false;
        var e = entries[i];
        entries.RemoveAt(i);
        entries.Insert(index, e);
        Version++;
        return true;
    }

    public bool Remove(Guid id, Guid? playing)
    {
        if (id == playing) return false;
        int i = IndexOf(id);
        if (i < 0) return false;
        entries.RemoveAt(i);
        Version++;
        return true;
    }

    /// <summary>Removes everything except the entry to keep (the playing one), if any.</summary>
    public void Clear(Guid? keep)
    {
        int before = entries.Count;
        entries.RemoveAll(e => e.EntryId != keep);
        if (entries.Count != before) Version++;
    }

    public string? Replace(IReadOnlyList<SongKey> keys)
    {
        if (keys.Count > MaxEntries) return string.Format(Strings.Queue.CapFmt, MaxEntries);
        entries.Clear();
        foreach (var k in keys) entries.Add(new QueueEntry(Guid.NewGuid(), k));
        Version++;
        return null;
    }

    public string? Append(IReadOnlyList<SongKey> keys) => Add(keys);

    /// <summary>
    /// Replaces the queue with saved items and their cues. <paramref name="otherCueChanges"/>: the cue changes kept
    /// elsewhere (saved queues), checked with these against the total cap; null (the startup restore) skips the check.
    /// </summary>
    public string? Replace(IReadOnlyList<QueueItemData> items, int? otherCueChanges)
    {
        var valid = items.Where(i => i != null && i.IsValid).ToList();
        if (valid.Count > MaxEntries) return string.Format(Strings.Queue.CapFmt, MaxEntries);
        if (otherCueChanges is { } others && others + CueCount(valid) > Configuration.MaxSavedCueChanges)
            return string.Format(Strings.Cue.TotalCapFmt, Configuration.MaxSavedCueChanges);
        entries.Clear();
        foreach (var i in valid) entries.Add(new QueueEntry(Guid.NewGuid(), i.ToKey()) { Cue = Cue.From(i.Cue) });
        Version++;
        return null;
    }

    /// <summary>Adds saved items and their cues at the end, checked against the entry and total cue caps.</summary>
    public string? Append(IReadOnlyList<QueueItemData> items, int otherCueChanges)
    {
        var valid = items.Where(i => i != null && i.IsValid).ToList();
        if (entries.Count + valid.Count > MaxEntries) return string.Format(Strings.Queue.CapFmt, MaxEntries);
        if (otherCueChanges + CueChangeCount + CueCount(valid) > Configuration.MaxSavedCueChanges)
            return string.Format(Strings.Cue.TotalCapFmt, Configuration.MaxSavedCueChanges);
        if (valid.Count == 0) return null;
        foreach (var i in valid) entries.Add(new QueueEntry(Guid.NewGuid(), i.ToKey()) { Cue = Cue.From(i.Cue) });
        Version++;
        return null;
    }

    private static int CueCount(IEnumerable<QueueItemData> items) => items.Sum(i => Cue.From(i.Cue).Changes.Count);

    /// <summary>Cue changes across the whole queue.</summary>
    public int CueChangeCount => entries.Sum(e => e.Cue.Changes.Count);

    /// <summary>Every entry's id and cue, in queue order (the fold's input).</summary>
    public IReadOnlyList<CuePlayed> CueRows => entries.Select(e => new CuePlayed(e.EntryId, e.Cue)).ToList();

    /// <summary>Every entry's cue, in queue order.</summary>
    public IReadOnlyList<Cue> Cues => entries.Select(e => e.Cue).ToList();

    /// <summary>The entries with these ids, in queue order; gone ids are skipped.</summary>
    public IReadOnlyList<QueueEntry> EntriesOf(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        return entries.Where(e => set.Contains(e.EntryId)).ToList();
    }

    /// <summary>
    /// Edits the cues of these entries. Refused as a whole (a message) when a cue would pass the per-song caps or the
    /// queue and <paramref name="otherCueChanges"/> (saved queues) would pass the total. Null = done or nothing to do.
    /// </summary>
    public string? EditCue(IReadOnlyList<Guid> ids, CueEdit edit, CueModCatalog catalog, int otherCueChanges)
    {
        var targets = EntriesOf(ids);
        if (targets.Count == 0) return null;
        var one = edit switch { CueEdit.Set s => s.Change, CueEdit.SetDance d => d.Change, _ => null };
        if (one != null && one.Options.Count > Configuration.MaxCueOptions)
            return string.Format(Strings.Cue.TooManyOptionsFmt, Configuration.MaxCueOptions);
        if (edit is CueEdit.Replace { Cue: var rep } && rep.Changes.Any(c => c.Options.Count > Configuration.MaxCueOptions))
            return string.Format(Strings.Cue.TooManyOptionsFmt, Configuration.MaxCueOptions);
        var next = targets.Select(e => edit.ApplyTo(e.Cue, catalog)).ToList();
        for (int i = 0; i < targets.Count; i++)
            if (next[i].Changes.Count > Configuration.MaxCueChanges && next[i].Changes.Count > targets[i].Cue.Changes.Count)
                return string.Format(Strings.Cue.TooManyChangesFmt, Configuration.MaxCueChanges);
        int before = targets.Sum(e => e.Cue.Changes.Count), after = next.Sum(c => c.Changes.Count);
        if (after > before && otherCueChanges + CueChangeCount - before + after > Configuration.MaxSavedCueChanges)
            return string.Format(Strings.Cue.TotalCapFmt, Configuration.MaxSavedCueChanges);
        bool changed = false;
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].Cue.SameAs(next[i])) continue;
            targets[i].Cue = next[i];
            changed = true;
        }
        if (changed) Version++;
        return null;
    }

    /// <summary>The first playable entry after <paramref name="after"/> (from the start when null). No wrap.</summary>
    public QueueEntry? NextPlayable(Guid? after)
    {
        int start = after is { } a ? IndexOf(a) + 1 : 0;
        if (after != null && start == 0) return null; // unknown id
        for (int i = start; i < entries.Count; i++)
            if (entries[i].Playable) return entries[i];
        return null;
    }

    public QueueEntry? PreviousPlayable(Guid before)
    {
        int start = IndexOf(before) - 1;
        for (int i = start; i >= 0; i--)
            if (entries[i].Playable) return entries[i];
        return null;
    }

    public QueueEntry? FirstPlayable() => NextPlayable(null);

    /// <summary>
    /// Re-checks every entry against a new library: missing songs go Stale, flagged songs Unplayable, a song renamed only
    /// by stats suffixes gets its key updated (returns true then, so the queue is saved). Failed entries get another chance.
    /// </summary>
    public bool Revalidate(SongLibrary library)
    {
        bool renamed = false;
        foreach (var e in entries)
        {
            var (song, newKey) = library.Resolve(e.Key);
            if (song == null) { Mark(e, EntryStatus.Stale, Messages.EntryStale); continue; }
            if (newKey != null) { e.Key = newKey; renamed = true; }
            if (song.Flags.HasFlag(SongFlag.DuplicateName)) Mark(e, EntryStatus.Unplayable, Messages.DuplicateName);
            else if (song.Flags.HasFlag(SongFlag.NotLoaded)) Mark(e, EntryStatus.Unplayable, Messages.NotLoaded);
            else Mark(e, EntryStatus.Ok, null);
        }
        if (renamed) Version++;
        return renamed;
    }

    public void Mark(QueueEntry e, EntryStatus status, string? reason)
    {
        if (e.Status == status && e.Reason == reason) return;
        e.Status = status;
        e.Reason = reason;
        StatusVersion++;
    }

    /// <summary>A key renamed outside <see cref="Revalidate"/> (by the engine at play time).</summary>
    public void Rekey(QueueEntry e, SongKey key)
    {
        e.Key = key;
        Version++;
    }

    /// <summary>The autoplay delay's share of a set of this many songs: one delay between each two.</summary>
    public static TimeSpan DelayTime(int songs, float delaySeconds) =>
        songs < 2 ? TimeSpan.Zero : TimeSpan.FromSeconds(Configuration.ClampDelay(delaySeconds)) * (songs - 1);

    /// <summary>
    /// Known lengths summed from an entry on (inclusive) with the autoplay delays between those songs, plus how many
    /// entries have no known length (their delays count).
    /// </summary>
    public (TimeSpan Known, int Unknown) RemainingTime(Func<SongKey, TimeSpan?> length, Guid? from, float delaySeconds)
    {
        int start = from is { } f ? Math.Max(0, IndexOf(f)) : 0;
        var total = TimeSpan.Zero;
        int unknown = 0, songs = 0;
        for (int i = start; i < entries.Count; i++)
        {
            if (!entries[i].Playable) continue;
            songs++;
            if (length(entries[i].Key) is { } l) total += l;
            else unknown++;
        }
        return (total + DelayTime(songs, delaySeconds), unknown);
    }

    public List<QueueItemData> ToData() => entries.Select(e =>
    {
        var d = QueueItemData.From(e.Key);
        d.Cue = e.Cue.ToData();
        return d;
    }).ToList();

    public static IReadOnlyList<SongKey> KeysOf(IEnumerable<QueueItemData> items) =>
        items.Where(i => i.IsValid).Select(i => i.ToKey()).ToList();
}
