using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.ModUpdate.Wings;

/// <summary>
/// The wing event DJ Pickles up to V6.587 had in every dance. Later releases fire the wings from a shared timeline, so a
/// dance that still has its own shows a second pair that can't be adjusted. Ported from the Playlist Editor (docs/adr/0005).
/// </summary>
internal static class TmbWings
{
    public const string EffectPath = "vfx/pickles18.avfx";

    /// <summary>The whole path, whatever its slashes and case.</summary>
    public static bool IsWingPath(string path) =>
        string.Equals(path.Replace('\\', '/').TrimStart('/'), EffectPath, StringComparison.OrdinalIgnoreCase);

    public static bool FiresWings(TmbTimeline t) => WingEvents(t).Count > 0;

    private static List<TmbEntry> WingEvents(TmbTimeline t) => t.Entries.Where(e => TmbTimeline.IsEffect(e.Magic) && e.Fields.Count > 0).Where(e =>
    {
        try { return IsWingPath(t.EffectPath(e)); }
        catch (WingFormatException) { return false; }   // a broken pointer; the rebuild refuses it
    }).ToList();

    /// <summary>The effects at least half of the published dances play: what the DJ block is recognised by. Never the wings.</summary>
    public static HashSet<string> DjEffects(IReadOnlyCollection<TmbTimeline> dances)
    {
        var shared = dances.SelectMany(t => t.Entries.Where(e => TmbTimeline.IsEffect(e.Magic)).Select(t.EffectPath)
                                             .Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                           .GroupBy(p => p, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= (dances.Count + 1) / 2).Select(g => g.Key);
        return shared.Where(p => !IsWingPath(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The timeline without its old wing event. Throws unless that is the one event for the path, a C012 in a track of the
    /// DJ block with other DJ effects (alone, it may be the dancer's own), and nothing else changes with it.
    /// </summary>
    public static byte[] Strip(byte[] timeline, IReadOnlySet<string> djEffects)
    {
        var before = new TmbTimeline(timeline);
        var events = WingEvents(before);
        if (events.Count != 1 || events[0].Magic != TmbTimeline.Effect) throw new WingFormatException("not the DJ mod's wing event");
        var wing = events[0];
        var home = DjTracks(before, djEffects).Where(ids => ids.Contains(wing.Id)).ToList();
        if (home.Count != 1 || home[0].All(id => id == wing.Id)) throw new WingFormatException("the wing event isn't in the DJ block");

        var drop = TmbRemoval.WithEmptiedTracks(before, wing.Offset);
        var result = TmbRemoval.Remove(before, drop);
        var after = new TmbTimeline(result);
        if (FiresWings(after) || after.BrokenPaths().Any()) throw new WingFormatException("the wing event couldn't be taken out");
        AssertOnlyRemoved(before, after, drop);
        return result;
    }

    /// <summary>The first actor's last tracks, as far back as they play nothing but DJ effects (or the wings): their items.</summary>
    private static List<short[]> DjTracks(TmbTimeline t, IReadOnlySet<string> djEffects)
    {
        var found = new List<short[]>();
        if (djEffects.Count == 0 || t.Entries.FirstOrDefault(e => e.Magic == TmbTimeline.Actor && e.Fields.Count > 0) is not { } actor) return found;
        var byId = new Dictionary<short, TmbEntry>();
        foreach (var e in t.Entries)
            if (TmbTimeline.HasId(e.Magic)) byId[e.Id] = e;
        foreach (short id in t.Ids(actor).Reverse())
        {
            if (!byId.TryGetValue(id, out var track) || track.Magic != TmbTimeline.Track) continue;
            var items = t.Ids(track);
            if (items.Length == 0 || !items.All(i => byId.TryGetValue(i, out var e) && TmbTimeline.IsEffect(e.Magic)
                    && t.EffectPath(e) is var p && (djEffects.Contains(p) || IsWingPath(p)))) break;
            found.Add(items);
        }
        return found;
    }

    /// <summary>Every other entry has its old bytes and data; only ids, pointers and list lengths may differ.</summary>
    private static void AssertOnlyRemoved(TmbTimeline before, TmbTimeline after, HashSet<int> drop)
    {
        var kept = before.Entries.Where(e => !drop.Contains(e.Offset)).ToList();
        var gone = before.Entries.Where(e => drop.Contains(e.Offset)).Select(e => e.Id).ToHashSet();
        var oldAt = Positions(kept);
        var newAt = Positions(after.Entries);
        bool same = kept.Count == after.Entries.Count && kept.Zip(after.Entries).All(p =>
            p.First.Magic == p.Second.Magic && Masked(before, p.First).AsSpan().SequenceEqual(Masked(after, p.Second))
            && p.First.Fields.All(f => f.Kind == TmbFieldKind.Ids
                ? before.Ids(p.First, f).Where(id => !gone.Contains(id)).Select(id => oldAt.GetValueOrDefault(id, -1))
                        .SequenceEqual(after.Ids(p.Second, f).Select(id => newAt.GetValueOrDefault(id, -1)))
                : before.Data(p.First, f).SequenceEqual(after.Data(p.Second, f))));
        if (!same) throw new WingFormatException("something else would change");
    }

    private static Dictionary<short, int> Positions(IReadOnlyList<TmbEntry> entries)
    {
        var at = new Dictionary<short, int>();
        for (int i = 0; i < entries.Count; i++)
            if (TmbTimeline.HasId(entries[i].Magic)) at[entries[i].Id] = i;
        return at;
    }

    /// <summary>The entry's bytes, with all a rebuild rewrites set to zero.</summary>
    private static byte[] Masked(TmbTimeline t, TmbEntry e)
    {
        var bytes = t.Bytes[e.Offset..(e.Offset + e.Size)];
        var body = bytes.AsSpan(TmbTimeline.EntryHeader);
        if (TmbTimeline.HasId(e.Magic) && body.Length >= 2) body[..2].Clear();
        foreach (var f in e.Fields)
        {
            body.Slice(f.At, 4).Clear();
            if (f.CountAt >= 0) body.Slice(f.CountAt, 4).Clear();
        }
        return bytes;
    }
}
