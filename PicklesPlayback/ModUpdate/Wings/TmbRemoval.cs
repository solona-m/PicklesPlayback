using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PicklesPlayback.ModUpdate.Wings;

/// <summary>
/// Rebuilds a timeline without some of its entries. The game takes only one layout and drops any other without a word:
/// ids are positions, tracks come before items, and the pool is all floats, then all id lists, then all strings, with
/// no gaps. Ported from the Playlist Editor's TmbSplice (docs/adr/0005).
/// </summary>
internal static class TmbRemoval
{
    /// <summary>The given entries, plus every track they leave empty.</summary>
    public static HashSet<int> WithEmptiedTracks(TmbTimeline t, int entryOffset)
    {
        var drop = new HashSet<int> { entryOffset };
        var ids = t.Entries.Where(e => e.Offset == entryOffset).Select(e => e.Id).ToHashSet();
        foreach (var track in t.Entries.Where(e => e.Magic == TmbTimeline.Track))
            if (t.Ids(track) is { Length: > 0 } items && items.All(ids.Contains)) drop.Add(track.Offset);
        return drop;
    }

    public static byte[] Remove(TmbTimeline t, HashSet<int> drop)
    {
        if (t.UnclaimedBytes() > TmbTimeline.PoolSlack) throw new WingFormatException("some of the timeline can't be read");
        if (t.BrokenPaths().Any(e => !drop.Contains(e.Offset))) throw new WingFormatException("an effect path is broken");

        var kept = t.Entries.Where(e => !drop.Contains(e.Offset)).ToList();
        var gone = t.Entries.Where(e => drop.Contains(e.Offset) && TmbTimeline.HasId(e.Magic)).Select(e => e.Id).ToHashSet();
        var newId = new Dictionary<short, short>();
        foreach (var e in kept)
            if (TmbTimeline.HasId(e.Magic) && !newId.TryAdd(e.Id, (short)(newId.Count + 1))) throw new WingFormatException("two entries share an id");

        var bytes = new List<byte>(t.Bytes.Length);
        bytes.AddRange(t.Bytes.AsSpan(0, TmbTimeline.Header));
        var fields = new List<(int Body, TmbEntry Entry, TmbField Field)>();
        foreach (var e in kept)
        {
            int body = bytes.Count + TmbTimeline.EntryHeader;
            bytes.AddRange(t.Bytes.AsSpan(e.Offset, e.Size));
            fields.AddRange(e.Fields.Select(f => (body, e, f)));
        }
        int entriesEnd = bytes.Count;

        var pointers = new List<(int At, int Value)>();
        void Pool(TmbFieldKind kind, Action<int, TmbEntry, TmbField> write)
        {
            foreach (var (body, e, f) in fields.Where(x => x.Field.Kind == kind)) write(body, e, f);
        }
        Pool(TmbFieldKind.Floats, (body, e, f) =>
        {
            pointers.Add((body + f.At, bytes.Count - body));
            bytes.AddRange(t.Data(e, f));
        });
        Pool(TmbFieldKind.Ids, (body, e, f) =>
        {
            var ids = t.Ids(e, f).Where(id => !gone.Contains(id)).ToList();
            pointers.Add((body + f.At, bytes.Count - body));
            pointers.Add((body + f.CountAt, ids.Count));
            foreach (short id in ids)
                bytes.AddRange(BitConverter.GetBytes(newId.TryGetValue(id, out short to) ? to : throw new WingFormatException("a list names a missing entry")));
        });
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);   // each text once
        Pool(TmbFieldKind.String, (body, e, f) =>
        {
            string text = Encoding.Latin1.GetString(t.Data(e, f));
            if (!Ascii.IsValid(text)) throw new WingFormatException("a path isn't ASCII");
            if (!strings.TryGetValue(text, out int at))
            {
                strings[text] = at = bytes.Count;
                bytes.AddRange(t.Data(e, f));
                bytes.Add(0);
            }
            pointers.Add((body + f.At, at - body));
        });

        var result = bytes.ToArray();
        BitConverter.TryWriteBytes(result.AsSpan(4), result.Length);
        BitConverter.TryWriteBytes(result.AsSpan(8), kept.Count);
        foreach (var (at, value) in pointers) BitConverter.TryWriteBytes(result.AsSpan(at), value);
        int pos = TmbTimeline.Header;
        foreach (var e in kept)
        {
            if (TmbTimeline.HasId(e.Magic) && e.Size >= TmbTimeline.EntryHeader + 2) BitConverter.TryWriteBytes(result.AsSpan(pos + TmbTimeline.EntryHeader), newId[e.Id]);
            pos += e.Size;
        }
        AssertLayout(new TmbTimeline(result), entriesEnd);
        return result;
    }

    /// <summary>The game's layout rules, checked on what was written.</summary>
    private static void AssertLayout(TmbTimeline t, int entriesEnd)
    {
        short expected = 1;
        bool item = false;
        foreach (var e in t.Entries)
        {
            if (e.Magic == TmbTimeline.Track && item) throw new WingFormatException("a track follows an item");
            item |= e.Magic != TmbTimeline.Track && !TmbTimeline.IsSkeleton(e.Magic);
            if (TmbTimeline.HasId(e.Magic) && e.Id != expected++) throw new WingFormatException("ids out of order");
        }
        if (t.EntriesEnd != entriesEnd || t.UnclaimedBytes() != 0) throw new WingFormatException("the rebuilt pool has gaps");
    }
}
