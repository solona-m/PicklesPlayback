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
    /// </summary>
    public MixResult? MixAfter(Guid? after, EnergyOverrides? overrides = null)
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

        var mix = MixPlanner.Order(anchor >= 0 ? TrackOf(entries[anchor].Key, energies) : null, tracks);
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

    /// <summary>Known lengths summed from an entry on (inclusive), plus how many entries have no known length.</summary>
    public (TimeSpan Known, int Unknown) RemainingTime(Func<SongKey, TimeSpan?> length, Guid? from)
    {
        int start = from is { } f ? Math.Max(0, IndexOf(f)) : 0;
        var total = TimeSpan.Zero;
        int unknown = 0;
        for (int i = start; i < entries.Count; i++)
        {
            if (!entries[i].Playable) continue;
            if (length(entries[i].Key) is { } l) total += l;
            else unknown++;
        }
        return (total, unknown);
    }

    public List<QueueItemData> ToData() => entries.Select(e => QueueItemData.From(e.Key)).ToList();

    public static IReadOnlyList<SongKey> KeysOf(IEnumerable<QueueItemData> items) =>
        items.Where(i => i.IsValid).Select(i => i.ToKey()).ToList();
}
