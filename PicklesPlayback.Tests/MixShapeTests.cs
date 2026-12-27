using Newtonsoft.Json;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using Xunit;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Auto mix: runs of one key are kept short, and the DJ picks the energy shape (planner, queue, setting, controller).</summary>
public class MixShapeTests
{
    private static readonly MixShape[] Shapes = Enum.GetValues<MixShape>();
    private static readonly string[] OneKeyPool = ["8A", "8A", "8A", "8A", "8A", "8A", "9A", "9A", "7A", "7A", "8B", "8B"];

    private static MixTrack T(string? code, int? bpm, int? energy = null, string? id = null) =>
        MixTrack.Of(code, bpm, energy, id == null ? null : AutoMixTests.K(id));

    /// <summary>Random songs with distinct ids. <paramref name="gaps"/>: some data missing, and some songs queued twice.</summary>
    private static List<MixTrack> RandomSet(Random rng, int n, IReadOnlyList<string> pool, bool gaps = false)
    {
        var set = new List<MixTrack>(n);
        for (int i = 0; i < n; i++)
        {
            if (gaps && i > 0 && rng.Next(8) == 0) { set.Add(set[rng.Next(i)]); continue; }
            set.Add(T(gaps && rng.Next(10) == 0 ? null : pool[rng.Next(pool.Count)], gaps && rng.Next(10) == 0 ? null : rng.Next(116, 137),
                      gaps && rng.Next(6) == 0 ? null : rng.Next(1, 11), "s" + i));
        }
        return set;
    }

    private static IEnumerable<IReadOnlyList<string>> Pools => [OneKeyPool, Camelot.AllCodes];

    private static List<int> Energies(IReadOnlyList<MixTrack> tracks, MixOrder o) => o.Order.Select(i => tracks[i].Energy).OfType<int>().ToList();

    private static int LongestRun(IReadOnlyList<MixTrack> tracks, MixOrder o)
    {
        int best = 0, run = 0;
        string? key = null;
        foreach (var i in o.Order)
        {
            run = tracks[i].Code is { } c && c == key ? run + 1 : 1;
            key = tracks[i].Code;
            best = Math.Max(best, run);
        }
        return best;
    }

    /// <summary>One choice the planner made: the song it had to fit, the same-key run ending there, and the songs it could take.</summary>
    private sealed record Pick(MixTrack Next, int Run, MixTrack Chosen, List<MixTrack> Left);

    /// <summary>
    /// The choices behind an order, in the order they were made: forwards, or from the end back for Big finish. With a
    /// song before the set, Big finish's opener is chosen forwards first and its join to the 2nd song is not a choice.
    /// </summary>
    private static IEnumerable<Pick> Picks(MixTrack? from, int fromRun, IReadOnlyList<MixTrack> tracks, MixOrder o, MixShape shape)
    {
        var songs = o.Order.Select(i => tracks[i]).ToList();
        if (shape == MixShape.BigFinish)
        {
            if (from is { } f)
            {
                yield return new Pick(f, fromRun, songs[0], songs.ToList());
                songs.RemoveAt(0);
            }
            songs.Reverse();
            from = null;
        }
        var prev = from;
        int run = fromRun;
        for (int i = 0; i < songs.Count; i++)
        {
            if (prev is { } p)
            {
                yield return new Pick(p, run, songs[i], songs.Skip(i).ToList());
                run = p.Code != null && p.Code == songs[i].Code ? run + 1 : 1;
            }
            else run = 1;
            prev = songs[i];
        }
    }

    /// <summary>A same or compatible key within 10 BPM, all of it known, and not a second copy of the same song.</summary>
    private static bool Clean(MixTrack a, MixTrack b) =>
        a.Code != null && b.Code != null && a.Bpm != null && b.Bpm != null && !MixPlanner.IsJump(a, b) && (a.Song == null || a.Song != b.Song);

    private static void ForRandomPicks(int seed, Action<Pick, string> check)
    {
        var rng = new Random(seed);
        int picks = 0;
        for (int round = 0; round < 150; round++)
            foreach (var pool in Pools)
                foreach (var shape in Shapes)
                    foreach (bool played in new[] { false, true })
                    {
                        var tracks = RandomSet(rng, rng.Next(2, 31), pool, gaps: true);
                        MixTrack? from = played ? tracks[rng.Next(tracks.Count)] with { } : null;
                        int fromRun = played ? rng.Next(1, 4) : 1;
                        var o = MixPlanner.Order(from, tracks, shape, fromRun);
                        Assert.Equal(Enumerable.Range(0, tracks.Count), o.Order.OrderBy(i => i));
                        foreach (var p in Picks(from, fromRun, tracks, o, shape)) { picks++; check(p, $"{shape}, played {played}, round {round}: {p.Next} -> {p.Chosen}"); }
                    }
        Assert.True(picks > 10000);
    }

    // ------------------------------------------------------------------ key runs

    [Fact] // [AC-mix-shapes-1]
    public void F1_NoMoreThanTwoInARow_EveryShape()
    {
        var tracks = AutoMixTests.Tracks(AutoMixTests.F1);
        foreach (var shape in Shapes)
        {
            var o = MixPlanner.Order(null, tracks, shape);
            Assert.True(LongestRun(tracks, o) == 2, $"{shape}: {string.Join(" ", o.Order.Select(i => tracks[i].Code))}");
            Assert.Equal(0, o.Jumps);
        }
    }

    [Fact] // [AC-mix-shapes-1]
    public void RandomSets_ThirdInKeyOnlyWhenNoCleanSongLeft() => ForRandomPicks(1, (p, at) =>
    {
        if (p.Run < 2 || p.Next.Code == null || p.Next.Code != p.Chosen.Code) return;
        Assert.False(p.Left.Any(t => t.Code != p.Next.Code && Clean(p.Next, t)), at);
    });

    [Fact] // [AC-mix-shapes-2]
    public void RandomSets_JumpOnlyWhenNoCleanSongLeft() => ForRandomPicks(2, (p, at) =>
    {
        if (MixPlanner.IsJump(p.Next, p.Chosen)) Assert.False(p.Left.Any(t => Clean(p.Next, t)), at);
    });

    [Fact] // [EDGE-mix-shapes-15]
    public void Copies_MeetOnlyWhenNothingElseLeft_EveryShape() => ForRandomPicks(3, (p, at) =>
    {
        if (p.Next.Song == p.Chosen.Song) Assert.True(p.Left.All(t => t.Song == p.Next.Song), at);
    });

    [Fact] // [AC-mix-shapes-2]
    public void CostBands_KeepGuarantees()
    {
        const int shape = 9 * MixPlanner.ShapePerStep;
        int near = MixPlanner.BpmCost(120, 130), leastJump = MixPlanner.BpmCost(120, 131);
        int clean = MixPlanner.CompatibleKey + near + shape;
        Assert.Equal(2, MixPlanner.MaxKeyRun);
        Assert.Equal((MixPlanner.SameKey, MixPlanner.LongKeyRun, MixPlanner.CompatibleKey),
            (MixPlanner.KeyCost("8A", "8A", 1), MixPlanner.KeyCost("8A", "8A", 2), MixPlanner.KeyCost("8A", "9A", 5)));
        Assert.True(MixPlanner.NoEnergy <= shape);
        Assert.True(MixPlanner.LongKeyRun + MixPlanner.BpmCap + shape < MixPlanner.KeyJump);                       // G1
        Assert.True(clean < leastJump);                                                                           // G4
        Assert.True(clean < Math.Min(MixPlanner.UnknownBpm, MixPlanner.UnknownKey));                              // G5
        Assert.True(clean < MixPlanner.LongKeyRun);                                                               // G6
        Assert.True(MixPlanner.LongKeyRun + Math.Max(near, MixPlanner.UnknownBpm) + shape < leastJump);           // G7
        Assert.True(MixPlanner.KeyJump + MixPlanner.BpmCap + shape < MixPlanner.RepeatSong);
    }

    [Fact] // [AC-mix-shapes-2]
    public void ThirdInKeyWithUnknownBpm_BeatsCountedJump()
    {
        var tracks = new[] { T("8A", null, 1), T("9A", 131, 10) };
        foreach (var shape in Shapes) Assert.Equal(new[] { 0, 1 }, MixPlanner.Order(T("8A", 120), tracks, shape, 2).Order);
    }

    [Fact] // [AC-mix-shapes-3]
    public void PlayedSongsCountTowardsTheRun()
    {
        foreach (var shape in Shapes)
        {
            // the "same" song always fits the opener's energy better
            string[] rest = shape is MixShape.BigFinish or MixShape.Waves ? ["same [E1] (120 BPM) [8A]", "other [E6] (124 BPM) [9A]"] : ["same [E6] (120 BPM) [8A]", "other [E1] (124 BPM) [9A]"];
            foreach (var (first, expected) in new[] { ("p [E5] (120 BPM) [3B]", "same"), ("p [E5] (120 BPM) [8A]", "other") })
            {
                var q = Queue([first, "anchor [E5] (120 BPM) [8A]", .. rest]);
                q.MixAfter(q.Entries[1].EntryId, null, shape);
                Assert.StartsWith(expected, q.Entries[2].Key.OptionName);
            }
        }
    }

    [Fact] // [EDGE-mix-shapes-1]
    public void OneKey_FollowsShape_NoJumps()
    {
        var tracks = new[] { 5, 1, 9, 3, 7, 2, 8 }.Select(e => T("8A", 120, e)).ToList();
        foreach (var shape in Shapes)
        {
            var o = MixPlanner.Order(null, tracks, shape);
            Assert.Equal(MixPlanner.Ideal(shape, tracks.Select(t => t.Energy!.Value).ToList()), Energies(tracks, o));
            Assert.Equal(0, o.Jumps);
        }
    }

    [Fact] // [EDGE-mix-shapes-2]
    public void OnlyClashesLeft_RunContinues()
    {
        foreach (var shape in Shapes)
        {
            Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T("8A", 120), [T("3B", 120), T("8A", 125)], shape, 2).Order);
            Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T("8A", 120), [T("9A", 131), T("8A", 125)], shape, 2).Order);
        }
    }

    [Fact] // [EDGE-mix-shapes-3]
    public void OnlyUnknownKeyLeft_RunContinues()
    {
        foreach (var shape in Shapes) Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T("8A", 120), [T(null, 120), T("8A", 125)], shape, 2).Order);
    }

    [Fact] // [EDGE-mix-shapes-4]
    public void UnknownKeyBetween_ResetsRun()
    {
        var tracks = new[] { T("8A", 120, 10), T("8A", 120, 9), T("8A", 120, 8), T("9A", 120, 7) };
        Assert.Equal(new[] { 0, 1, 3, 2 }, MixPlanner.Order(T(null, 120), tracks, MixShape.ExplosiveStart, 2).Order);   // two 8A fit after it
        var q = Queue("p [E5] (120 BPM) [8A]", "nokey [E5] (120 BPM)", "anchor [E5] (120 BPM) [8A]", "same [E6] (120 BPM) [8A]", "other [E1] (124 BPM) [9A]");
        q.MixAfter(q.Entries[2].EntryId);
        Assert.StartsWith("same", q.Entries[3].Key.OptionName);
    }

    [Fact] // [EDGE-mix-shapes-5]
    public void PlayedRun_SkipsUnplayable_StopsAtOtherKey_NoneWithoutAnchor()
    {
        string First(string between, EntryStatus status)
        {
            var q = Queue("p [E5] (120 BPM) [8A]", between, "anchor [E5] (120 BPM) [8A]", "same [E6] (120 BPM) [8A]", "other [E1] (124 BPM) [9A]");
            if (status != EntryStatus.Ok) q.Mark(q.Entries[1], status, "x");
            q.MixAfter(q.Entries[2].EntryId);
            return q.Entries[3].Key.OptionName.Split(' ')[0];
        }
        Assert.Equal("other", First("x [E5] (120 BPM) [3B]", EntryStatus.Stale));    // not heard: p and the anchor are 2 in a row
        Assert.Equal("other", First("x [E5] (120 BPM) [3B]", EntryStatus.Failed));
        Assert.Equal("same", First("x [E5] (120 BPM) [3B]", EntryStatus.Ok));
        var tracks = AutoMixTests.Tracks(AutoMixTests.F2);
        foreach (var shape in Shapes) Assert.Equal(MixPlanner.Order(null, tracks, shape).Order, MixPlanner.Order(null, tracks, shape, 5).Order);
    }

    // ------------------------------------------------------------------ shapes

    [Fact] // [AC-mix-shapes-4]
    public void Ideal_ExactLayouts()
    {
        int[] e = [5, 1, 9, 3, 7, 2, 8];
        Assert.Equal(new[] { 2, 3, 7, 8, 9, 5, 1 }, MixPlanner.Ideal(MixShape.Mountain, e));
        Assert.Equal(new[] { 9, 8, 7, 5, 3, 2, 1 }, MixPlanner.Ideal(MixShape.ExplosiveStart, e));
        Assert.Equal(new[] { 1, 2, 3, 5, 7, 8, 9 }, MixPlanner.Ideal(MixShape.BigFinish, e));
        Assert.Equal(new[] { 2, 3, 7, 8, 9, 5, 1 }, MixPlanner.Ideal(MixShape.Waves, e));
        Assert.Equal(new[] { 1, 2, 6, 8, 10, 4, 1, 3, 7, 9, 10, 5 }, MixPlanner.Ideal(MixShape.Waves, [1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 10]));
    }

    [Fact] // [EDGE-mix-shapes-6]
    public void Ideal_EmptySingleAndShortSets()
    {
        foreach (var shape in Shapes)
        {
            Assert.Empty(MixPlanner.Ideal(shape, []));
            Assert.Equal(new[] { 4 }, MixPlanner.Ideal(shape, [4], 9));
            Assert.Empty(MixPlanner.Order(null, [], shape).Order);
            Assert.Equal(new[] { 0 }, MixPlanner.Order(T("8A", 120), [T("9A", 120, 3)], shape).Order);
            foreach (int n in new[] { 2, 5, 11, 12, 17, 18, 40 })
            {
                var e = Enumerable.Range(0, n).Select(i => i * 7 % 10 + 1).ToList();
                Assert.Equal(e.Order(), MixPlanner.Ideal(shape, e).Order());
            }
        }
        var eleven = Enumerable.Range(0, 11).Select(i => i % 10 + 1).ToList();
        Assert.Equal(MixPlanner.Mountain(eleven), MixPlanner.Ideal(MixShape.Waves, eleven));
        var twelve = Enumerable.Range(0, 12).Select(i => i % 10 + 1).ToList();
        Assert.NotEqual(MixPlanner.Mountain(twelve), MixPlanner.Ideal(MixShape.Waves, twelve));
    }

    [Fact] // [AC-mix-shapes-4]
    public void F1_FollowsEachShape()
    {
        var tracks = AutoMixTests.Tracks(AutoMixTests.F1);
        foreach (var shape in new[] { MixShape.ExplosiveStart, MixShape.BigFinish, MixShape.Waves })
            Assert.Equal(MixPlanner.Ideal(shape, tracks.Select(t => t.Energy!.Value).ToList()), Energies(tracks, MixPlanner.Order(null, tracks, shape)));
    }

    [Fact] // [AC-mix-shapes-4]
    public void SeededSets_ShapesShow()
    {
        foreach (var (pool, floor) in new[] { ((IReadOnlyList<string>)OneKeyPool, 2.0), (Camelot.AllCodes, 1.0) })
        {
            var rng = new Random(20261226);
            double start = 0, end = 0, mountain = 0, waves = 0;
            const int sets = 200;
            for (int k = 0; k < sets; k++)
            {
                var tracks = RandomSet(rng, 30, pool);
                List<int> Of(MixShape shape) => Energies(tracks, MixPlanner.Order(null, tracks, shape));
                double Fit(MixShape shape) { var e = Of(shape); return AutoMixTests.Pearson(e, MixPlanner.Ideal(shape, e)); }
                double mean = tracks.Average(t => t.Energy!.Value);
                start += (Of(MixShape.ExplosiveStart).Take(5).Average() - mean) / sets;
                end += (Of(MixShape.BigFinish).TakeLast(5).Average() - mean) / sets;
                mountain += Fit(MixShape.Mountain) / sets;
                waves += Fit(MixShape.Waves) / sets;
            }
            string got = $"start {start:0.00}, end {end:0.00}, mountain {mountain:0.00}, waves {waves:0.00}";
            Assert.True(start >= floor && end >= floor, got);
            if (ReferenceEquals(pool, OneKeyPool)) Assert.True(mountain >= 0.5 && waves >= 0.6, got);

            // The quiet end too: a loud song skipped on the way must not be left there.
            foreach (var shape in new[] { MixShape.ExplosiveStart, MixShape.BigFinish })
                foreach (bool played in new[] { false, true })
                {
                    rng = new Random(20261226);
                    double quiet = 0, stranded = 0;
                    for (int k = 0; k < sets; k++)
                    {
                        var tracks = RandomSet(rng, 30, pool);
                        MixTrack? from = played ? T(pool[rng.Next(pool.Count)], rng.Next(116, 137), rng.Next(1, 11)) : null;
                        var e = Energies(tracks, MixPlanner.Order(from, tracks, shape));
                        if (shape == MixShape.BigFinish) e.Reverse();   // the quiet end last
                        quiet += (e.TakeLast(5).Average() - e.Average()) / sets;
                        if (e.TakeLast(2).Max() >= 8) stranded += 1.0 / sets;
                    }
                    Assert.True(quiet <= -floor && stranded <= (ReferenceEquals(pool, OneKeyPool) ? 0.05 : 0.20),
                        $"{shape}, played {played}: quiet end {quiet:0.00}, loud song there {stranded:P0}");
                }
        }
    }

    [Fact] // [EDGE-mix-shapes-18]
    public void SkippedLoudSong_IsNotStranded()
    {
        var tracks = new[] { T("8A", 130, 8), T("8A", 125, 6), T("8A", 125, 9), T("8A", 130, 3), T("8A", 124, 2) };
        Assert.Equal(new[] { 2, 1, 0, 3, 4 }, MixPlanner.Order(null, tracks, MixShape.ExplosiveStart).Order);
        Assert.Equal(new[] { 4, 3, 0, 1, 2 }, MixPlanner.Order(null, tracks, MixShape.BigFinish).Order);
    }

    // What can hold the loudest song back: a clashing key, a BPM jump, no key, no BPM, or a BPM difference that only costs a little.
    private static readonly (string? Code, int? Bpm)[] HeldBack = [("3B", 126), ("8A", 150), (null, 126), ("8A", null), ("8A", 133), ("8A", 134), ("8A", 136)];

    [Fact] // [EDGE-mix-shapes-19]
    public void HeldBackLoudSong_DoesNotPullSongsWithoutEnergyForward()
    {
        foreach (var (code, bpm) in HeldBack)
        {
            // Without energy = as quiet as can be, whatever the loud song has to wait for.
            var tracks = new[] { T("8A", 126, null, "a"), T(code, bpm, 10, "loud"), T("9A", 126, 5, "b"), T("9A", 126, null, "c"), T("8A", 126, 6, "d"),
                                 T("9A", 126, 2, "e"), T("8A", 126, null, "f"), T("8A", 126, 4, "g"), T("9A", 126, null, "h") };
            var e = MixPlanner.Order(T("8A", 126, 5, "playing"), tracks, MixShape.ExplosiveStart).Order.Select(i => tracks[i].Energy).Where(x => x != 10).ToList();
            string got = $"{code} {bpm}: {string.Join(" ", e.Select(x => x?.ToString() ?? "?"))}";
            Assert.True(e.Take(3).Order().SequenceEqual(new int?[] { 4, 5, 6 }), got);   // the key limit may swap two after the E10

            var rng = new Random(19);
            int early = 0, late = 0;
            for (int k = 0; k < 200; k++)
            {
                var set = Enumerable.Range(0, 14).Select(i => T(rng.Next(2) == 0 ? "8A" : "9A", rng.Next(124, 131), rng.Next(3) == 0 ? null : rng.Next(1, 8), "s" + i))
                                    .Append(T(code, bpm, 10, "loud")).ToList();
                var o = MixPlanner.Order(T("8A", 126, 5, "playing"), set, MixShape.ExplosiveStart).Order;
                if (o.Take(4).Count(i => set[i].Energy == null) >= 2) early++;
                var big = MixPlanner.Order(T("8A", 126, 5, "playing"), set, MixShape.BigFinish).Order;   // the mirror: its loud end
                if (big.TakeLast(4).Count(i => set[i].Energy == null) >= 2) late++;
            }
            Assert.True(early <= 20, $"{code} {bpm}: {early} of 200 sets open with songs without energy");
            Assert.True(late <= 20, $"{code} {bpm}: {late} of 200 Big finish sets end on songs without energy");
        }
    }

    [Fact] // [EDGE-mix-shapes-20]
    public void OnlyTheLoudSongsHaveAnEnergy_TheyStillLead()
    {
        foreach (var loud in new[] { new[] { 10 }, [5], [10, 10], [10, 9] })
        {
            var tracks = Enumerable.Range(0, 6).Select(i => T(i % 2 == 0 ? "8A" : "9A", 126, i >= 2 && i - 2 < loud.Length ? loud[i - 2] : null, "s" + i)).ToList();
            foreach (var from in new MixTrack?[] { null, T("8A", 126, 5, "playing") })   // played: Big finish's opener isn't the loud song either
            {
                Assert.Equal(loud, MixPlanner.Order(from, tracks, MixShape.ExplosiveStart).Order.Take(loud.Length).Select(i => tracks[i].Energy ?? 0));
                Assert.Equal(Enumerable.Reverse(loud), MixPlanner.Order(from, tracks, MixShape.BigFinish).Order.TakeLast(loud.Length).Select(i => tracks[i].Energy ?? 0));
            }
        }
    }

    [Fact] // [EDGE-mix-shapes-7]
    public void MissingEnergies_EveryShape()
    {
        var rng = new Random(7);
        for (int round = 0; round < 100; round++)
        {
            int known = rng.Next(0, 16), missing = rng.Next(1, 5);
            var tracks = Enumerable.Range(0, known + missing).Select(i => T("8A", 120, i < known ? rng.Next(1, 11) : null, "s" + i)).OrderBy(_ => rng.Next()).ToList();
            foreach (var shape in Shapes)
            {
                var o = MixPlanner.Order(null, tracks, shape);
                Assert.Equal(Enumerable.Range(0, tracks.Count), o.Order.OrderBy(i => i));
                var e = Energies(tracks, o);
                if (shape == MixShape.ExplosiveStart) Assert.Equal(e.OrderDescending(), e);
                if (shape == MixShape.BigFinish) Assert.Equal(e.Order(), e);
            }
        }
        foreach (var shape in new[] { MixShape.Mountain, MixShape.ExplosiveStart, MixShape.Waves })   // no energies: key, then BPM (Big finish chains from the end)
            Assert.Equal(new[] { 2, 1, 0 }, MixPlanner.Order(T("8A", 120), [T("3B", 120), T("9A", 125), T("8A", 121)], shape).Order);
    }

    [Fact] // [EDGE-mix-shapes-8]
    public void AnchorEnergy_OnlyMovesMountain()
    {
        var tracks = AutoMixTests.Tracks(AutoMixTests.F1);
        foreach (var shape in Shapes)
        {
            var quiet = MixPlanner.Order(T("8A", 120, 1), tracks, shape).Order;
            var loud = MixPlanner.Order(T("8A", 120, 7), tracks, shape).Order;
            if (shape == MixShape.Mountain) Assert.NotEqual(quiet, loud);
            else Assert.Equal(quiet, loud);
        }
    }

    [Fact] // [EDGE-mix-shapes-16]
    public void BigFinish_TwoAndThreeSongsAfterPlaying()
    {
        MixTrack a = T("8A", 120, 9), b = T("9A", 121, 2), c = T("8A", 119, 5);
        Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T("8A", 120, 5), [a, b], MixShape.BigFinish).Order);
        var three = MixPlanner.Order(T("8A", 120, 5), [a, b, c], MixShape.BigFinish);
        Assert.Equal(new[] { 1, 2, 0 }, three.Order);
        Assert.Equal(0, three.Jumps);
        Assert.Equal(1, MixPlanner.Order(T("3B", 120, 5), [a, b, c], MixShape.BigFinish).Jumps);   // the step from the playing song counts
    }

    [Fact] // [EDGE-mix-shapes-17]
    public void BigFinish_Ties_KeepRowOrder()
    {
        var tracks = Enumerable.Range(0, 6).Select(i => T("8A", 120, 5, "s" + i)).ToList();
        Assert.Equal(Enumerable.Range(0, 6), MixPlanner.Order(null, tracks, MixShape.BigFinish).Order);
        Assert.Equal(Enumerable.Range(0, 6), MixPlanner.Order(T("8A", 120, 5, "p"), tracks, MixShape.BigFinish).Order);
    }

    // ------------------------------------------------------------------ the queue

    private static QueueModel Queue(params string[] names)
    {
        var q = new QueueModel();
        q.Add(names.Select(AutoMixTests.K));
        return q;
    }

    private static string[] Names(IEnumerable<MixTrack> tracks) => tracks.Select(t => AutoMixTests.Name(t.Song!.OptionName, t.Code, t.Bpm, t.Energy)).ToArray();

    [Fact] // [AC-mix-shapes-9]
    public void SecondRun_Unchanged_EveryShape()
    {
        static string[] Fixture((string Code, int Bpm, int E)[] f) => f.Select((r, i) => AutoMixTests.Name("r" + i, r.Code, r.Bpm, r.E)).ToArray();
        var rng = new Random(9);
        var sets = new List<string[]> { Fixture(AutoMixTests.F1), Fixture(AutoMixTests.F2) };
        for (int i = 0; i < 150; i++) foreach (var pool in Pools) sets.Add(Names(RandomSet(rng, rng.Next(6, 31), pool, gaps: true)));
        foreach (var names in sets)
            foreach (var shape in Shapes)
                foreach (int played in new[] { -1, 0, 2 })
                {
                    var q = Queue(names);
                    Guid? anchor = played < 0 ? null : q.Entries[played].EntryId;
                    if (q.MixAfter(anchor, null, shape) is not { } first) continue;
                    var order = q.Entries.Select(e => e.EntryId).ToArray();
                    int version = q.Version;
                    var again = q.MixAfter(anchor, null, shape)!;
                    Assert.False(again.Changed, $"{shape}, played {played}: {string.Join(", ", names)}");
                    Assert.Equal((version, first.Jumps), (q.Version, again.Jumps));
                    Assert.Equal(order, q.Entries.Select(e => e.EntryId));
                }
    }

    [Fact] // [EDGE-mix-shapes-14]
    public void ChangingShape_RemixesToIt()
    {
        var q = Queue(AutoMixTests.F1.Select((r, i) => AutoMixTests.Name("r" + i, r.Code, r.Bpm, r.E)).ToArray());
        q.MixAfter(null);
        Assert.True(q.MixAfter(null, null, MixShape.ExplosiveStart)!.Changed);
        var e = q.Entries.Select(x => SongNameParser.Parse(x.Key.OptionName).Energy!.Value).ToList();
        Assert.Equal(e.OrderDescending(), e);
    }

    // ------------------------------------------------------------------ the setting

    private static Configuration Read(string body) => JsonConvert.DeserializeObject<Configuration>("{" + body + "}")!;

    [Fact] // [AC-mix-shapes-5]
    public void Config_And_Snapshot_DefaultMountain()
    {
        Assert.Equal(MixShape.Mountain, new Configuration().AutoMixShape);
        Assert.Equal(MixShape.Mountain, Read("").AutoMixShape);
        Assert.Equal(MixShape.Mountain, ControllerSnapshot.Initial.AutoMixShape);
    }

    [Fact] // [AC-mix-shapes-6]
    public void Config_ShapeRoundTrips_AsName()
    {
        string json = JsonConvert.SerializeObject(new Configuration { AutoMixShape = MixShape.ExplosiveStart });
        Assert.Contains("\"AutoMixShape\":\"ExplosiveStart\"", json);
        foreach (var shape in Shapes)
            Assert.Equal(shape, JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(new Configuration { AutoMixShape = shape }))!.AutoMixShape);
    }

    [Fact] // [EDGE-mix-shapes-9]
    public void Config_BadShape_ReadsMountain()
    {
        Assert.Equal(MixShape.Waves, Read("\"AutoMixShape\":\"waves\"").AutoMixShape);
        foreach (var bad in new[] { "\"bogus\"", "2", "\"2\"", "null", "{}", "\"ExplosiveStart, BigFinish\"" })
        {
            var c = Read("\"AutoMixShape\":" + bad + ",\"CueSwapEmoteId\":5");
            Assert.Equal(MixShape.Mountain, c.AutoMixShape);
            Assert.Equal(5, c.CueSwapEmoteId);   // the rest still loads
        }
    }

    // ------------------------------------------------------------------ controller

    [Fact] // [AC-mix-shapes-6]
    public void Controller_SetShape_SavesAndPublishes()
    {
        using var r = AutoMixTests.MixRig(AutoMixTests.Set);
        r.Wait(5);
        int saves = r.Saves;
        r.Controller.Post(new Edit.SetAutoMixShape(MixShape.Waves));
        r.Update();
        Assert.Equal(MixShape.Waves, r.Snap.AutoMixShape);
        Assert.Equal(AutoMixTests.Set, r.Snap.Queue.Select(q => q.Key.OptionName));   // picking doesn't mix
        r.Wait(5);
        Assert.Equal(MixShape.Waves, r.Config.AutoMixShape);
        Assert.True(r.Saves > saves);
    }

    [Fact] // [EDGE-mix-shapes-10]
    public void Controller_UndefinedOrSameShape_Ignored()
    {
        using var r = AutoMixTests.MixRig(AutoMixTests.Set);
        r.Controller.Post(new Edit.SetAutoMixShape(MixShape.BigFinish));
        r.Wait(5);
        int saves = r.Saves;
        r.Controller.Post(new Edit.SetAutoMixShape(MixShape.BigFinish));
        r.Controller.Post(new Edit.SetAutoMixShape((MixShape)9));
        r.Wait(5);
        Assert.Equal(saves, r.Saves);
        Assert.Equal(MixShape.BigFinish, r.Snap.AutoMixShape);
    }

    [Fact] // [AC-mix-shapes-4]
    public void Controller_MixesWithTheChosenShape()
    {
        foreach (var shape in Shapes)
        {
            using var r = AutoMixTests.MixRig(AutoMixTests.Set);
            r.Controller.Post(new Edit.SetAutoMixShape(shape));
            r.Controller.Post(new Edit.AutoMixQueue());
            r.Update();
            var expected = AutoMixTests.ExpectedAfterWhole(AutoMixTests.Set, shape);
            Assert.Equal(expected, r.Snap.Queue.Select(q => q.Key.OptionName));
            if (shape == MixShape.ExplosiveStart) Assert.StartsWith("s1 [E9]", expected[0]);
            if (shape == MixShape.BigFinish) Assert.StartsWith("s1 [E9]", expected[^1]);
        }
    }
}
