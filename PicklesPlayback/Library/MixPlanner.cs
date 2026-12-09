using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Library;

/// <summary>What Auto mix knows about one song. A bad code or an energy outside 1..10 is unknown.</summary>
/// <summary><paramref name="Song"/> identifies the song itself, so two queued copies aren't mixed back to back.</summary>
internal readonly record struct MixTrack(string? Code, int? Bpm, int? Energy, SongKey? Song = null)
{
    public static MixTrack Of(string? code, int? bpm, int? energy, SongKey? song = null) =>
        new(Camelot.TryParseCode(code, out _, out _) ? code!.Trim().ToUpperInvariant() : null, bpm, energy is >= 1 and <= 10 ? energy : null, song);

    public bool HasData => Code != null || Bpm != null || Energy != null;
}

/// <summary>Indices into the tracks in play order, and how many known key or BPM clashes are left.</summary>
internal sealed record MixOrder(IReadOnlyList<int> Order, int Jumps);

/// <summary>
/// Auto mix: orders songs so each one mixes into the next. A greedy chain: each step takes the song with the lowest
/// key + BPM + energy-shape cost; ties go to the earlier song, so the result is deterministic and a second run keeps it.
/// </summary>
internal static class MixPlanner
{
    // Key: same 0, compatible (±1 on the ring or relative) 10, unknown 200, a jump 400.
    public const int SameKey = 0, CompatibleKey = 10, UnknownKey = 200, KeyJump = 400;
    // BPM: Δ ≤ 2 free, 3..10 costs 3 per step, past 10 (a jump) 100 + 6 per step, capped. Unknown 60.
    public const int UnknownBpm = 60, BpmJumpBase = 100, BpmCap = 300;
    // Energy: 2 per step away from the mountain's target; a song without energy costs a neutral 6.
    public const int ShapePerStep = 2, NoEnergy = 6;
    /// <summary>The same ±10 BPM that Filter compatible uses; past it a transition counts as a jump.</summary>
    public const int CompatibleBpmGap = 10;
    /// <summary>The same song again right after itself: worse than any key or BPM jump, so copies only meet when nothing else is left.</summary>
    public const int RepeatSong = 1000;

    // Guarantees (tested):
    // G1 a compatible key always beats a key jump: 10 + 300 + 18 < 400.
    // G2 in one key tier, Δ ≤ 2 BPM beats Δ ≥ 9 BPM whatever the energy: 21 > 18.
    // G3 with equal key and BPM costs, the energy nearest the target wins.
    // G4 a known non-jump (compatible key, both BPMs known, Δ ≤ 10) costs at most 52, below any counted jump (≥ 106).
    //    It holds among known transitions only: key-first ordering can pick a same-key song with a counted BPM jump
    //    (≥ 106) over a song whose key is unknown (≥ 200). Greedy works step by step, so counted jumps over the whole
    //    set are not globally minimised.
    // G5 a known non-jump (≤ 52) beats a song with an unknown BPM (≥ 60) or an unknown key (≥ 200).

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

    private static int KeyCost(int a, int b) =>
        a < 0 || b < 0 ? UnknownKey : a == b ? SameKey : Compatible(a, b) ? CompatibleKey : KeyJump;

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

    internal static int KeyCost(string? a, string? b) => KeyCost(Featurize(MixTrack.Of(a, null, null)).Key, Featurize(MixTrack.Of(b, null, null)).Key);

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

    /// <summary>Orders every track (pass only tracks with data). <paramref name="from"/> is the song before them, if any.</summary>
    public static MixOrder Order(MixTrack? from, IReadOnlyList<MixTrack> tracks)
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
        var ideal = Mountain(known, anchor is { Energy: >= 0 } an ? an.Energy : null);
        int m = ideal.Count;

        var used = new bool[n];
        var order = new int[n];
        int jumps = 0;
        Features? prev = anchor;
        for (int pos = 0; pos < n; pos++)
        {
            int target = -1;
            if (m > 0) target = ideal[n > 1 ? (int)Math.Round((double)pos * (m - 1) / (n - 1), MidpointRounding.AwayFromZero) : 0];
            int best = -1, bestCost = int.MaxValue;
            for (int j = 0; j < n; j++)
            {
                if (used[j]) continue;
                int cost = ShapeCost(f[j].Energy, target);
                if (prev is { } p)
                {
                    cost += KeyCost(p.Key, f[j].Key) + BpmCost(p.Bpm, f[j].Bpm);
                    if (p.Song >= 0 && p.Song == f[j].Song) cost += RepeatSong;
                }
                if (cost < bestCost) { bestCost = cost; best = j; }
            }
            if (prev is { } pp && IsJump(pp, f[best])) jumps++;
            used[best] = true;
            order[pos] = best;
            prev = f[best];
        }
        return new MixOrder(order, jumps);
    }
}
