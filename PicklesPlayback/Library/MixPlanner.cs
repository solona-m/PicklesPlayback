using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Library;

/// <summary>What Auto mix knows about one song. A bad code or an energy outside 1..10 is unknown.</summary>
/// <param name="Song">The song itself, so two queued copies aren't mixed back to back.</param>
internal readonly record struct MixTrack(string? Code, int? Bpm, int? Energy, SongKey? Song = null)
{
    public static MixTrack Of(string? code, int? bpm, int? energy, SongKey? song = null) =>
        new(Camelot.TryParseCode(code, out _, out _) ? code!.Trim().ToUpperInvariant() : null, bpm, energy is >= 1 and <= 10 ? energy : null, song);

    public bool HasData => Code != null || Bpm != null || Energy != null;
}

/// <summary>Indices into the tracks in play order, and how many known key or BPM clashes are left.</summary>
internal sealed record MixOrder(IReadOnlyList<int> Order, int Jumps);

/// <summary>How the energy moves through an Auto mix (saved by name).</summary>
public enum MixShape { Mountain, ExplosiveStart, BigFinish, Waves }

/// <summary>
/// Auto mix: orders songs so each one mixes into the next. A greedy chain: each step takes the song with the lowest
/// key + BPM + energy-shape cost, and a third song in a row in one key costs more than moving to a compatible one.
/// Mountain and Waves aim for an energy per position; Explosive start and Big finish for the loudest song left that could be
/// next, so one that is skipped keeps its pull. Big finish is built from its last song back, except its opener after a played
/// song: that is picked first and aims for the lowest energy. Ties keep the row order, so the result is deterministic and a
/// second run keeps it.
/// </summary>
internal static class MixPlanner
{
    // Key: same 0 (70 for a third in a row and on), compatible (±1 on the ring or relative) 4, unknown 250, a jump 500.
    public const int SameKey = 0, CompatibleKey = 4, LongKeyRun = 70, UnknownKey = 250, KeyJump = 500;
    /// <summary>Songs in a row in one key before another one costs <see cref="LongKeyRun"/>.</summary>
    public const int MaxKeyRun = 2;
    // BPM: Δ ≤ 2 free, 3..10 costs 3 per step, past 10 (a jump) 180 + 6 per step, capped. Unknown 75.
    public const int UnknownBpm = 75, BpmJumpBase = 180, BpmCap = 380;
    // Energy: 4 per step away from the shape's target; a song without energy costs a neutral 12.
    public const int ShapePerStep = 4, NoEnergy = 12, MaxShapeCost = 9 * ShapePerStep;
    /// <summary>The same ±10 BPM that Filter compatible uses; past it a transition counts as a jump.</summary>
    public const int CompatibleBpmGap = 10;
    /// <summary>The same song again right after itself: worse than any key or BPM jump, so copies only meet when nothing else is left.</summary>
    public const int RepeatSong = 1000;

    // Guarantees (tested), each about one pick. Big finish after a previous song: every pick but the join of its 1st and 2nd songs.
    // Clean = a same or compatible key, both BPMs known, Δ ≤ 10, not a third in a row in one key, not a copy of the neighbour.
    // G1 copies aside, a key jump never wins while a same or compatible key is left: 70 + 380 + 36 < 500.
    // G2 energy never buys a counted jump over a clean transition, but it may outweigh a BPM difference within 10.
    // G3 with equal key and BPM costs, the energy nearest the target wins.
    // G4 a clean transition costs at most 4 + 24 + 36 = 64, below any BPM jump (≥ 186).
    // G5 a clean transition beats a song with an unknown BPM (≥ 75) or an unknown key (≥ 250).
    // G6 after 2 in a row in one key, a clean compatible key (≤ 64) beats a third in the same key (≥ 70).
    // G7 copies aside, a same or compatible key without a BPM jump, even a third in a row with an unknown BPM (≤ 181), beats any BPM jump (≥ 186).
    // Not covered: a BPM jump in a matching key against a song whose key is unknown; there BPM and energy decide. Greedy
    // works step by step, so neither jumps nor long runs are minimised over the whole set.

    private readonly struct Features(int key, int bpm, int energy, int song = -1)
    {
        public readonly int Song = song;     // index of the first track with the same song, -1 unknown
        public readonly int Key = key;       // number * 2 + (minor ? 1 : 0), -1 unknown
        public readonly int Bpm = bpm;       // -1 unknown
        public readonly int Energy = energy; // -1 unknown
    }

    private static Features Featurize(MixTrack t) =>
        new(Camelot.TryParseCode(t.Code, out int n, out bool minor) ? n * 2 + (minor ? 1 : 0) : -1, t.Bpm ?? -1, t.Energy ?? -1);

    private static bool Compatible(int a, int b)
    {
        if (a == b) return true;
        int na = a >> 1, nb = b >> 1;
        if (na == nb) return true;                       // relative major/minor
        if ((a & 1) != (b & 1)) return false;
        int d = ((na - nb) % 12 + 12) % 12;
        return d == 1 || d == 11;                        // neighbours, 12 and 1 included
    }

    private static int KeyCost(int a, int b, int run) =>
        a < 0 || b < 0 ? UnknownKey : a == b ? (run >= MaxKeyRun ? LongKeyRun : SameKey) : Compatible(a, b) ? CompatibleKey : KeyJump;

    private static int BpmCost(int a, int b)
    {
        if (a < 0 || b < 0) return UnknownBpm;
        int d = Math.Abs(a - b);
        if (d <= 2) return 0;
        if (d <= CompatibleBpmGap) return 3 * (d - 2);
        return Math.Min(BpmCap, BpmJumpBase + 6 * (d - CompatibleBpmGap));
    }

    private static int ShapeCost(int energy, int target) =>
        target < 0 ? 0 : energy < 0 ? NoEnergy : ShapePerStep * Math.Abs(energy - target);

    private static bool IsJump(Features a, Features b) =>
        (a.Key >= 0 && b.Key >= 0 && !Compatible(a.Key, b.Key))
        || (a.Bpm >= 0 && b.Bpm >= 0 && Math.Abs(a.Bpm - b.Bpm) > CompatibleBpmGap);

    /// <summary>Whether two valid codes mix: the relation <see cref="Camelot.Compatible"/> lists.</summary>
    internal static bool KeysCompatible(string a, string b) =>
        Featurize(MixTrack.Of(a, null, null)) is var fa && Featurize(MixTrack.Of(b, null, null)) is var fb
        && fa.Key >= 0 && fb.Key >= 0 && Compatible(fa.Key, fb.Key);

    internal static int KeyCost(string? a, string? b, int run = 1) =>
        KeyCost(Featurize(MixTrack.Of(a, null, null)).Key, Featurize(MixTrack.Of(b, null, null)).Key, run);

    internal static int BpmCost(int? a, int? b) => BpmCost(a ?? -1, b ?? -1);

    internal static int ShapeCost(int? energy, int? target) => ShapeCost(energy ?? -1, target ?? -1);

    /// <summary>A known key clash, or a known BPM gap past <see cref="CompatibleBpmGap"/>. Unknowns never count.</summary>
    internal static bool IsJump(MixTrack a, MixTrack b) => IsJump(Featurize(a), Featurize(b));

    /// <summary>
    /// The energies laid out as a mountain: rising to the highest, about two thirds through, then easing down to the
    /// lowest. With <paramref name="startAt"/> (the song before the set), the rise starts from the energies at or above
    /// it and the lower ones go to the descent, but only while at least a third are at or above it
    /// (3·count(e ≥ startAt) ≥ count); otherwise, as with no start, the plain mountain. Always a permutation of the input.
    /// </summary>
    internal static IReadOnlyList<int> Mountain(IReadOnlyList<int> energies, int? startAt = null)
    {
        var sorted = energies.OrderBy(e => e).ToList();
        if (sorted.Count == 0) return Array.Empty<int>();
        if (startAt is { } s)
        {
            var high = sorted.Where(e => e >= s).ToList();
            if (3 * high.Count >= sorted.Count)
            {
                var anchored = Layout(high);
                anchored.AddRange(sorted.Where(e => e < s).OrderByDescending(e => e));
                return anchored;
            }
        }
        return Layout(sorted);
    }

    // Peak = the highest; the rest, from high to low, go Left, Left, Right: Left rises to the peak, Right falls after it.
    private static List<int> Layout(List<int> ascending)
    {
        var left = new List<int>();
        var right = new List<int>();
        for (int i = ascending.Count - 2, k = 0; i >= 0; i--, k++)
            (k % 3 == 2 ? right : left).Add(ascending[i]);
        left.Reverse();                                  // ascending
        left.Add(ascending[^1]);
        left.AddRange(right);                            // already descending
        return left;
    }

    /// <summary>
    /// The energies laid out in the chosen shape, always a permutation of the input. Mountain is <see cref="Mountain"/>, and only
    /// it uses <paramref name="startAt"/>. Waves deals the sorted energies out to one mountain per 6 songs, so each spans the
    /// whole range; under 12 energies there is just the one mountain. Explosive start and Big finish are what those two reach
    /// when key and BPM don't interfere: <see cref="Order"/> aims them at the loudest song left that could be next, not at a
    /// position's energy, except Big finish's opener after a played song, which aims for the lowest.
    /// </summary>
    internal static IReadOnlyList<int> Ideal(MixShape shape, IReadOnlyList<int> energies, int? startAt = null)
    {
        if (shape == MixShape.Mountain) return Mountain(energies, startAt);
        var sorted = energies.OrderBy(e => e).ToList();
        if (shape == MixShape.BigFinish) return sorted;
        if (shape == MixShape.ExplosiveStart) { sorted.Reverse(); return sorted; }
        int waves = sorted.Count / 6;
        if (waves < 2) return Mountain(energies);
        return Enumerable.Range(0, waves).SelectMany(w => Layout(sorted.Where((_, i) => i % waves == w).ToList())).ToList();
    }

    /// <summary>
    /// Orders every track (pass only tracks with data). <paramref name="from"/> is the song before them, if any, and
    /// <paramref name="fromRun"/> how many songs in a row, ending with it, share its key.
    /// </summary>
    public static MixOrder Order(MixTrack? from, IReadOnlyList<MixTrack> tracks, MixShape shape = MixShape.Mountain, int fromRun = 1)
    {
        int n = tracks.Count;
        var f = new Features[n];
        var known = new List<int>(n);
        var songs = new Dictionary<SongKey, int>();
        for (int i = 0; i < n; i++)
        {
            var b = Featurize(tracks[i]);
            int song = tracks[i].Song is { } s ? (songs.TryGetValue(s, out int first) ? first : songs[s] = i) : -1;
            f[i] = new Features(b.Key, b.Bpm, b.Energy, song);
            if (f[i].Energy >= 0) known.Add(f[i].Energy);
        }
        Features? anchor = null;
        if (from is { } a)
        {
            var b = Featurize(a);
            anchor = new Features(b.Key, b.Bpm, b.Energy, a.Song is { } s && songs.TryGetValue(s, out int same) ? same : -1);
        }
        var ideal = Ideal(shape, known, anchor is { Energy: >= 0 } an ? an.Energy : null);

        var order = new int[n];
        var used = new bool[n];
        if (shape == MixShape.BigFinish)
        {
            // From the end back: a chain leaves its misfits for last, and this shape needs its best songs there. The song
            // after the playing one is picked first, forwards and for the lowest energy, so what the DJ hears next still fits.
            int opener = anchor != null && n > 0 ? 1 : 0;
            if (opener == 1) Chain(f, ideal, order, used, 0, 1, 1, anchor, fromRun);
            Chain(f, null, order, used, n - 1, opener - 1, -1, null, 1);
        }
        else Chain(f, shape == MixShape.ExplosiveStart ? null : ideal, order, used, 0, n, 1, anchor, fromRun);

        int jumps = 0;
        var prev = anchor;
        foreach (int i in order)
        {
            if (prev is { } p && IsJump(p, f[i])) jumps++;
            prev = f[i];
        }
        return new MixOrder(order, jumps);
    }

    /// <summary>
    /// Fills the positions from <paramref name="start"/> up to but not including <paramref name="end"/>, each with the cheapest
    /// song left next to the one placed before it. The energy aimed for is <paramref name="ideal"/>'s at that position, stretched
    /// over all the songs. Without one it is the highest among the songs left that energy can still win for: those whose key and
    /// BPM cost is within the largest energy cost of the cheapest. A louder one that can't be next would only hold the target up
    /// and let songs without energy, at their flat cost, go first. Ties go to the row nearest <paramref name="start"/>, the one
    /// already in that place on a second run, so a second run changes nothing.
    /// </summary>
    private static void Chain(Features[] f, IReadOnlyList<int>? ideal, int[] order, bool[] used, int start, int end, int step, Features? prev, int run)
    {
        int n = f.Length, m = ideal?.Count ?? 0;
        var steps = new int[n];
        for (int pos = start; pos != end; pos += step)
        {
            int cheapest = int.MaxValue;
            for (int j = 0; j < n; j++)
            {
                if (used[j]) continue;
                steps[j] = prev is { } p ? StepCost(p, run, f[j]) : 0;
                cheapest = Math.Min(cheapest, steps[j]);
            }
            int target = -1;   // no target when no energy is known
            if (ideal == null)
            {
                for (int j = 0; j < n; j++)
                    if (!used[j] && steps[j] - cheapest <= MaxShapeCost) target = Math.Max(target, f[j].Energy);
            }
            else if (m > 0) target = ideal[n > 1 ? (int)Math.Round((double)pos * (m - 1) / (n - 1), MidpointRounding.AwayFromZero) : 0];
            int best = -1, bestCost = int.MaxValue;
            for (int j = step > 0 ? 0 : n - 1; j >= 0 && j < n; j += step)
            {
                if (used[j]) continue;
                int cost = steps[j] + ShapeCost(f[j].Energy, target);
                if (cost < bestCost) { bestCost = cost; best = j; }
            }
            run = prev is { Key: >= 0 } q && q.Key == f[best].Key ? run + 1 : 1;
            used[best] = true;
            order[pos] = best;
            prev = f[best];
        }
    }

    /// <summary>Two songs side by side, in either direction; <paramref name="run"/> is the same-key run that ends with <paramref name="a"/>.</summary>
    private static int StepCost(Features a, int run, Features b) =>
        KeyCost(a.Key, b.Key, run) + BpmCost(a.Bpm, b.Bpm) + (a.Song >= 0 && a.Song == b.Song ? RepeatSong : 0);
}
