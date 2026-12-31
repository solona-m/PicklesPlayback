using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PicklesPlayback.ModUpdate.Wings;

/// <summary>An effect call to add: its path, start frame and bind points; everything else is as the DJ mods' own calls have it.</summary>
internal readonly record struct TmbCall(string Path, short Time, short BindA, short BindB, short BindC, short BindD);

/// <summary>
/// Adds effect calls to a timeline, on tracks of their own under its first actor, by the Playlist Editor's TmbSplice rules
/// (docs/adr/0005). Only a plain timeline is written here: <see cref="TmbRemoval.Remove"/> puts it in the one layout the
/// game takes, and checks it. The entries that were there keep their data.
/// </summary>
internal static class TmbAppend
{
    private const int MaxItems = 1024, EffectSize = 72, TrackSize = 24, Duration = 30, Visibility = 3;
    private static readonly HashSet<int> Nothing = new();

    /// <param name="tracks">Each new track's calls. No call: the timeline comes back only put in order.</param>
    public static byte[] Add(TmbTimeline t, IReadOnlyList<IReadOnlyList<TmbCall>> tracks)
    {
        var plain = TmbRemoval.Remove(t, Nothing);   // refuses what it can't read
        tracks = tracks.Where(x => x.Count > 0).ToList();
        if (tracks.Count == 0) return plain;
        t = new TmbTimeline(plain);   // ids are now 1, 2, 3… and tracks come before items
        var actor = t.Entries.FirstOrDefault(e => e.Magic == TmbTimeline.Actor && e.Fields.Count > 0) ?? throw new WingFormatException("no actor");
        int items = t.Entries.Count(e => e.Magic != TmbTimeline.Track && !TmbTimeline.IsSkeleton(e.Magic));
        if (items + tracks.Sum(x => x.Count) > MaxItems) throw new WingFormatException("too many entries");

        var entries = t.Entries.Select(e => (Bytes: t.Bytes.AsSpan(e.Offset, e.Size).ToArray(),
                                             Data: e.Fields.Select(f => (Field: f, Bytes: Data(t, e, f))).ToList())).ToList();
        short next = (short)(t.Entries.Where(e => TmbTimeline.HasId(e.Magic)).Max(e => e.Id) + 1);
        var trackIds = tracks.Select((_, i) => (short)(next + i)).ToList();
        next += (short)tracks.Count;

        var (tracksField, listed) = entries[IndexOf(t, actor)].Data[0];
        entries[IndexOf(t, actor)].Data[0] = (tracksField, [.. listed, .. Raw(trackIds)]);
        // After the last track, or the last of the skeleton when there is none.
        int at = t.Entries.Select((e, i) => (e, i)).Last(x => x.e.Magic == TmbTimeline.Track || TmbTimeline.IsSkeleton(x.e.Magic)).i + 1;
        foreach (var (track, id) in tracks.Zip(trackIds))
        {
            entries.Insert(at++, (Entry(TmbTimeline.Track, TrackSize, id), [(new TmbField(4, TmbFieldKind.Ids, 8), Raw(track.Select((_, i) => (short)(next + i))))]));
            foreach (var call in track) entries.Add(Effect(call, next++));
        }
        var added = new TmbTimeline(TmbRemoval.Remove(new TmbTimeline(Write(entries)), Nothing));

        // Without the new entries (the last tracks and the last items) it must be the old timeline again, byte for byte.
        var drop = added.Entries.Where(e => e.Magic == TmbTimeline.Track).TakeLast(tracks.Count).Concat(added.Entries.TakeLast(tracks.Sum(x => x.Count)))
            .Select(e => e.Offset).ToHashSet();
        if (added.BrokenPaths().Any() || !TmbRemoval.Remove(added, drop).AsSpan().SequenceEqual(plain)) throw new WingFormatException("the added calls changed the timeline");
        return added.Bytes;
    }

    private static int IndexOf(TmbTimeline t, TmbEntry e) => t.Entries.TakeWhile(x => x.Offset != e.Offset).Count();

    // A string with its NUL: what goes into the pool.
    private static byte[] Data(TmbTimeline t, TmbEntry e, TmbField f) =>
        f.Kind == TmbFieldKind.String ? [.. t.Data(e, f), 0] : t.Data(e, f).ToArray();

    private static byte[] Raw(IEnumerable<short> ids) => ids.SelectMany(BitConverter.GetBytes).ToArray();
    private static byte[] Raw(params float[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

    private static byte[] Entry(string magic, int size, short id)
    {
        var e = new byte[size];
        Encoding.ASCII.GetBytes(magic).CopyTo(e, 0);
        BitConverter.TryWriteBytes(e.AsSpan(4), size);
        BitConverter.TryWriteBytes(e.AsSpan(TmbTimeline.EntryHeader), id);
        return e;
    }

    // At scale 1, not turned, moved or tinted.
    private static (byte[] Bytes, List<(TmbField Field, byte[] Bytes)> Data) Effect(TmbCall call, short id)
    {
        var e = Entry(TmbTimeline.Effect, EffectSize, id);
        var body = e.AsSpan(TmbTimeline.EntryHeader);
        BitConverter.TryWriteBytes(body[2..], call.Time);
        BitConverter.TryWriteBytes(body[4..], Duration);
        BitConverter.TryWriteBytes(body[16..], call.BindA);
        BitConverter.TryWriteBytes(body[18..], call.BindB);
        BitConverter.TryWriteBytes(body[20..], call.BindC);
        BitConverter.TryWriteBytes(body[22..], call.BindD);
        BitConverter.TryWriteBytes(body[56..], Visibility);
        return (e,
        [
            (new TmbField(12, TmbFieldKind.String), [.. Encoding.ASCII.GetBytes(call.Path), 0]),
            (new TmbField(24, TmbFieldKind.Floats, 28), Raw(1f, 1f, 1f)),
            (new TmbField(32, TmbFieldKind.Floats, 36), Raw(0f, 0f, 0f)),
            (new TmbField(40, TmbFieldKind.Floats, 44), Raw(0f, 0f, 0f)),
            (new TmbField(48, TmbFieldKind.Floats, 52), Raw(1f, 1f, 1f, 1f)),
        ]);
    }

    private static byte[] Write(List<(byte[] Bytes, List<(TmbField Field, byte[] Bytes)> Data)> entries)
    {
        int pool = TmbTimeline.Header + entries.Sum(e => e.Bytes.Length), at = TmbTimeline.Header;
        var data = new List<byte>();
        foreach (var (bytes, fields) in entries)
        {
            var body = bytes.AsSpan(TmbTimeline.EntryHeader);
            foreach (var (f, d) in fields)
            {
                BitConverter.TryWriteBytes(body[f.At..], pool + data.Count - at - TmbTimeline.EntryHeader);
                if (f.CountAt >= 0) BitConverter.TryWriteBytes(body[f.CountAt..], d.Length / (f.Kind == TmbFieldKind.Floats ? 4 : 2));
                data.AddRange(d);
            }
            at += bytes.Length;
        }
        return [.. "TMLB"u8, .. BitConverter.GetBytes(pool + data.Count), .. BitConverter.GetBytes(entries.Count), .. entries.SelectMany(e => e.Bytes), .. data];
    }
}
