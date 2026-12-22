using Newtonsoft.Json;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Queues;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests;

public class CueModelTests
{
    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    private static SongKey K(string o) => new("M", "G", o);

    private static readonly CueModCatalog Cat = Catalog(Pickles(), Mixed(isSongMod: false));

    private static CueValues PicklesOn(string dance = "NoiraXIV: Maitake", string flame = "Off") =>
        Initial(Cat, ("Pickles", On(("Dances", new[] { dance }), ("Flamethrower", new[] { flame }))), ("Mixed", On(("Dance Animations", Array.Empty<string>()))));

    [Fact] // [AC-dances-vfx-11]
    public void Config_CueRoundTrip_SingleMultiEmptyMulti_SavedQueueDeepCopy()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b"), K("c") });
        var ids = q.Entries.Select(e => e.EntryId).ToList();
        q.EditCue(new[] { ids[0] }, new CueEdit.Set(Set("Pickles", "Dances", "PA: Run It Down")), Cat, 0);
        q.EditCue(new[] { ids[1] }, new CueEdit.Set(Set("Mixed", "VFX Options", "Lasers", "Smoke")), Cat, 0);
        q.EditCue(new[] { ids[2] }, new CueEdit.Set(Set("Mixed", "VFX Options")), Cat, 0);   // Multi Off: an empty list
        var c = new Configuration { CurrentQueue = q.ToData() };
        var store = new SavedQueueStore(c, () => DateTime.UnixEpoch);
        Assert.Null(store.Save("Friday", c.CurrentQueue, false));
        var back = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(c, Dalamud), Dalamud)!;
        back.Clamp();
        var q2 = new QueueModel();
        q2.Replace(back.SavedQueues[0].Items, null);
        Assert.Equal(new[] { "PA: Run It Down" }, q2.Entries[0].Cue.Get("Pickles", "Dances")!.Options);
        Assert.Equal(new[] { "Lasers", "Smoke" }, q2.Entries[1].Cue.Get("Mixed", "VFX Options")!.Options);
        Assert.Empty(q2.Entries[2].Cue.Get("Mixed", "VFX Options")!.Options);
        // The saved copy shares nothing with the current queue's data.
        c.CurrentQueue[0].Cue![0].Options[0] = "changed";
        c.CurrentQueue[0].Cue!.Add(new CueItemData { ModDirectory = "x", GroupName = "y" });
        Assert.Equal("PA: Run It Down", c.SavedQueues[0].Items[0].Cue![0].Options[0]);
        Assert.Single(c.SavedQueues[0].Items[0].Cue!);
    }

    [Fact] // [EDGE-dances-vfx-32]
    public void Caps_PerItemOnEdits_Refused()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a") });
        var id = new[] { q.Entries[0].EntryId };
        var big = new Cue(Enumerable.Range(0, Configuration.MaxCueChanges + 1).Select(i => Set("Pickles", "G" + i, "x")));
        Assert.Equal(string.Format(Localization.Strings.Cue.TooManyChangesFmt, Configuration.MaxCueChanges), q.EditCue(id, new CueEdit.Replace(big), Cat, 0));
        var many = Enumerable.Range(0, Configuration.MaxCueOptions + 1).Select(i => "o" + i).ToArray();
        Assert.Equal(string.Format(Localization.Strings.Cue.TooManyOptionsFmt, Configuration.MaxCueOptions), q.EditCue(id, new CueEdit.Set(Set("Mixed", "VFX Options", many)), Cat, 0));
        Assert.True(q.Entries[0].Cue.IsEmpty);
        int v = q.Version;
        Assert.Null(q.EditCue(id, new CueEdit.Set(Set("Pickles", "Dances", "PA: Run It Down")), Cat, 0));
        Assert.Equal(v + 1, q.Version);
        Assert.Null(q.EditCue(id, new CueEdit.Set(Set("Pickles", "Dances", "PA: Run It Down")), Cat, 0));
        Assert.Equal(v + 1, q.Version);   // the same value again: no change, nothing to save
    }

    [Fact] // [EDGE-dances-vfx-68]
    public void Clamp_KeepsOverCapOptionLists_EditRefusesPast64()
    {
        var many = Enumerable.Range(0, 70).Select(i => "o" + i).ToList();
        var c = new Configuration();
        c.CurrentQueue.Add(new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "a", Cue = [new CueItemData { ModDirectory = "Mixed", GroupName = "VFX Options", Options = many }] });
        c.Clamp();
        Assert.Equal(70, c.CurrentQueue[0].Cue![0].Options.Count);
        var q = new QueueModel();
        q.Replace(c.CurrentQueue, null);
        Assert.Equal(70, q.Entries[0].Cue.Changes[0].Options.Count);
        Assert.NotNull(q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Set(Set("Mixed", "VFX Options", many.Take(65).ToArray())), Cat, 0));
        Assert.Null(q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Set(Set("Mixed", "VFX Options", many.Take(64).ToArray())), Cat, 0));
    }

    [Fact] // [EDGE-dances-vfx-54][EDGE-dances-vfx-67]
    public void TotalCap_DjActionsRefused_StartupAndClampExempt_LoadExcludesReplacedQueue()
    {
        int max = Configuration.MaxSavedCueChanges;
        var huge = Enumerable.Range(0, max + 5).Select(i => new QueueItemData
        {
            ModDirectory = "M", GroupName = "G", OptionName = "s" + (i % 1500),
            Cue = [new CueItemData { ModDirectory = "Pickles", GroupName = "Flamethrower", Options = ["Red"] }],
        }).Take(QueueModel.MaxEntries).ToList();
        // Spread the over-cap total across the current queue: many changes per item, kept as read.
        foreach (var i in huge) i.Cue = Enumerable.Range(0, 30).Select(g => new CueItemData { ModDirectory = "Pickles", GroupName = "G" + g, Options = ["x"] }).ToList();
        var c = new Configuration { CurrentQueue = huge };
        c.Clamp();
        Assert.True(c.CueChangeCount > max);
        var q = new QueueModel();
        Assert.Null(q.Replace(c.CurrentQueue, null));   // startup: uncapped
        Assert.True(q.CueChangeCount > max);
        // A DJ addition over the cap is refused; removals still go through.
        Assert.NotNull(q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Set(Set("Pickles", "Dances", "PA: Run It Down")), Cat, 0));
        Assert.Null(q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.ClearAll(), Cat, 0));
        // Load: counted with the saved queues but without the queue it replaces.
        var small = new List<QueueItemData> { new() { ModDirectory = "M", GroupName = "G", OptionName = "x", Cue = [new CueItemData { ModDirectory = "P", GroupName = "D", Options = ["a"] }] } };
        Assert.Null(q.Replace(small, otherCueChanges: max - 1));
        Assert.NotNull(q.Replace(small, otherCueChanges: max));
        Assert.NotNull(q.Append(small, otherCueChanges: max - 1));   // 1 in the queue + 1 appended
        // Saving counts the current queue and every saved queue.
        var cfg = new Configuration { CurrentQueue = small };
        var store = new SavedQueueStore(cfg, () => DateTime.UnixEpoch);
        cfg.SavedQueues.Add(new SavedQueue { Name = "Big", Items = Enumerable.Range(0, 1).Select(_ => new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "b", Cue = Enumerable.Range(0, max - 1).Select(g => new CueItemData { ModDirectory = "P", GroupName = "g" + g, Options = ["x"] }).ToList() }).ToList() });
        Assert.Equal(string.Format(Localization.Strings.Cue.TotalCapFmt, max), store.Save("Friday", small, false));
    }

    [Fact] // [AC-dances-vfx-11]
    public void CueFolding_CarriesForward_SetAt_ConcreteValues()
    {
        var cues = new[]
        {
            C(Set("Pickles", "Flamethrower", "Red")),
            Cue.Empty,
            C(Set("Pickles", "Dances", "PA: Run It Down")),
            C(Set("Pickles", "Flamethrower", "Off")),
        };
        var init = PicklesOn();
        var at1 = CueFolding.Fold(cues, 1, Cat, init);
        Assert.Equal(new[] { "Red" }, at1.Get("Pickles", "Flamethrower"));   // carried forward from #1
        Assert.Equal(0, at1.SetAtOf("Pickles", "Flamethrower"));
        Assert.Equal(new[] { "NoiraXIV: Maitake" }, at1.Get("Pickles", "Dances"));
        Assert.Null(at1.SetAtOf("Pickles", "Dances"));   // as it was at Play
        Assert.Equal(new[] { "Off" }, at1.Get("Pickles", "Snow"));   // absent from the read: the group's default, concrete
        var at3 = CueFolding.Fold(cues, 3, Cat, init);
        Assert.Equal(new[] { "Off" }, at3.Get("Pickles", "Flamethrower"));
        Assert.Equal(new[] { "PA: Run It Down" }, at3.Get("Pickles", "Dances"));
        Assert.Equal(2, at3.SetAtOf("Pickles", "Dances"));
        Assert.Equal(new[] { ("Pickles", "Flamethrower"), ("Pickles", "Dances") }.ToHashSet(), at3.Domain.ToHashSet());
    }

    [Fact] // [EDGE-dances-vfx-45][EDGE-dances-vfx-46]
    public void CueFolding_TouchedGroupBackToBaseline_UntouchedUsesInitialRead()
    {
        // Flamethrower was touched this set (baseline Off) and is now Red; Snow wasn't touched (read: Light).
        var initial = Initial(Cat, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }), ("Flamethrower", new[] { "Off" }), ("Snow", new[] { "Light" }))));
        var touched = new HashSet<(string, string)> { ("Pickles", "Flamethrower") };
        var cues = new[] { Cue.Empty, C(Set("Pickles", "Flamethrower", "Red")) };
        var before = CueFolding.Fold(cues, 0, Cat, initial, touched);   // Previous back to #1: before the cue
        Assert.Equal(new[] { "Off" }, before.Get("Pickles", "Flamethrower"));
        Assert.Contains(("Pickles", "Flamethrower"), before.Domain);
        Assert.Equal(new[] { "Light" }, before.Get("Pickles", "Snow"));
        Assert.DoesNotContain(("Pickles", "Snow"), before.Domain);
        // The cued entry removed: nothing sets it any more, but it's touched, so it stays in the domain at its baseline.
        var removed = CueFolding.Fold(new[] { Cue.Empty, Cue.Empty }, 1, Cat, initial, touched);
        Assert.Equal(new[] { "Off" }, removed.Get("Pickles", "Flamethrower"));
        Assert.Contains(("Pickles", "Flamethrower"), removed.Domain);
    }

    [Fact] // [EDGE-dances-vfx-47][EDGE-dances-vfx-41]
    public void CueFolding_ConflictOffFromCausingIndex_HoldsAtNPlus1_UndoneBeforeIt()
    {
        // The mixed mod's Multi Dance Animations is on (Hips: the same .pap as Pickles' dances).
        var init = Initial(Cat, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))), ("Mixed", On(("Dance Animations", new[] { "Hips" }))));
        var cues = new[] { Cue.Empty, C(Set("Pickles", "Dances", "PA: Run It Down")), Cue.Empty };
        var at1 = CueFolding.Fold(cues, 1, Cat, init);
        Assert.Empty(at1.Get("Mixed", "Dance Animations")!);   // turned off: [] for a Multi group
        Assert.Equal(1, at1.ConflictOff[("Mixed", "Dance Animations")]);
        Assert.Contains(("Mixed", "Dance Animations"), at1.Domain);
        Assert.Empty(CueFolding.Fold(cues, 2, Cat, init).Get("Mixed", "Dance Animations")!);   // holds at N+1
        Assert.Equal(new[] { "Hips" }, CueFolding.Fold(cues, 0, Cat, init).Get("Mixed", "Dance Animations"));   // before its cause
        // Picking the Multi dance instead: Pickles' Dances has no Off, so it's a note, not a change.
        var multi = new[] { C(Set("Mixed", "Dance Animations", "Hips")) };
        var r = CueFolding.Fold(multi, 0, Cat, init);
        Assert.Equal((("Pickles", "Dances"), 0), Assert.Single(r.NoOff));
        Assert.Equal(new[] { "NoiraXIV: Maitake" }, r.Get("Pickles", "Dances"));
        // A dance on other paths doesn't conflict.
        Assert.Empty(CueFolding.Fold(new[] { C(Set("Mixed", "Dance Animations", "Spin")) }, 0, Cat, init).NoOff);
    }

    [Fact] // [EDGE-dances-vfx-62][EDGE-dances-vfx-71][EDGE-dances-vfx-73]
    public void CueFolding_EnabledOnlyByValueWithFiles_OffOnlyDoesNotEnable_ManipOnlyEnables_ConflictIgnoresDisabledMod()
    {
        var off = Initial(Cat, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))), ("Mixed", null));   // Mixed: no settings = off
        // Off-only values never turn a mod on.
        var offOnly = CueFolding.Fold(new[] { C(Set("Mixed", "VFX Options")) }, 0, Cat, off);
        Assert.False(offOnly.IsEnabled("Mixed"));
        Assert.Empty(offOnly.EnabledFrom);
        // A value with files does, from its index; Glow is Manipulations-only, which counts.
        var cues = new[] { Cue.Empty, C(Set("Mixed", "VFX Options", "Glow")) };
        Assert.False(CueFolding.Fold(cues, 0, Cat, off).IsEnabled("Mixed"));
        var on = CueFolding.Fold(cues, 1, Cat, off);
        Assert.True(on.IsEnabled("Mixed"));
        Assert.Equal(1, on.EnabledFrom["Mixed"]);
        // A disabled mod's dance group overlapping a picked dance isn't turned off (it isn't on).
        var conflict = CueFolding.Fold(new[] { C(Set("Pickles", "Dances", "PA: Run It Down")) }, 0, Cat, off);
        Assert.Empty(conflict.ConflictOff);
        Assert.Equal(new[] { "Hips" }, conflict.Get("Mixed", "Dance Animations"));   // its default, left alone
    }

    [Fact] // [EDGE-dances-vfx-72]
    public void CueFolding_SongModEnabledFromReadOnly_CueValuesNeverEnableIt()
    {
        var cat = Catalog(Pickles(), Mixed(isSongMod: true));
        var disabled = Initial(cat, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))), ("Mixed", new ModState(false, new Dictionary<string, IReadOnlyList<string>>())));
        var cues = new[] { C(Set("Mixed", "VFX Options", "Lasers"), Set("Mixed", "Dance Animations", "Hips")), C(Set("Pickles", "Dances", "PA: Run It Down")) };
        for (int n = 0; n < cues.Length; n++)
        {
            var r = CueFolding.Fold(cues, n, cat, disabled);
            Assert.False(r.IsEnabled("Mixed"));
            Assert.Empty(r.ConflictOff);
        }
        // Enabled in the read: stays enabled, whatever a baseline said (the caller builds initial from the read).
        var enabled = Initial(cat, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))), ("Mixed", On()));
        Assert.True(CueFolding.Fold(cues, 1, cat, enabled).IsEnabled("Mixed"));
    }

    [Fact] // [EDGE-dances-vfx-17][EDGE-dances-vfx-18]
    public void CueFolding_IncludesEveryEarlierEntry()
    {
        // Entries 0 and 1 never played (skipped, unplayable or stale): their cues still count for a jump to #3.
        var cues = new[] { C(Set("Pickles", "Flamethrower", "Blue")), C(Set("Pickles", "Snow", "Heavy")), Cue.Empty, Cue.Empty };
        var q = new QueueModel();
        q.Add(Enumerable.Range(0, 4).Select(i => K("s" + i)));
        q.Mark(q.Entries[1], EntryStatus.Unplayable, "x");
        q.Mark(q.Entries[0], EntryStatus.Stale, "y");
        for (int i = 0; i < 4; i++) q.EditCue(new[] { q.Entries[i].EntryId }, new CueEdit.Replace(cues[i]), Cat, 0);
        var r = CueFolding.Fold(q.Cues, 3, Cat, PicklesOn());
        Assert.Equal(new[] { "Blue" }, r.Get("Pickles", "Flamethrower"));
        Assert.Equal(new[] { "Heavy" }, r.Get("Pickles", "Snow"));
    }

    [Fact] // [EDGE-dances-vfx-19][EDGE-dances-vfx-20]
    public void QueueModel_CueTravelsWithEntry()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("a"), K("b") });   // a duplicate song: each entry has its own cue
        var (a1, a2, b) = (q.Entries[0].EntryId, q.Entries[1].EntryId, q.Entries[2].EntryId);
        q.EditCue(new[] { a1 }, new CueEdit.Set(Set("Pickles", "Flamethrower", "Red")), Cat, 0);
        q.EditCue(new[] { a2 }, new CueEdit.Set(Set("Pickles", "Flamethrower", "Blue")), Cat, 0);
        q.MoveTo(b, 0);
        q.SortBy(SongSort.Name, descending: true);
        Assert.Equal("Red", q.Find(a1)!.Cue.Changes[0].Options[0]);
        Assert.Equal("Blue", q.Find(a2)!.Cue.Changes[0].Options[0]);
        Assert.True(q.Find(b)!.Cue.IsEmpty);
        q.Add(new[] { K("a") });
        Assert.True(q.Entries[^1].Cue.IsEmpty);   // a new entry starts with none
        // The fold follows the new order.
        q.MoveTo(a2, 0);
        Assert.Equal(new[] { "Red" }, CueFolding.Fold(q.Cues, q.Count - 1, Cat, PicklesOn()).Get("Pickles", "Flamethrower"));
        q.MoveTo(a1, 0);
        Assert.Equal(new[] { "Blue" }, CueFolding.Fold(q.Cues, q.Count - 1, Cat, PicklesOn()).Get("Pickles", "Flamethrower"));
        // Load and Append bring their cues.
        var data = q.ToData();
        var q2 = new QueueModel();
        q2.Replace(data, 0);
        q2.Append(data, 0);
        Assert.Equal(2 * q.CueChangeCount, q2.CueChangeCount);
    }

    [Fact] // [AC-dances-vfx-11][EDGE-dances-vfx-3][EDGE-dances-vfx-4][EDGE-dances-vfx-5][EDGE-dances-vfx-72]
    public void CueValidate_ReportsProblems()
    {
        var songCat = Catalog(Pickles(), Mixed(isSongMod: true));
        var leftAlone = Catalog(new CueMod("Pickles", "P", false, Pickles().Groups.Select(g => g.Name == "Snow" ? g with { Role = CueRole.LeaveAlone } : g).ToList()));
        Assert.Equal(CueProblem.None, CueFolding.Validate(Set("Pickles", "Dances", "PA: Run It Down"), songCat));
        Assert.Equal(CueProblem.ModMissing, CueFolding.Validate(Set("Gone", "Dances", "x"), songCat));
        Assert.Equal(CueProblem.GroupGone, CueFolding.Validate(Set("Pickles", "Lasers", "x"), songCat));
        Assert.Equal(CueProblem.OptionGone, CueFolding.Validate(Set("Pickles", "Dances", "Old Dance"), songCat));
        Assert.Equal(CueProblem.OptionGone, CueFolding.Validate(Set("Pickles", "Dances"), songCat));   // Single needs one
        Assert.Equal(CueProblem.LeftAlone, CueFolding.Validate(Set("Pickles", "Snow", "Light"), leftAlone));
        var off = Initial(songCat, ("Mixed", new ModState(false, new Dictionary<string, IReadOnlyList<string>>())));
        Assert.Equal(CueProblem.ModOff, CueFolding.Validate(Set("Mixed", "VFX Options", "Lasers"), songCat, off));
        Assert.Equal(CueProblem.None, CueFolding.Validate(Set("Mixed", "VFX Options", "Lasers"), songCat));
        Assert.Equal("its mod is off", CueFolding.Describe(CueProblem.ModOff));
        // A bad change is skipped by the fold; the others apply.
        var r = CueFolding.Fold(new[] { C(Set("Pickles", "Dances", "Old Dance"), Set("Pickles", "Flamethrower", "Red"), Set("Gone", "X", "y")) }, 0, songCat, Initial(songCat));
        Assert.Equal(new[] { "Red" }, r.Get("Pickles", "Flamethrower"));
        Assert.Equal(new[] { "NoiraXIV: Maitake" }, r.Get("Pickles", "Dances"));
        Assert.Equal(2, CueFolding.Problems(C(Set("Pickles", "Dances", "Old Dance"), Set("Pickles", "Flamethrower", "Red"), Set("Gone", "X", "y")), songCat).Count);
    }

    [Fact] // [AC-dances-vfx-7][EDGE-dances-vfx-21]
    public void CueEdit_ReplaceClearRoleClearAll()
    {
        var q = new QueueModel();
        q.Add(new[] { K("a"), K("b") });
        var ids = q.Entries.Select(e => e.EntryId).ToList();
        q.EditCue(new[] { ids[0] }, new CueEdit.Set(Set("Pickles", "Dances", "PA: Run It Down")), Cat, 0);
        q.EditCue(ids, new CueEdit.Set(Set("Pickles", "Flamethrower", "Red")), Cat, 0);   // a pick on several sets it on all
        Assert.All(q.Entries, e => Assert.Equal("Red", e.Cue.Get("Pickles", "Flamethrower")!.Options[0]));
        q.EditCue(new[] { ids[0] }, new CueEdit.ClearRole(CueRole.Vfx), Cat, 0);
        Assert.Equal(new[] { "Dances" }, q.Entries[0].Cue.Changes.Select(c => c.Group));
        var copied = q.Entries[0].Cue;
        q.EditCue(new[] { ids[1] }, new CueEdit.Replace(copied), Cat, 0);   // Paste replaces
        Assert.True(q.Entries[1].Cue.SameAs(copied));
        q.EditCue(new[] { ids[1] }, new CueEdit.Clear("Pickles", "Dances"), Cat, 0);
        Assert.True(q.Entries[1].Cue.IsEmpty);
        q.EditCue(ids, new CueEdit.ClearAll(), Cat, 0);
        Assert.All(q.Entries, e => Assert.True(e.Cue.IsEmpty));
        Assert.Null(q.ToData()[0].Cue);
    }

    [Fact] // [AC-dances-vfx-12]
    public void CueValues_Resolve_AbsentAndNullStateToDefaults()
    {
        var p = Pickles();
        var (none, enabledNone) = CueValues.Resolve(null, p);
        Assert.False(enabledNone);
        Assert.Equal(new[] { "NoiraXIV: Maitake" }, none[("Pickles", "Dances")]);
        Assert.Equal(new[] { "Off" }, none[("Pickles", "Snow")]);
        var (some, enabled) = CueValues.Resolve(new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["flamethrower"] = new[] { "Red" } }), p);
        Assert.True(enabled);
        Assert.Equal(new[] { "Red" }, some[("Pickles", "Flamethrower")]);   // group names match ignoring case
        Assert.Equal(new[] { "Off" }, some[("Pickles", "Snow")]);           // absent: the default
        var (multi, _) = CueValues.Resolve(new ModState(true, new Dictionary<string, IReadOnlyList<string>>()), Mixed());
        Assert.Equal(new[] { "Hips" }, multi[("Mixed", "Dance Animations")]);
        Assert.Empty(multi[("Mixed", "VFX Options")]);
    }

    [Fact] // [AC-cue-all-dances-11] [EDGE-cue-all-dances-51]
    public void SetDance_AppliesDisplacesPredicate_KeepsOthers()
    {
        var cat = Catalog(Pickles(), Mixed());
        var cue = C(Set("Pickles", "Dances", "PA: Run It Down"), Set("Pickles", "Snow", "Light"),
                                Set("Mixed", "Dance Animations", "Hips"));
        var picked = Set("Solo", "Dances", "Wave");
        var next = new CueEdit.SetDance(picked, c => c.Group == "Dances").ApplyTo(cue, cat);
        Assert.Equal(new[] { ("Pickles", "Snow"), ("Mixed", "Dance Animations"), ("Solo", "Dances") }, next.Changes.Select(c => c.Key));
        // Its own group is replaced, never dropped by the predicate.
        var again = new CueEdit.SetDance(Set("Solo", "Dances", "Bow"), _ => true).ApplyTo(next, cat);
        Assert.Equal("Bow", again.Get("Solo", "Dances")!.Options.Single());
    }
}
