using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;

namespace PicklesPlayback.Playback;

/// <summary>A queue entry whose dances &amp; VFX were folded in, and its cue at that time (used once the entry is gone).</summary>
internal readonly record struct CuePlayed(Guid EntryId, Cue Cue);

/// <summary>One cue of a fold. <see cref="QueueIndex"/>: the entry's row now, or null when it was removed.</summary>
internal readonly record struct CueStep(Guid EntryId, Cue Cue, int? QueueIndex);

/// <summary>
/// Which cues are on at a song: the ones already played this set, in the order they were applied, then the queue rows
/// up to the song. So removing, moving or sorting songs that already played doesn't undo what they changed. Pure: the
/// switch (<see cref="CueApplier"/>) and the panel use the same steps (docs/design/dances-and-vfx.md).
/// </summary>
internal static class CueHistory
{
    /// <summary>
    /// The steps through queue row <paramref name="target"/>, which is always the last one. <paramref name="played"/>: the
    /// steps of the last apply, or empty (then every row from the top counts). Queued entries use their cue as it is now.
    /// </summary>
    public static IReadOnlyList<CueStep> Steps(IReadOnlyList<CuePlayed> played, IReadOnlyList<CuePlayed> queue, int target)
    {
        var index = new Dictionary<Guid, int>(queue.Count);
        for (int i = 0; i < queue.Count; i++) index[queue[i].EntryId] = i;
        CueStep Row(int i) => new(queue[i].EntryId, queue[i].Cue, i);
        CueStep Old(CuePlayed p) => index.TryGetValue(p.EntryId, out int i) ? Row(i) : new(p.EntryId, p.Cue, null);

        var id = queue[target].EntryId;
        var steps = new List<CueStep>();
        if (played.Count == 0)
        {
            for (int i = 0; i < target; i++) steps.Add(Row(i));
        }
        else if (played[^1].EntryId == id)   // Apply now
        {
            steps.AddRange(played.SkipLast(1).Select(Old));
        }
        else
        {
            // Where the last applied song is; removed: where the nearest one before it is.
            int at = -1;
            for (int k = played.Count - 1; k >= 0 && at < 0; k--) at = index.GetValueOrDefault(played[k].EntryId, -1);
            var known = played.Select(p => p.EntryId).ToList();
            if (target > at)
            {
                steps.AddRange(played.Select(Old));
                var had = known.ToHashSet();
                for (int i = at + 1; i < target; i++) if (!had.Contains(queue[i].EntryId)) steps.Add(Row(i));
            }
            else
            {
                int upTo = known.IndexOf(id);   // back to a song that was applied: what was on before it
                if (upTo < 0) upTo = known.FindLastIndex(p => index.TryGetValue(p, out int i) && i < target) + 1;
                steps.AddRange(played.Take(upTo).Select(Old));
            }
        }
        steps.RemoveAll(x => x.EntryId == id);   // a song played again counts once, last
        steps.Add(Row(target));
        return steps;
    }

    /// <summary>The cues to give <see cref="CueFolding.Fold"/>: the steps' first, then every other queued one, which only
    /// adds to the groups Cue-cumber manages.</summary>
    public static IReadOnlyList<Cue> FoldInput(IReadOnlyList<CueStep> steps, IReadOnlyList<CuePlayed> queue)
    {
        var used = steps.Select(x => x.EntryId).ToHashSet();
        return steps.Select(x => x.Cue).Concat(queue.Where(q => !used.Contains(q.EntryId)).Select(q => q.Cue)).ToList();
    }

    /// <summary>What is on just before queue row <paramref name="target"/> plays, with every index a queue row (what a
    /// removed song set has none, as if it was on at Play).</summary>
    public static CueFoldResult Before(IReadOnlyList<CuePlayed> played, IReadOnlyList<CuePlayed> queue, int target, CueModCatalog catalog,
                                       CueValues initial, IReadOnlySet<(string Mod, string Group)>? touched)
    {
        var steps = Steps(played, queue, target);
        var f = CueFolding.Fold(FoldInput(steps, queue), steps.Count - 2, catalog, initial, touched);
        int? Row(int step) => steps[step].QueueIndex;
        return f with
        {
            SetAt = Rows(f.SetAt, Row),
            EnabledFrom = Rows(f.EnabledFrom, Row),
            ConflictOff = Rows(f.ConflictOff, Row),
            NoOff = f.NoOff.Where(x => Row(x.Index) != null).Select(x => (x.Group, Row(x.Index)!.Value)).ToList(),
            CompanionOf = f.CompanionOf.Where(x => Row(x.Value.Index) != null)
                           .ToDictionary(x => x.Key, x => (Row(x.Value.Index)!.Value, x.Value.NeededBy)),
            CompanionProblems = f.CompanionProblems.Where(x => Row(x.Index) != null).Select(x => x with { Index = Row(x.Index)!.Value }).ToList(),
        };
    }

    private static Dictionary<K, int> Rows<K>(IReadOnlyDictionary<K, int> at, Func<int, int?> row) where K : notnull =>
        at.Where(x => row(x.Value) != null).ToDictionary(x => x.Key, x => row(x.Value)!.Value);
}
