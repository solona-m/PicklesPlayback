using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests;

/// <summary>The panel's pick, adoption, prune and recently-used decisions (docs/design/installed-dances.md). Pure.</summary>
public class PanelDancesTests
{
    private static IndexedMod Indexed(string dir, params (string Group, GroupType Type, string[] Options)[] groups) =>
        new(dir, dir, default, groups.Select(g => new IndexedDanceGroup(g.Group, g.Type, false, g.Options)).ToList());

    private static readonly DanceIndex Index = new("root", new[]
    {
        Indexed("Solo", ("Dances", GroupType.Single, new[] { "Wave", "Bow" })),
        Indexed("Poses", ("Poses", GroupType.Multi, new[] { "Sit" })),
        Indexed("Pickles", ("Dances", GroupType.Single, new[] { "PA: Run It Down" })),
        new IndexedMod("VfxOnly", "VfxOnly", default, Array.Empty<IndexedDanceGroup>()),
    });

    [Fact] // [AC-cue-all-dances-11] [EDGE-cue-all-dances-51]
    public void Displaces_CatalogPathsOverlapOnly_NoPathsKept_IndexOnlySingleFallback_MultiVfxUnknownKept()
    {
        var idle = Group("Pickles", "Idle", CueRole.Dance, GroupType.Single, Dance("Idle A", OtherPap), Dance("Idle B", OtherPap));
        var gated = Group("Pickles", "Gated", CueRole.Dance, GroupType.Single, new CueOption("G1", Array.Empty<string>(), true), new CueOption("G2", Array.Empty<string>(), true));
        var pickles = Pickles() with { Groups = Pickles().Groups.Concat(new[] { idle, gated }).ToList() };
        var other = new CueMod("Other", "Other", false, new[] { Group("Other", "Moves", CueRole.Dance, GroupType.Single, Dance("Step"), Dance("Hop")) });
        var cat = Catalog(pickles, Mixed(), other);

        var d = PanelDances.Displaces(Set("Other", "Moves", "Step"), cat, Index);
        Assert.True(d(Set("Pickles", "Dances", "PA: Run It Down")));      // same emote paths
        Assert.False(d(Set("Pickles", "Idle", "Idle A")));                // other paths
        Assert.False(d(Set("Pickles", "Gated", "G1")));                   // no paths known: the switch decides
        Assert.False(d(Set("Mixed", "Dance Animations", "Hips")));        // Multi
        Assert.False(d(Set("Pickles", "Snow", "Light")));                 // VFX
        Assert.False(d(Set("Pickles", "Nope", "X")));                     // unknown group of a read mod
        Assert.True(d(Set("Solo", "Dances", "Wave")));                    // not read: Single dance group in the index
        Assert.False(d(Set("Poses", "Poses", "Sit")));                    // not read: Multi
        Assert.False(d(Set("Unknown", "G", "X")));                        // nowhere
        Assert.False(d(Set("Other", "Moves", "Hop")));                    // its own group: replaced by the set itself

        // A picked dance with no known paths displaces no read dance.
        var none = PanelDances.Displaces(Set("Pickles", "Gated", "G2"), cat, Index);
        Assert.False(none(Set("Pickles", "Dances", "PA: Run It Down")));
        Assert.True(none(Set("Solo", "Dances", "Bow")));
    }

    [Fact] // [EDGE-cue-all-dances-29] [EDGE-cue-all-dances-39]
    public void Pending_CapEightDropsOldest_SupersedeRemovesIds_DroppedWhenEmpty_ModsAreHolders()
    {
        var p = new PanelDances();
        var ids = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToList();
        PendingPick? dropped = null;
        for (int i = 0; i < 9; i++) dropped = p.Add(new PendingPick(new[] { ids[i] }, Set("M" + i, "Dances", "X"), true)) ?? dropped;
        Assert.Equal(PanelDances.MaxPending, p.Pending.Count);
        Assert.Equal("M0", dropped!.Change.Mod);

        p.Add(new PendingPick(new[] { ids[1], ids[9] }, Set("Two", "Dances", "Y"), true));   // drops M1
        Assert.True(p.Supersede(new[] { ids[1] }));
        Assert.Equal(new[] { ids[9] }, p.Pending.Single(x => x.Change.Mod == "Two").EntryIds);
        Assert.False(p.Supersede(new[] { Guid.NewGuid() }));
        Assert.True(p.Supersede(new[] { ids[9] }));
        Assert.DoesNotContain(p.Pending, x => x.Change.Mod == "Two");
        Assert.Contains("M8", p.PendingMods);

        var mods = new[] { new CueModData { ModDirectory = "M8", AutoTicked = true } };
        Assert.Empty(p.Removals(mods, Array.Empty<Cue>(), Array.Empty<string>()));

        var taken = p.TakeCovered(m => m == "M8");
        Assert.Equal("M8", taken.Single().Change.Mod);
        Assert.Equal(new[] { "M8" }, p.Removals(mods, Array.Empty<Cue>(), Array.Empty<string>()));
        p.ClearPending();
        Assert.Empty(p.Pending);
    }

    [Fact] // [EDGE-cue-issues-26]
    public void PendingMultiPick_MergesPerSong()
    {
        var p = new PanelDances();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        p.Add(new PendingPick(ids, Set("M", "Poses", "Sit"), false, AddToCurrent: true));
        p.Supersede(new[] { ids[0] });
        var left = p.TakeCovered(_ => true).Single();
        Assert.True(left.AddToCurrent);   // still merged into the other song when its mod is read
        Assert.Equal(new[] { ids[1] }, left.EntryIds);
    }

    [Fact] // [EDGE-cue-all-dances-38]
    public void Adoption_OnlyMarkedEntries_OnlyIndexDanceGroups_VfxOnlyIgnored_NullUntilIndexReady_LeftOutCounted_SetClearedAfterDrain()
    {
        var p = new PanelDances();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var old = Guid.NewGuid();
        var queue = new[]
        {
            (old, C(Set("Poses", "Poses", "Sit"))),
            (a, C(Set("Solo", "Dances", "Wave"), Set("VfxOnly", "Fog", "Red"), Set("Pickles", "Dances", "PA: Run It Down"))),
            (b, C(Set("Poses", "Poses", "Sit"), Set("Solo", "Dances", "Bow"))),
        };
        p.MarkForAdoption(new[] { a, b });
        Assert.True(p.HasAdoption);
        Assert.Null(p.TakeAdoption(queue, Index, indexReady: false, _ => false, 0));
        Assert.True(p.HasAdoption);

        var r = p.TakeAdoption(queue, Index, true, d => d == "Pickles", 0)!.Value;
        Assert.Equal(new[] { "Solo", "Poses" }, r.Adopt);   // queue order; Pickles has data; VFX-only never
        Assert.Equal(0, r.LeftOut);
        Assert.False(p.HasAdoption);
        Assert.Empty(p.TakeAdoption(queue, Index, true, _ => false, 0)!.Value.Adopt);   // cleared: not re-adopted

        p.MarkForAdoption(new[] { a, b });
        var capped = p.TakeAdoption(queue, Index, true, _ => false, Configuration.MaxAutoCueMods - 1)!.Value;
        Assert.Equal(new[] { "Solo" }, capped.Adopt);
        Assert.Equal(2, capped.LeftOut);
    }

    [Fact] // [EDGE-cue-all-dances-44] [EDGE-cue-all-dances-48]
    public void Removals_HeldByQueuePendingOrAnyBaselineKey_EmptyWhenNothingToRemove_HandTickedNeverRemoved()
    {
        var p = new PanelDances();
        var mods = new[]
        {
            new CueModData { ModDirectory = "Hand" },
            new CueModData { ModDirectory = "Queued", AutoTicked = true },
            new CueModData { ModDirectory = "Live", AutoTicked = true },
            new CueModData { ModDirectory = "Waiting", AutoTicked = true },
            new CueModData { ModDirectory = "Free", AutoTicked = true },
        };
        p.Add(new PendingPick(new[] { Guid.NewGuid() }, Set("Waiting", "Dances", "X"), true));
        var cues = new[] { C(Set("Queued", "Dances", "X")), Cue.Empty };
        Assert.Equal(new[] { "Free" }, p.Removals(mods, cues, new[] { "Live" }));
        Assert.Empty(p.Removals(mods.Take(4), cues, new[] { "Live" }));
        Assert.Empty(p.Removals(new[] { new CueModData { ModDirectory = "Hand" } }, Array.Empty<Cue>(), Array.Empty<string>()));
    }

    [Fact] // [EDGE-cue-all-dances-46]
    public void ShouldDemote_OnlyForIndexDanceGroupReferences()
    {
        var p = new PanelDances();
        Assert.True(p.ShouldDemote("Solo", new[] { C(Set("Solo", "Dances", "Wave")) }, Index));
        Assert.False(p.ShouldDemote("Solo", new[] { C(Set("Solo", "Fog", "Red")) }, Index));   // not a dance group
        Assert.False(p.ShouldDemote("Solo", Array.Empty<Cue>(), Index));
        p.Add(new PendingPick(new[] { Guid.NewGuid() }, Set("Solo", "Dances", "Bow"), true));
        Assert.True(p.ShouldDemote("Solo", Array.Empty<Cue>(), Index));
    }

    [Fact] // [EDGE-cue-all-dances-20]
    public void PushRecent_MovesToFront_CapsAt50_ReturnsFalseWhenUnchanged()
    {
        var list = new List<RecentDanceData>();
        Assert.True(PanelDances.PushRecent(list, new DanceKey("A", "G", "1")));
        Assert.False(PanelDances.PushRecent(list, new DanceKey("A", "G", "1")));
        Assert.True(PanelDances.PushRecent(list, new DanceKey("A", "G", "2")));
        Assert.True(PanelDances.PushRecent(list, new DanceKey("A", "G", "1")));
        Assert.Equal(new[] { "1", "2" }, list.Select(r => r.OptionName));
        for (int i = 0; i < 60; i++) PanelDances.PushRecent(list, new DanceKey("B", "G", "x" + i));
        Assert.Equal(Configuration.MaxRecentDances, list.Count);
        Assert.Equal("x59", list[0].OptionName);
    }

    [Fact] // [EDGE-cue-all-dances-47]
    public void ReadMemo_Lru32_ForgetAndForgetAll()
    {
        var p = new PanelDances();
        static ModReadResult R(string d) => new(d, d, true, Array.Empty<SongGroup>(), Array.Empty<string>());
        for (int i = 0; i < 40; i++) p.Remember(R("M" + i));
        Assert.Equal(PanelDances.MemoSize, p.MemoCount);
        Assert.Null(p.Recall("M0"));
        Assert.NotNull(p.Recall("M39"));
        p.Remember(R("M8"));   // refreshed: now the newest
        p.Remember(R("New"));
        Assert.NotNull(p.Recall("M8"));
        Assert.Null(p.Recall("M9"));
        p.Forget("M8");
        Assert.Null(p.Recall("M8"));
        p.ForgetAll();
        Assert.Equal(0, p.MemoCount);
    }
}
