using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Auto mix: the ordering (MixPlanner), the queue (QueueModel.MixAfter), the engine and the controller.</summary>
public class AutoMixTests
{
    private static MixTrack T(string? code, int? bpm, int? energy = null) => MixTrack.Of(code, bpm, energy);

    // F1: a realistic set, two compatible keys and close BPMs (pinned; input order not sorted by energy).
    internal static readonly (string Code, int Bpm, int E)[] F1 =
    [
        ("8A", 120, 5), ("9A", 118, 9), ("8A", 121, 2), ("9A", 122, 7), ("8A", 119, 10), ("9A", 120, 1), ("8A", 118, 6), ("9A", 121, 4), ("8A", 122, 8),
        ("9A", 119, 3), ("8A", 120, 7), ("9A", 118, 2), ("8A", 121, 9), ("9A", 122, 5), ("8A", 119, 4), ("9A", 120, 8), ("8A", 118, 3), ("9A", 121, 6),
    ];

    // F2: a harder set, four key clusters spread over the wheel and BPMs 106..122 (pinned).
    internal static readonly (string Code, int Bpm, int E)[] F2 =
    [
        ("8A", 112, 6), ("3B", 120, 2), ("11B", 116, 9), ("5A", 108, 4), ("9A", 114, 7), ("8A", 118, 1), ("3B", 110, 8), ("11B", 122, 3), ("5A", 116, 10),
        ("9A", 120, 5), ("8A", 106, 3), ("3B", 114, 7), ("11B", 110, 6), ("5A", 120, 2), ("9A", 108, 8), ("8A", 116, 4), ("4B", 118, 9), ("10B", 112, 5),
    ];

    internal static List<MixTrack> Tracks((string Code, int Bpm, int E)[] rows) => rows.Select(r => T(r.Code, r.Bpm, r.E)).ToList();

    private static int[] EnergiesInOrder(IReadOnlyList<MixTrack> tracks, MixOrder o) => o.Order.Select(i => tracks[i].Energy!.Value).ToArray();

    internal static double Pearson(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        double ma = a.Average(), mb = b.Average(), num = 0, da = 0, db = 0;
        for (int i = 0; i < a.Count; i++) { num += (a[i] - ma) * (b[i] - mb); da += (a[i] - ma) * (a[i] - ma); db += (b[i] - mb) * (b[i] - mb); }
        return num / Math.Sqrt(da * db);
    }

    private static void AssertPermutation(MixOrder o, int n) => Assert.Equal(Enumerable.Range(0, n), o.Order.OrderBy(i => i));

    // ------------------------------------------------------------------ costs

    [Fact] // [AC-auto-mix-4][EDGE-auto-mix-21]
    public void KeyCost_Tiers_AndWheelWrap()
    {
        Assert.Equal(MixPlanner.SameKey, MixPlanner.KeyCost("8A", "8A"));
        Assert.Equal(MixPlanner.CompatibleKey, MixPlanner.KeyCost("8A", "9A"));
        Assert.Equal(MixPlanner.CompatibleKey, MixPlanner.KeyCost("8A", "7A"));
        Assert.Equal(MixPlanner.CompatibleKey, MixPlanner.KeyCost("12A", "1A"));   // the wheel wraps
        Assert.Equal(MixPlanner.CompatibleKey, MixPlanner.KeyCost("8A", "8B"));    // relative major
        Assert.Equal(MixPlanner.UnknownKey, MixPlanner.KeyCost(null, "8A"));
        Assert.Equal(MixPlanner.UnknownKey, MixPlanner.KeyCost("8A", "13A"));
        Assert.Equal(MixPlanner.KeyJump, MixPlanner.KeyCost("12A", "1B"));
        Assert.Equal(MixPlanner.KeyJump, MixPlanner.KeyCost("8A", "3B"));
        Assert.True(MixPlanner.IsJump(T("12A", null), T("1B", null)));
        Assert.False(MixPlanner.IsJump(T("12A", null), T("1A", null)));
        Assert.Equal((0, 0, 3, 24, 186, 380, 75), (MixPlanner.BpmCost(120, 122), MixPlanner.BpmCost(120, 118), MixPlanner.BpmCost(120, 123),
            MixPlanner.BpmCost(120, 130), MixPlanner.BpmCost(120, 131), MixPlanner.BpmCost(60, 200), MixPlanner.BpmCost(null, 120)));
        Assert.Equal((0, 36, 12, 0), (MixPlanner.ShapeCost(5, 5), MixPlanner.ShapeCost(1, 10), MixPlanner.ShapeCost(null, 5), MixPlanner.ShapeCost(3, null)));
    }

    [Fact] // [AC-auto-mix-4]
    public void KeysCompatible_MatchesCamelotCompatible_All24x24()
    {
        foreach (var a in Camelot.AllCodes)
            foreach (var b in Camelot.AllCodes)
                Assert.True(Camelot.Compatible(a).Contains(b) == MixPlanner.KeysCompatible(a, b), $"{a} -> {b}");
    }

    [Fact] // [AC-auto-mix-4]
    public void CompatibleKey_AlwaysBeatsKeyJump_EvenWithWorstBpmAndShape()
    {
        Assert.True(MixPlanner.CompatibleKey + MixPlanner.BpmCap + 9 * MixPlanner.ShapePerStep < MixPlanner.KeyJump);   // G1
        var tracks = new[] { T("9A", 200, 10), T("2B", 120, 1) };   // target of the opener is 1: B fits perfectly
        Assert.Equal(new[] { 0, 1 }, MixPlanner.Order(T("8A", 120), tracks).Order);
    }

    [Fact] // [AC-auto-mix-5]
    public void SameKeyFarBpm_LosesTo_CompatibleKeyCloseBpm()
    {
        int knownNonJumpMax = MixPlanner.CompatibleKey + MixPlanner.BpmCost(120, 130) + 9 * MixPlanner.ShapePerStep;
        Assert.True(knownNonJumpMax < Math.Min(MixPlanner.KeyJump, MixPlanner.BpmCost(120, 131)));   // G4
        Assert.True(knownNonJumpMax < Math.Min(MixPlanner.UnknownBpm, MixPlanner.UnknownKey));      // G5
        var tracks = new[] { T("8A", 135), T("9A", 122) };
        Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T("8A", 120), tracks).Order);
    }

    [Fact] // [AC-auto-mix-5][AC-auto-mix-7][AC-mix-shapes-2]
    public void EnergyMayOutweighBpmWithinTen_NeverAJump()
    {
        // The opener's target is 1 (the mountain over {1, 9}): B fits it perfectly but is 9 BPM away, then 11 (a jump).
        Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T("8A", 120), new[] { T("8A", 121, 9), T("8A", 129, 1) }).Order);
        Assert.Equal(new[] { 0, 1 }, MixPlanner.Order(T("8A", 120), new[] { T("8A", 121, 9), T("8A", 131, 1) }).Order);
    }

    [Fact] // [AC-auto-mix-7]
    public void BetterKey_BeatsBetterEnergyFit()
    {
        var tracks = new[] { T("8A", 120, 9), T("3B", 120, 1) };
        Assert.Equal(new[] { 0, 1 }, MixPlanner.Order(T("8A", 120), tracks).Order);
    }

    // ------------------------------------------------------------------ the mountain

    [Fact] // [AC-auto-mix-6][EDGE-auto-mix-22][EDGE-auto-mix-26][EDGE-auto-mix-28]
    public void Mountain_IdealLayout_AnchoredAndFallback()
    {
        Assert.Equal(new[] { 2, 3, 7, 8, 9, 5, 1 }, MixPlanner.Mountain(new[] { 5, 1, 9, 3, 7, 2, 8 }));
        Assert.Equal(new[] { 7, 8, 9, 6, 3, 2, 1 }, MixPlanner.Mountain(new[] { 1, 2, 3, 6, 7, 8, 9 }, 6));      // 4 of 7 at or above: anchored
        Assert.Equal(new[] { 1, 3, 4, 6, 7, 8, 5, 2 }, MixPlanner.Mountain(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 10));   // none: the plain mountain
        Assert.Equal(new[] { 9, 9, 5, 3, 1 }, MixPlanner.Mountain(new[] { 1, 3, 5, 9, 9 }, 9));                  // 2 of 5, ties count: anchored
        Assert.Empty(MixPlanner.Mountain(Array.Empty<int>()));
        Assert.Equal(new[] { 4 }, MixPlanner.Mountain(new[] { 4 }));
    }

    [Fact] // [AC-auto-mix-6]
    public void EqualKeyAndBpm_FollowsMountainExactly()
    {
        var tracks = new[] { 5, 1, 9, 3, 7, 2, 8 }.Select(e => T("8A", 120, e)).ToList();
        var o = MixPlanner.Order(null, tracks);
        Assert.Equal(new[] { 2, 3, 7, 8, 9, 5, 1 }, EnergiesInOrder(tracks, o));
        Assert.Equal(0, o.Jumps);
    }

    [Fact] // [AC-auto-mix-6]
    public void RealisticSet_ShowsMountain_NoJumps()
    {
        var tracks = Tracks(F1);
        var o = MixPlanner.Order(null, tracks);
        var e = EnergiesInOrder(tracks, o);
        int n = e.Length, max = e.Max(), peak = Array.IndexOf(e, max);
        Assert.Equal(0, o.Jumps);
        Assert.True(Pearson(e, MixPlanner.Mountain(e)) >= 0.8, string.Join(",", e));
        Assert.InRange(peak, n / 3.0, n - 2);
        Assert.True(e[0] <= max - 3 && e[^1] <= max - 3, string.Join(",", e));
        // Regression guard on the weights (a change here is a re-plan, not a fixture edit).
        Assert.Equal(new[] { 6, 12, 17, 10, 8, 1, 7, 18, 4, 9, 13, 2, 5, 11, 16, 14, 15, 3 }, o.Order.Select(i => i + 1));
    }

    [Fact] // [AC-auto-mix-6][EDGE-auto-mix-22]
    public void AnchoredMountain_StartsNearAnchorEnergy()
    {
        var tracks = Tracks(F1);
        var o = MixPlanner.Order(T("8A", 120, 6), tracks);
        var e = EnergiesInOrder(tracks, o);
        Assert.True(e[0] >= 5, string.Join(",", e));
        Assert.True(e.Take(6).Average() >= e.TakeLast(6).Average() + 2, string.Join(",", e));
        Assert.Equal(0, o.Jumps);
    }

    [Fact] // [AC-auto-mix-4][AC-auto-mix-6]
    public void HardSet_PeakInside_MinimalJumps()
    {
        var tracks = Tracks(F2);
        var o = MixPlanner.Order(null, tracks);
        var e = EnergiesInOrder(tracks, o);
        int peak = Array.IndexOf(e, e.Max());
        Assert.True(o.Jumps <= 3, $"jumps {o.Jumps}");   // four key clusters: three changes at least
        Assert.InRange(peak, 1, e.Length - 2);
        Assert.True(Pearson(e, MixPlanner.Mountain(e)) >= 0.3, string.Join(",", e));
    }

    [Fact] // [AC-auto-mix-6][EDGE-auto-mix-7]
    public void MountainSurvivesSongsWithoutEnergy()
    {
        var tracks = new[] { 5, 1, 9, 3, 7, 2, 8 }.Select(e => T("8A", 120, e)).Concat(new[] { T("8A", 120), T("8A", 120) }).ToList();
        var o = MixPlanner.Order(null, tracks);
        AssertPermutation(o, tracks.Count);
        var known = o.Order.Select(i => tracks[i].Energy).OfType<int>().ToArray();
        int peak = Array.IndexOf(known, known.Max());
        for (int i = 1; i <= peak; i++) Assert.True(known[i] >= known[i - 1], string.Join(",", known));
        for (int i = peak + 1; i < known.Length; i++) Assert.True(known[i] <= known[i - 1], string.Join(",", known));
    }

    // ------------------------------------------------------------------ missing data, ties, size

    [Fact] // [EDGE-auto-mix-12]
    public void NoEnergies_OrdersByKeyThenBpm()
    {
        var tracks = new[] { T("3B", 120), T("9A", 125), T("8A", 121) };
        var o = MixPlanner.Order(T("8A", 120), tracks);
        Assert.Equal(new[] { 2, 1, 0 }, o.Order);
        Assert.Equal(1, o.Jumps);   // 9A -> 3B
    }

    [Fact] // [EDGE-auto-mix-13]
    public void SingleEnergy_NoCrash()
    {
        var o = MixPlanner.Order(null, new[] { T("8A", 120), T("8A", 120, 5), T(null, null, null) with { Bpm = 121 } });
        AssertPermutation(o, 3);
        Assert.Equal(new[] { 5 }, MixPlanner.Mountain(new[] { 5 }, 9));
    }

    [Fact] // [EDGE-auto-mix-14]
    public void UnknownAnchorKey_NoBias()
    {
        // The anchor has no key: both candidates cost the same unknown-key amount, so BPM decides, whichever key it is.
        Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T(null, 120), new[] { T("3B", 124), T("8A", 121) }).Order);
        Assert.Equal(new[] { 1, 0 }, MixPlanner.Order(T(null, 120), new[] { T("8A", 124), T("3B", 121) }).Order);
    }

    [Fact] // [EDGE-auto-mix-15]
    public void Ties_EarlierRowWins_Deterministic()
    {
        var tracks = new[] { T("8A", 120, 5), T("8A", 120, 5), T("8A", 120, 5) };
        Assert.Equal(new[] { 0, 1, 2 }, MixPlanner.Order(null, tracks).Order);
        var f1 = Tracks(F2);
        Assert.Equal(MixPlanner.Order(null, f1).Order, MixPlanner.Order(null, f1).Order);
    }

    [Fact] // [EDGE-auto-mix-11]
    public void AllKeyJumps_StillOrdered_JumpsCounted()
    {
        var tracks = new[] { T("5A", 120), T("9B", 120), T("3B", 120), T("7A", 120) };
        var o = MixPlanner.Order(T("1A", 120), tracks);
        Assert.Equal(new[] { 0, 1, 2, 3 }, o.Order);
        Assert.Equal(4, o.Jumps);   // the anchor's transition counts too
    }

    [Fact] // [AC-auto-mix-9][EDGE-auto-mix-25]
    public void JumpCount_KnownClashesOnly()
    {
        Assert.True(MixPlanner.IsJump(T("8A", 120), T("3B", 120)));
        Assert.True(MixPlanner.IsJump(T("8A", 120), T("8A", 131)));
        Assert.False(MixPlanner.IsJump(T("8A", 120), T("8A", 130)));
        Assert.True(MixPlanner.IsJump(T(null, 120), T("8A", 170)));    // a known BPM gap still counts
        Assert.True(MixPlanner.IsJump(T("8A", null), T("3B", 120)));   // a known key clash still counts
        Assert.False(MixPlanner.IsJump(T(null, null, 5), T("3B", 170)));
        Assert.False(MixPlanner.IsJump(T(null, 120), T("3B", 125)));
        Assert.Equal(1, MixPlanner.Order(T("8A", 120), new[] { T("8A", 131) }).Jumps);
        Assert.Equal(0, MixPlanner.Order(T(null, null), new[] { T("3B", 200) }).Jumps);
    }

    [Fact] // [EDGE-auto-mix-20]
    public void InvalidCodeAndEnergy_TreatedAsUnknown()
    {
        var t = MixTrack.Of("13A", 120, 11);
        Assert.Equal((null, 120, null), (t.Code, t.Bpm, t.Energy));
        Assert.Null(MixTrack.Of("8A", null, 0).Energy);
        Assert.False(MixTrack.Of("Remix", null, null).HasData);
        Assert.Equal("8A", MixTrack.Of(" 8a ", null, null).Code);
    }

    [Fact] // [EDGE-auto-mix-16]
    public void MaxEntries_PermutationComplete()
    {
        var rng = new Random(20261209);
        var tracks = Enumerable.Range(0, QueueModel.MaxEntries)
            .Select(_ => T(Camelot.AllCodes[rng.Next(24)], rng.Next(60, 180), rng.Next(0, 11) is var e and > 0 ? e : null)).ToList();
        AssertPermutation(MixPlanner.Order(T("8A", 120, 5), tracks), QueueModel.MaxEntries);
    }

    [Fact] // [AC-auto-mix-5]
    public void JumpBpmGap_MatchesFilterCompatible() => Assert.Equal(LibraryViewModel.CompatibleBpmRange, MixPlanner.CompatibleBpmGap);

    // ------------------------------------------------------------------ QueueModel

    internal static SongKey K(string o) => new("M", "P", o);

    internal static string Name(string id, string? code, int? bpm, int? e) =>
        id + (e is { } en ? $" [E{en}]" : "") + (bpm is { } b ? $" ({b} BPM)" : "") + (code is { } c ? $" [{c}]" : "");

    private static SongKey KR(string id, (string Code, int Bpm, int E) r) => K(Name(id, r.Code, r.Bpm, r.E));

    private static string[] Names(QueueModel q) => q.Entries.Select(e => e.Key.OptionName).ToArray();

    [Fact] // [AC-auto-mix-3][EDGE-auto-mix-3]
    public void MixAfter_AnchorAndAboveFixed_IdsKept()
    {
        var q = new QueueModel();
        q.Add(new[] { K("p0 [E9] (90 BPM) [1B]"), K("p1 [E1] (200 BPM) [5A]"), K("anchor [E5] (120 BPM) [8A]") });
        q.Add(F1.Take(8).Select((r, i) => KR("r" + i, r)));
        var before = q.Entries.Select(e => e.EntryId).ToArray();
        int version = q.Version;
        var mix = q.MixAfter(before[2]);
        Assert.NotNull(mix);
        Assert.True(mix!.Changed);
        Assert.Equal(8, mix.Mixed);
        Assert.Equal(before.Take(3), q.Entries.Take(3).Select(e => e.EntryId));
        Assert.Equal(before.OrderBy(g => g), q.Entries.Select(e => e.EntryId).OrderBy(g => g));
        Assert.NotEqual(before, q.Entries.Select(e => e.EntryId));
        Assert.Equal(version + 1, q.Version);
    }

    [Fact] // [AC-auto-mix-8][EDGE-auto-mix-6][EDGE-auto-mix-8]
    public void MixAfter_NonPlayableKeepSlots_NoDataAfterMixed()
    {
        var q = new QueueModel();
        q.Add(new[]
        {
            K("anchor [E5] (120 BPM) [8A]"), K("x1 [E9] (120 BPM) [8A]"), K("stale [E1] (120 BPM) [8A]"), K("plain one"), K("x2 [E1] (120 BPM) [8A]"),
            K("failed [E3] (120 BPM) [8A]"), K("plain two"), K("x3 [E5] (120 BPM) [8A]"), K("unplayable [E2] (120 BPM) [8A]"),
        });
        q.Mark(q.Entries[2], EntryStatus.Stale, "gone");
        q.Mark(q.Entries[5], EntryStatus.Failed, "error");
        q.Mark(q.Entries[8], EntryStatus.Unplayable, "duplicate");
        var mix = q.MixAfter(q.Entries[0].EntryId);
        var names = Names(q);
        Assert.Equal(3, mix!.Mixed);
        Assert.StartsWith("anchor", names[0]);
        Assert.StartsWith("stale", names[2]);
        Assert.StartsWith("failed", names[5]);
        Assert.StartsWith("unplayable", names[8]);
        Assert.All(new[] { names[1], names[3], names[4] }, n => Assert.StartsWith("x", n));
        Assert.Equal(new[] { "plain one", "plain two" }, new[] { names[6], names[7] });
    }

    [Fact] // [EDGE-auto-mix-1][EDGE-auto-mix-2][EDGE-auto-mix-27]
    public void MixAfter_FewerThanTwoWithData_NullNoVersion()
    {
        var q = new QueueModel();
        Assert.Null(q.MixAfter(null));
        q.Add(new[] { K("x [E3] (120 BPM) [8A]"), K("plain"), K("y [E5] (120 BPM) [8A]") });
        int version = q.Version;
        Assert.Null(q.MixAfter(q.Entries[0].EntryId));   // one with data after the anchor (plus a plain one)
        Assert.Null(q.MixAfter(q.Entries[2].EntryId));   // the anchor is the last row
        q.Mark(q.Entries[2], EntryStatus.Stale, "gone");
        Assert.Null(q.MixAfter(null));                   // a stale song doesn't count
        Assert.Equal(version, q.Version);
        Assert.Equal(new[] { "x [E3] (120 BPM) [8A]", "plain", "y [E5] (120 BPM) [8A]" }, Names(q));
    }

    [Fact] // [EDGE-auto-mix-5]
    public void MixAfter_UnknownOrNullAnchor_MixesWhole_OpenerByMountain()
    {
        foreach (Guid? anchor in new Guid?[] { null, Guid.NewGuid() })
        {
            var q = new QueueModel();
            q.Add(new[] { K("a [E9] (120 BPM) [8A]"), K("b [E1] (120 BPM) [8A]"), K("c [E5] (120 BPM) [8A]") });
            Assert.True(q.MixAfter(anchor)!.Changed);
            Assert.StartsWith("b", Names(q)[0]);
        }
    }

    [Fact] // [EDGE-auto-mix-9]
    public void MixAfter_Duplicates_BothKept_NeverBackToBack()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a [E9] (120 BPM) [8A]"), K("a [E9] (120 BPM) [8A]"), K("b [E1] (120 BPM) [8A]") });
        var ids = q.Entries.Select(e => e.EntryId).OrderBy(g => g).ToArray();
        q.MixAfter(null);
        Assert.Equal(ids, q.Entries.Select(e => e.EntryId).OrderBy(g => g));
        Assert.Equal(2, Names(q).Count(n => n.StartsWith("a ")));   // here the mountain opens on b, so the copies meet: nothing else is left

        // A copy of the playing song isn't put straight after it, and copies across the set are kept apart.
        var p = new QueueModel();
        p.Add(new[] { K("a [E6] (120 BPM) [8A]"), K("b [E2] (124 BPM) [9A]"), K("c [E9] (126 BPM) [9A]"), K("a [E6] (120 BPM) [8A]"), K("d [E3] (115 BPM) [7A]") });
        p.MixAfter(p.Entries[0].EntryId);
        Assert.NotEqual(Names(p)[0], Names(p)[1]);
        var w = new QueueModel();
        w.Add(new[] { "a [E2] (120 BPM) [8A]", "b [E5] (121 BPM) [9A]", "c [E8] (119 BPM) [8A]", "d [E4] (122 BPM) [8B]" }.SelectMany(n => new[] { K(n), K(n) }));
        w.MixAfter(null);
        var names = Names(w);
        for (int i = 1; i < names.Length; i++) Assert.NotEqual(names[i - 1], names[i]);
        Assert.False(w.MixAfter(null)!.Changed);   // still idempotent with copies
        Assert.Equal(1000, MixPlanner.RepeatSong);
        Assert.True(MixPlanner.RepeatSong > MixPlanner.KeyJump + MixPlanner.BpmCap + 9 * MixPlanner.ShapePerStep);   // only when nothing else is left
    }

    [Fact] // [EDGE-auto-mix-10]
    public void MixAfter_Twice_SecondUnchanged_VersionSame()
    {
        var q = new QueueModel();
        q.Add(F2.Select((r, i) => KR("r" + i, r)));
        Assert.True(q.MixAfter(null)!.Changed);
        var order = q.Entries.Select(e => e.EntryId).ToArray();
        int version = q.Version;
        var again = q.MixAfter(null);
        Assert.NotNull(again);
        Assert.False(again!.Changed);
        Assert.Equal(version, q.Version);
        Assert.Equal(order, q.Entries.Select(e => e.EntryId));
    }

    [Fact] // [AC-auto-mix-10][EDGE-auto-mix-18]
    public void MixAfter_UsesEnergyOverrides()
    {
        static EnergyOverrides Own(string baseName, int energy) =>
            EnergyOverrides.From(new[] { new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = baseName, Energy = energy } });

        // Upcoming songs: the opener is the lowest energy, by tag or by the DJ's own value.
        var q = new QueueModel();
        q.Add(new[] { K("hi [E9] (120 BPM) [8A]"), K("mid [E5] (120 BPM) [8A]") });
        q.MixAfter(null);
        Assert.StartsWith("mid", Names(q)[0]);
        q.MixAfter(null, Own("hi", 2));
        Assert.StartsWith("hi", Names(q)[0]);

        // The anchor's own energy (with its override) is where the mountain starts.
        var r = new QueueModel();
        r.Add(new[] { K("anchor [E2] (120 BPM) [8A]"), K("x [E3] (120 BPM) [8A]"), K("y [E9] (120 BPM) [8A]"), K("z [E8] (120 BPM) [8A]") });
        var anchor = r.Entries[0].EntryId;
        r.MixAfter(anchor);
        Assert.StartsWith("x", Names(r)[1]);   // tag E2: everything is at or above it, so the rise starts at 3
        r.MixAfter(anchor, Own("anchor", 9));
        Assert.StartsWith("y", Names(r)[1]);   // own E9: start at the top and ease down
    }

    [Fact] // [AC-auto-mix-6][EDGE-auto-mix-26]
    public void MixAfter_LoudPlayedSong_StillBuildsMountain()
    {
        var q = new QueueModel();
        q.Add(new[] { K("loud [E10] (120 BPM) [8A]") });
        q.Add(F1.Select((r, i) => KR("r" + i, r)));
        var mix = q.MixAfter(q.Entries[0].EntryId);
        var e = q.Entries.Skip(1).Select(x => SongNameParser.Parse(x.Key.OptionName).Energy!.Value).ToArray();
        int peak = Array.IndexOf(e, e.Max());
        Assert.True(e[0] <= 3, string.Join(",", e));
        Assert.InRange(peak, 6, 16);
        Assert.True(e[^1] <= 7, string.Join(",", e));
        Assert.True(Pearson(e, MixPlanner.Mountain(e)) >= 0.6, string.Join(",", e));
        Assert.Equal(0, mix!.Jumps);
    }

    // ------------------------------------------------------------------ engine: a pending failure retry

    [Fact] // [EDGE-auto-mix-23][AC-auto-mix-8]
    public void MixInFrameAfterAutomaticFailure_RetryPlaysFirstMixed()
    {
        string[] names = { "a [E5] (120 BPM) [8A] (00:01:00)", "f [E6] (120 BPM) [8A] (00:01:00)", "x [E9] (120 BPM) [8A] (00:01:00)",
                           "y [E2] (120 BPM) [8A] (00:01:00)", "z [E7] (120 BPM) [8A] (00:01:00)" };
        var r = new EngineRig(names.Select(n => SongLibraryTests.S(n)).ToArray());
        var ids = r.AddAll(names);
        r.Pen.FailSetOption[names[1]] = 5;
        r.Frame(new Cmd.Play());
        r.Wait(2);
        r.Frame(new Cmd.Next());   // the automatic attempt on f fails; its retry runs next frame
        Assert.Equal(EntryStatus.Failed, r.Queue.Entries[1].Status);
        Assert.NotNull(r.Queue.MixAfter(r.Engine.CurrentEntryId ?? r.Engine.LastPlayedEntryId));   // edits drain before the tick
        r.Frame();
        Assert.Equal(ids[1], r.Queue.Entries[1].EntryId);                  // f kept its row
        Assert.Equal(r.Queue.Entries[2].EntryId, r.Engine.CurrentEntryId);   // the retry lands on the first mixed song
        Assert.NotEqual(PlaybackState.Idle, r.Engine.State);
    }

    // ------------------------------------------------------------------ controller

    internal static ControllerRig MixRig(params string[] options)
    {
        var r = new ControllerRig(new Configuration { SongModsChosen = true, SongModDirectories = ["Muzik", "Mix"] });
        var opts = new List<string> { Off() };
        for (int i = 0; i < options.Length; i++) opts.Add(SongOption(options[i], $"m{i}.scd"));
        r.Mods.V4("Mix", "Mix Mod", Group("Set", opts.ToArray()));
        r.Pen.List!["Mix"] = "Mix Mod";
        r.Pen.Mods["Mix"] = new ModState(true, SongLibraryTests.Sel(("Set", "Off")));
        r.Start();
        r.Controller.Post(new Edit.AddToQueue(options.Select(o => new SongKey("Mix", "Set", o)).ToList()));
        r.Update();
        return r;
    }

    internal static readonly string[] Set =
    {
        "s0 [E5] (120 BPM) [8A] (00:01:00)", "s1 [E9] (121 BPM) [8A] (00:01:00)", "s2 [E1] (119 BPM) [9A] (00:01:00)",
        "s3 [E7] (122 BPM) [8A] (00:01:00)", "s4 [E3] (120 BPM) [9A] (00:01:00)", "s5 [E8] (118 BPM) [8A] (00:01:00)",
    };

    private static string[] ExpectedAfter(string[] queued, int anchor)
    {
        static MixTrack Of(string n) { var p = SongNameParser.Parse(n); return MixTrack.Of(p.CamelotCode, p.Bpm, p.Energy); }
        var rest = queued.Skip(anchor + 1).ToList();
        int run = 1;   // the anchor and the songs right above it in its key
        while (run <= anchor && Of(queued[anchor - run]).Code == Of(queued[anchor]).Code) run++;
        var o = MixPlanner.Order(Of(queued[anchor]), rest.Select(Of).ToList(), MixShape.Mountain, run);
        return queued.Take(anchor + 1).Concat(o.Order.Select(i => rest[i])).ToArray();
    }

    [Fact] // [AC-auto-mix-3][AC-auto-mix-9][EDGE-auto-mix-3]
    public void AutoMixQueue_WhilePlaying_KeepsPlaying_ReordersAfter_SavesAndReports()
    {
        using var r = MixRig(Set);
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.True(r.Snap.Queue[1].IsCurrent);
        var playing = r.Snap.Queue[1].EntryId;
        r.Controller.Post(new Edit.AutoMixQueue());
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        var expected = ExpectedAfter(Set, 1);
        Assert.Equal(expected, r.Snap.Queue.Select(q => q.Key.OptionName));
        Assert.NotEqual(Set, expected);
        Assert.Equal(playing, r.Snap.Queue[1].EntryId);
        Assert.True(r.Snap.Queue[1].IsCurrent);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.Equal(expected, r.Config.CurrentQueue.Select(i => i.OptionName));
        Assert.Equal(string.Format(Strings.Queue.MixedFmt, 4, 0), r.Snap.EditMessage);
    }

    [Fact] // [EDGE-auto-mix-10][EDGE-auto-mix-1]
    public void AutoMixQueue_Twice_SecondKeepsOrder_MessageStillShows_TooFewNoMessage()
    {
        using var r = MixRig(Set);
        r.Controller.Post(new Edit.AutoMixQueue());
        r.Update();
        var expected = string.Format(Strings.Queue.MixedFmt, Set.Length, 0);
        Assert.Equal(expected, r.Snap.EditMessage);
        Assert.Equal(ExpectedAfterWhole(Set), r.Snap.Queue.Select(q => q.Key.OptionName));
        var once = r.Snap.Queue.Select(q => q.EntryId).ToArray();
        r.Controller.Post(new Edit.SaveQueueAs("set", false));   // another message in between
        r.Update();
        Assert.NotEqual(expected, r.Snap.EditMessage);
        r.Controller.Post(new Edit.AutoMixQueue());   // already in mix order: nothing moves, the message still shows
        r.Update();
        Assert.Equal(expected, r.Snap.EditMessage);
        Assert.Equal(once, r.Snap.Queue.Select(q => q.EntryId));

        using var few = MixRig(Set[0], "plain (00:01:00)");   // one song with data: no reorder, no message
        few.Controller.Post(new Edit.SaveQueueAs("few", false));
        few.Update();
        Assert.NotNull(few.Snap.EditMessage);
        few.Controller.Post(new Edit.AutoMixQueue());
        few.Update();
        Assert.Null(few.Snap.EditMessage);   // the mix has nothing to say
        Assert.Equal(new[] { Set[0], "plain (00:01:00)" }, few.Snap.Queue.Select(q => q.Key.OptionName));
    }

    internal static string[] ExpectedAfterWhole(string[] queued, MixShape shape = MixShape.Mountain)
    {
        static MixTrack Of(string n) { var p = SongNameParser.Parse(n); return MixTrack.Of(p.CamelotCode, p.Bpm, p.Energy); }
        var o = MixPlanner.Order(null, queued.Select(Of).ToList(), shape);
        return o.Order.Select(i => queued[i]).ToArray();
    }

    [Fact] // [EDGE-auto-mix-4]
    public void AutoMixQueue_Stopped_AnchorsOnLastPlayed()
    {
        using var r = MixRig(Set);
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        r.Controller.Post(new Edit.AutoMixQueue());
        r.Update();
        Assert.Equal(ExpectedAfter(Set, 1), r.Snap.Queue.Select(q => q.Key.OptionName));
        Assert.Equal(r.Snap.Queue[2].EntryId, QueueViewModel.UpNext(r.Snap)?.EntryId);
    }

    [Fact] // [AC-cue-issues-25]
    public void AllPlayed_Stopped_MixesWholeQueue_PlayFromTop()
    {
        using var r = MixRig(Set);
        r.Controller.Post(new Cmd.Play(r.Snap.Queue[^1].EntryId));
        r.Wait(3);
        r.Controller.Post(new Edit.AutoMixQueue());   // still playing the last song: nothing to mix
        r.Update();
        Assert.Equal(Set, r.Snap.Queue.Select(q => q.Key.OptionName));
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        r.Controller.Post(new Edit.AutoMixQueue());
        r.Update();
        Assert.Equal(ExpectedAfterWhole(Set), r.Snap.Queue.Select(q => q.Key.OptionName));
        Assert.Null(r.Snap.Playback.LastPlayedEntryId);
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.True(r.Snap.Queue[0].IsCurrent);
    }

    [Fact] // [AC-cue-issues-24]
    public void RemoveLastPlayed_MarkerMovesBack()
    {
        using var r = MixRig(Set);
        r.Controller.Post(new Cmd.Play(r.Snap.Queue[2].EntryId));
        r.Wait(3);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        var (above, next) = (r.Snap.Queue[1].EntryId, r.Snap.Queue[3].EntryId);
        r.Controller.Post(new Edit.RemoveEntry(r.Snap.Queue[2].EntryId));
        r.Update();
        Assert.Equal(above, r.Snap.Playback.LastPlayedEntryId);
        Assert.Equal(next, QueueViewModel.UpNext(r.Snap)?.EntryId);
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Equal(next, r.Snap.Playback.CurrentEntryId);
    }

    [Fact] // [EDGE-cue-issues-27]
    public void RemoveOnlyPlayed_MarkerCleared()
    {
        using var r = MixRig(Set);
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        r.Controller.Post(new Edit.RemoveEntry(r.Snap.Queue[0].EntryId));
        r.Update();
        Assert.Null(r.Snap.Playback.LastPlayedEntryId);
        Assert.Equal(r.Snap.Queue[0].EntryId, QueueViewModel.UpNext(r.Snap)?.EntryId);
    }

    [Fact] // [EDGE-auto-mix-19]
    public void AutoMixQueue_WhileSwitching_TargetFixed()
    {
        using var r = MixRig(Set);
        r.Controller.Post(new Cmd.Play());
        r.Update();
        Assert.Equal(PlaybackState.Switching, r.Snap.Playback.State);
        var target = r.Snap.Playback.CurrentEntryId;
        Assert.Equal(r.Snap.Queue[0].EntryId, target);
        r.Controller.Post(new Edit.AutoMixQueue());
        r.Update();
        Assert.Equal(target, r.Snap.Queue[0].EntryId);
        Assert.Equal(ExpectedAfter(Set, 0), r.Snap.Queue.Select(q => q.Key.OptionName));
    }
}
