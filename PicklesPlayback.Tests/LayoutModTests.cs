using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using static PicklesPlayback.Tests.Support.ModFixtures;

namespace PicklesPlayback.Tests;

/// <summary>Penumbra "Layout" mods (docs/design/dances-and-vfx.md, "Layout mods"): synthetic shapes of Pickles' V6.54 pack.</summary>
public class LayoutModTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    private ModReadResult Read(string dir = "Layout") => ModReader.Read(mods.Root, dir, CancellationToken.None);

    private ModReadResult V4(params string[] groups)
    {
        mods.V4("M", "m", groups);
        return Read("M");
    }

    private static CueModCatalog Cat(ModReadResult r, params CueRoleData[] roles) =>
        CueModCatalog.Build(new Dictionary<string, ModReadResult> { [r.ModDirectory] = r },
                            new[] { new CueModData { ModDirectory = r.ModDirectory, Roles = roles.ToList() } }, _ => false);

    private static OptionInfo Opt(ModReadResult r, string group, string option) =>
        r.Groups.First(g => g.Name == group).Options.First(o => o.Name == option);

    private static SongGroup Grp(ModReadResult r, string group) => r.Groups.First(g => g.Name == group);

    /// <summary>The Layout mod ticked in a controller, every selector at its first option.</summary>
    private void AddLayout(ControllerRig r)
    {
        r.Mods.WriteLayoutMod();
        r.Pen.List!["Layout"] = "layout";
        r.Pen.Mods["Layout"] = On(("V5 Fog Color", new[] { "Off" }), ("v6 Booth", new[] { "Default (On)" }));
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Layout" });
    }

    private static bool Refreshable(CueModCatalog cat, string mod, ModState state, params CueChange[] changes)
    {
        var pen = new FakePenumbra();
        pen.Mods[mod] = state;
        var q = new QueueModel();
        q.Add(new[] { new SongKey("Muzik", "Love", "a") });
        q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Replace(new Cue(changes)), cat, 0);
        return new CueApplier(pen, () => cat).Apply(q, q.Entries[0].EntryId).Refreshable;
    }

    // ------------------------------------------------------------------ acceptance

    [Fact] // [AC-cue-layout-mods-1]
    public void LayoutMod_FogColor_IsVfxCueGroup_AllOptions_OffIsOff()
    {
        mods.WriteLayoutMod();
        var r = Read();
        Assert.Empty(r.Problems);
        var fog = Cat(r).Find("Layout", "V5 Fog Color")!;
        Assert.Equal(CueRole.Vfx, fog.Role);
        Assert.False(fog.Locked);
        Assert.Equal(FogColors, fog.Options.Select(o => o.Name));
        Assert.Equal("Off", fog.OffOption);
        Assert.False(fog.Option("Off")!.HasFiles);
        Assert.All(fog.Options.Skip(1), o => Assert.True(o.HasFiles));
        Assert.True(fog.Option("Red")!.Refreshable);
        foreach (var name in new[] { "v6 Laser Show", "v6 Rainbow Spotlights", "v6 Booth" })
            Assert.Equal(CueRole.Vfx, Cat(r).Find("Layout", name)!.Role);
    }

    [Fact] // [AC-cue-layout-mods-1]
    public void LayoutMod_Controller_VfxTabListsFogColor()
    {
        using var r = new CueRig(setup: AddLayout);
        var queue = new QueueViewModel(_ => { }, _ => { });
        var panel = new CuePanelViewModel(_ => { }, queue);
        queue.SelectOnly(r.Id(0));
        var row = panel.VfxRows(r.Snap).Single(x => x.Group.Name == "V5 Fog Color");
        Assert.Equal("Layout", row.Group.Mod);
        Assert.Contains("Red", row.Group.Options.Select(o => o.Name));
        Assert.Equal(new[] { "Off" }, row.Value);
    }

    [Fact] // [AC-cue-layout-mods-2]
    public void LayoutMod_RoutesNotInCatalog_SettingsRoleList_OrCounts()
    {
        using var r = new CueRig(setup: AddLayout);
        var routes = new HashSet<string>(Read2(r).Groups.Where(g => g.Route).Select(g => g.Name));
        Assert.Equal(12, routes.Count);
        var choice = r.Snap.Cues.Choices.Single(c => c.Directory == "Layout");
        Assert.DoesNotContain(choice.Groups, g => routes.Contains(g.Name));
        var cat = r.Snap.Cues.Catalog;
        Assert.DoesNotContain(cat.VfxGroups.Concat(cat.DanceGroups), g => routes.Contains(g.Name));
        Assert.DoesNotContain(cat.Mod("Layout")!.Groups, g => routes.Contains(g.Name));
        // Counts: the six visible selectors (all VFX), their options with files.
        Assert.Equal(6, choice.CueGroups);
        var read = Read2(r);
        Assert.Equal(6, read.CueGroupCount);
        Assert.Equal(9 + 2 + 3 + 1 + 1 + 2, read.CueOptionCount);
    }

    private static ModReadResult Read2(CueRig r) => ModReader.Read(r.R.Mods.Root, "Layout", CancellationToken.None);

    [Fact] // [AC-cue-layout-mods-3]
    public void LayoutMod_CueFogRed_WritesOnlySelector()
    {
        using var r = new CueRig(setup: AddLayout);
        r.Cue(0, Set("Layout", "V5 Fog Color", "Red"));
        int m = r.Mark();
        r.Play(0);
        var write = Assert.Single(r.CueWrites(m), w => w.Contains("Layout", StringComparison.Ordinal));
        Assert.Equal("SetOptions Layout V5 Fog Color=Red", write);
        Assert.DoesNotContain(r.Since(m), c => c.Contains("route", StringComparison.Ordinal));
        Assert.Equal("Red", r.Sel("Layout", "V5 Fog Color"));
    }

    [Fact] // [AC-cue-layout-mods-4]
    public void LayoutMod_Scan_IsCandidate_AndSuggested()
    {
        mods.WriteLayoutMod();
        // Only file-less selectors and their routes: a candidate because of the credit alone.
        mods.V4("Bare", "bare", IdGroup("Fog", 1, "Single", null, null, IdOption("Off", 11), IdOption("Red", 12), IdOption("Blue", 13)),
                IdGroup("Smoke", 2, "Single", null, null, IdOption("Off", 21), IdOption("On", 22)),
                Route("r1", Setting(12), "vfx/a.avfx"), Route("r2", Setting(13), "vfx/b.avfx"), Route("r3", Setting(22), "vfx/c.avfx"));
        var list = new Dictionary<string, string> { ["Layout"] = "layout", ["Bare"] = "bare" };
        var scan = SongModScanner.Scan(mods.Root, list, null, CancellationToken.None);
        foreach (var dir in list.Keys)
        {
            var read = Assert.Single(scan.Cues, c => c.ModDirectory == dir);
            Assert.True(CueModCatalog.Suggested(read));
        }
        Assert.Equal(2, scan.Cues.Single(c => c.ModDirectory == "Bare").CueGroupCount);
    }

    [Fact] // [AC-cue-layout-mods-5]
    public void LayoutMod_FogChange_Refreshable_UnlessGatedOther()
    {
        var off = On(("V5 Fog Color", new[] { "Off" }));
        mods.WriteLayoutMod();
        Assert.True(Refreshable(Cat(Read()), "Layout", off, Set("Layout", "V5 Fog Color", "Red")));
        // A route with another kind (.mdl), either way.
        mods.WriteLayoutMod("Mdl", extraGroups: Route("mdl", Not(Setting(102)), "chara/x.mdl"));
        Assert.False(Refreshable(Cat(Read("Mdl")), "Mdl", off, Set("Mdl", "V5 Fog Color", "Red")));
        // Named by an Imc group's condition.
        mods.WriteLayoutMod("Imc", extraGroups: $$"""{ "Name": "Imc", "Type": "Imc", "Condition": {{Setting(102)}}, "Options": [ { "Name": "A" } ] }""");
        Assert.False(Refreshable(Cat(Read("Imc")), "Imc", off, Set("Imc", "V5 Fog Color", "Red")));
        // Named by an unreadable condition (salvaged).
        mods.WriteLayoutMod("Odd", extraGroups: Route("odd", Typed("AnySetting", $$""", "Options": [ "{{Id(102)}}" ]"""), "vfx/x.avfx"));
        var odd = Read("Odd");
        Assert.False(Refreshable(Cat(odd), "Odd", off, Set("Odd", "V5 Fog Color", "Red")));
        Assert.True(Refreshable(Cat(odd), "Odd", off, Set("Odd", "V5 Fog Color", "Pink")));   // not named: still refreshable
    }

    [Fact] // [AC-cue-layout-mods-6][EDGE-cue-layout-mods-26]
    public void AndGatedPap_LoneGetsPaths_GateIsVfx_NeverConflictSwitched()
    {
        const string P1 = "chara/human/c0101/animation/a0001/bt_common/emote/one.pap";
        const string P2 = "chara/human/c0101/animation/a0001/bt_common/emote/two.pap";
        var r = V4(IdGroup("Dances", 1, "Single", null, null, IdOption("Off", 10), IdOption("Spin", 11), IdOption("Hop", 12)),
                   IdGroup("Gate", 2, "Single", null, null, IdOption("Off", 20), IdOption("On", 21)),
                   Group("Other", Off(), DanceOption("X1", P1), DanceOption("X2", P2)),
                   Route("spin", And(Setting(11), Setting(21)), P1),
                   Route("hop", Or(Setting(12), And(Setting(11), Setting(21))), P2));
        var cat = Cat(r);
        var dances = cat.Find("M", "Dances")!;
        Assert.Equal(CueRole.Dance, dances.Role);
        Assert.True(dances.Option("Spin")!.HasFiles);
        Assert.Empty(dances.Option("Spin")!.DancePaths);              // And-gated: no conflict paths
        Assert.Equal(new[] { P2.ToLowerInvariant() }, dances.Option("Hop")!.DancePaths);   // alone in an Or branch
        var gate = cat.Find("M", "Gate")!;
        Assert.Equal(CueRole.Vfx, gate.Role);
        Assert.True(gate.Option("On")!.MovesDance);
        Assert.All(gate.Options, o => Assert.Empty(o.DancePaths));
        // A dance overlapping both routes' paths: Dances (Hop has P2) goes Off, the gate never does.
        var init = Initial(cat, ("M", On(("Dances", new[] { "Hop" }), ("Gate", new[] { "On" }), ("Other", new[] { "Off" }))));
        var folded = CueFolding.Fold(new[] { C(Set("M", "Other", "X2")) }, 0, cat, init);
        Assert.Equal(new[] { "Off" }, folded.Get("M", "Dances"));
        Assert.Equal(new[] { "On" }, folded.Get("M", "Gate"));
        var p1 = CueFolding.Fold(new[] { C(Set("M", "Other", "X1")) }, 0, cat, init);
        Assert.Equal(new[] { "On" }, p1.Get("M", "Gate"));
    }

    [Fact]
    public void SelectorsSharingDanceRoutes_AreVfx_AndRestartTheEmote()
    {
        // 6.588: the booth switch refits the dance (.pap), and wing height/depth together pick a .tmb.
        const string Pap = "chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap";
        const string Tmb = "chara/action/emote/dance_male_loop.tmb";
        var r = V4(IdGroup("Dances", 1, "Single", null, null, IdOption("A", 10, $$"""{ {{Q(Pap)}}: "a.pap" }"""), IdOption("B", 11, $$"""{ {{Q(Pap)}}: "b.pap" }""")),
                   IdGroup("Booth", 2, "Single", null, null, IdOption("Off", 20), IdOption("On", 21)),
                   IdGroup("Height", 3, "Single", null, null, IdOption("Low", 30), IdOption("High", 31)),
                   IdGroup("Depth", 4, "Single", null, null, IdOption("Near", 40), IdOption("Far", 41)),
                   IdGroup("Glow", 5, "Single", null, null, IdOption("Off", 50), IdOption("On", 51, """{ "vfx/glow.avfx": "g.avfx" }""")),
                   Route("fit", And(Setting(10), Setting(21)), Pap),
                   Route("booth", Setting(21), "vfx/booth.avfx"),
                   Route("wing 1", And(Setting(30), Setting(41)), Tmb),
                   Route("wing 2", And(Setting(31), Setting(40)), Tmb));
        var cat = Cat(r);
        Assert.Equal(new[] { "Dances" }, cat.DanceGroups.Select(g => g.Name));
        Assert.Equal(new[] { "Booth", "Height", "Depth", "Glow" }, cat.VfxGroups.Select(g => g.Name));
        Assert.Equal(new[] { "Dances" }, DanceIndex.FromRead(r, default).Groups.Select(g => g.Name));

        bool Restarts(string group, string option)
        {
            var pen = new FakePenumbra();
            pen.Mods["M"] = On(("Dances", new[] { "A" }), ("Booth", new[] { "On" }), ("Height", new[] { "Low" }), ("Depth", new[] { "Near" }), ("Glow", new[] { "Off" }));
            var q = new QueueModel();
            q.Add(new[] { new SongKey("Muzik", "Love", "a") });
            q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Replace(new Cue(new[] { Set("M", group, option) })), cat, 0);
            var res = new CueApplier(pen, () => cat).Apply(q, q.Entries[0].EntryId);
            Assert.True(res.Wrote);
            return res.DanceChanged;
        }
        Assert.True(Restarts("Dances", "B"));
        Assert.True(Restarts("Booth", "Off"));
        Assert.True(Restarts("Height", "High"));
        Assert.False(Restarts("Glow", "On"));
    }

    [Fact] // [AC-cue-layout-mods-7]
    public void NonLayoutMods_Unchanged()
    {
        CueModCatalogTests.WritePickles(mods);
        CueModCatalogTests.WriteMixed(mods);
        mods.V3("V3", "v3", Group("Dances", Off(), DanceOption("A")), Group("Fx", Off(), VfxOption("B"), AtchOption("C"), ManipOption("D")));
        foreach (var dir in new[] { "Pickles", "Mixed", "V3" })
        {
            var r = Read(dir);
            Assert.Empty(r.Problems);
            Assert.All(r.Groups, g => Assert.False(g.Route));
            Assert.All(r.Groups.SelectMany(g => g.Options), o =>
            {
                Assert.Equal(FileKinds.None, o.GatedKinds);
                Assert.False(o.GatedManipulations);
            });
        }
        // Spot checks against what these mods read as before.
        var fx = Read("V3").Groups.Single(g => g.Name == "Fx");
        Assert.Equal(new[] { true, true, false, false }, fx.Options.Select(o => o.DanceVfxOnly));
        Assert.Equal(CueRole.Vfx, Cat(Read("V3")).Find("V3", "Fx")!.Role);
    }

    [Fact] // [AC-cue-layout-mods-8][EDGE-cue-layout-mods-16]
    public void RouteWithScd_SelectorLocked_SongStillListed()
    {
        var r = V4(IdGroup("Music", 1, "Single", null, null, IdOption("Off", 10), IdOption("Song", 11)),
                   IdGroup("Fx", 2, "Single", null, null, IdOption("Off", 20), IdOption("On", 21)),
                   RouteWith("Tune", Setting(11), """{ "sound/bpmsolona.scd": "a (00:01:00).scd" }"""),
                   Route("fxr", Setting(21), "vfx/x.avfx"));
        var cat = Cat(r);
        Assert.True(cat.Find("M", "Music")!.Locked);
        Assert.False(ModReadResult.IsCueGroup(Grp(r, "Music")));
        Assert.True(r.HasSongs);
        var lib = new SongLibrary(new[] { r });
        Assert.Contains(lib.Songs, s => s.Key.GroupName == "Tune");
        var available = r.Groups.ToDictionary(g => g.Name, g => (g.Options.Select(o => o.Name).ToArray(), 0));
        Assert.Same(lib, lib.WithLoadedState(_ => available));
    }

    // ------------------------------------------------------------------ edge cases

    [Fact] // [EDGE-cue-layout-mods-1]
    public void Or_UnionOfBranches_Credited_SingleBranchLone()
    {
        const string P = "chara/human/c0101/animation/a0001/bt_common/emote/x.pap";
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                   Route("r", Or(Setting(11), Setting(12)), P));
        Assert.True(Opt(r, "S", "A").HasFiles);
        Assert.True(Opt(r, "S", "B").HasFiles);
        Assert.Equal(new[] { P }, Opt(r, "S", "A").Dances);
        Assert.Equal(new[] { P }, Opt(r, "S", "B").Dances);
    }

    [Fact] // [EDGE-cue-layout-mods-2]
    public void Not_NotCredited_ButGated()
    {
        var r = V4(IdGroup("S", 1, "Multi", null, null, IdOption("c", 10), IdOption("d", 11), IdOption("e", 12), IdOption("White", 13)),
                   Route("r", And(And(Not(And(Not(Setting(10)), Setting(11))), Setting(12)), Setting(13)), "vfx/fog.avfx"));
        foreach (var n in new[] { "e", "White" }) Assert.Equal(FileKinds.Vfx, Opt(r, "S", n).Kinds);
        foreach (var n in new[] { "c", "d" })
        {
            Assert.Equal(FileKinds.None, Opt(r, "S", n).Kinds);
            Assert.False(Opt(r, "S", n).HasFiles);
            Assert.Equal(FileKinds.Vfx, Opt(r, "S", n).GatedKinds);
        }
    }

    [Fact] // [EDGE-cue-layout-mods-3]
    public void UnknownIdRefs_Ignored_NoProblem()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                   Route("r", And(Setting(11), Setting(999)), "vfx/x.avfx"));
        Assert.Empty(r.Problems);
        Assert.True(Opt(r, "S", "A").HasFiles);
    }

    [Fact] // [EDGE-cue-layout-mods-4]
    public void GuidForms_Match_NonGuidOrEmptyUnreadable_OthersSalvaged()
    {
        const string Hex = "0000abcd-0000-4000-8000-0000000000ab";
        string hexOption = $$"""{ "Name": "H", "Id": "{{Hex}}", "Files": {} }""";
        string upper = $$"""{ "Type": "Setting", "Setting": "{{Hex.ToUpperInvariant()}}" }""";
        string braced = $$"""{ "Type": "Setting", "Setting": "{{{Id(12)}}}" }""";
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), hexOption, IdOption("B", 12), IdOption("C", 13), IdOption("D", 14)),
                   Route("u", upper, "vfx/u.avfx"), Route("b", braced, "vfx/b.avfx"),
                   Route("bad", And(Setting(13), """{ "Type": "Setting", "Setting": "nope" }"""), "vfx/c.avfx"),
                   Route("d", Setting(14), "vfx/d.avfx"));
        Assert.True(Opt(r, "S", "H").HasFiles);                          // upper case matches a lower-case hex Id
        Assert.True(Opt(r, "S", "B").HasFiles);                          // braced
        Assert.False(Opt(r, "S", "C").HasFiles);                         // its route is unreadable: no credit
        Assert.Equal(FileKinds.Other, Opt(r, "S", "C").GatedKinds);     // but salvaged
        Assert.Equal(FileKinds.Vfx, Opt(r, "S", "D").GatedKinds);       // targeted: D isn't named, so not gated Other
        Assert.Contains("changes to the options they use", Assert.Single(r.Problems));
        // An empty GUID is unreadable and names nothing: the whole mod.
        mods.V4("Empty", "e", IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                Route("empty", """{ "Type": "Setting", "Setting": "00000000-0000-0000-0000-000000000000" }""", "vfx/d.avfx"));
        var empty = Read("Empty");
        Assert.Contains("every change and song switch", Assert.Single(empty.Problems));
        Assert.Equal(FileKinds.Other, Opt(empty, "S", "A").GatedKinds);
    }

    [Fact] // [EDGE-cue-layout-mods-5]
    public void MalformedConditions_OneSummaryProblem_SalvagedGated_RestCredited()
    {
        var bad = new[]
        {
            $$"""{ "Conditions": [ {{Setting(11)}} ] }""",                       // no Type
            And("42", Setting(11)),                                               // a non-object node
            $$"""{ "Type": "And", "Conditions": {{Setting(11)}} }""",             // Conditions not a list
            $$"""{ "Type": "Not", "Conditions": [ {{Setting(11)}} ] }""",          // Not without Condition
            And(Setting(11), """{ "Type": "Setting", "Setting": 7 }"""),          // non-string Setting
        };
        var groups = new List<string> { IdGroup("Secret Group", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                                        Route("good", Setting(12), "vfx/g.avfx") };
        groups.AddRange(bad.Select((c, i) => Route($"bad{i}", c, "vfx/b.avfx")));
        var r = V4(groups.ToArray());
        var problem = Assert.Single(r.Problems);
        Assert.Contains("(5)", problem);
        Assert.DoesNotContain(mods.Root, problem);
        Assert.DoesNotContain("Secret", problem);
        Assert.True(Opt(r, "Secret Group", "B").HasFiles);
        Assert.Equal(FileKinds.None, Opt(r, "Secret Group", "B").GatedKinds & FileKinds.Other);
        Assert.False(Opt(r, "Secret Group", "A").HasFiles);
        Assert.Equal(FileKinds.Other, Opt(r, "Secret Group", "A").GatedKinds);
        // A Condition that isn't an object names nothing: the whole mod is gated.
        mods.V4("Text", "text", IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                Route("good", Setting(12), "vfx/g.avfx"), RouteWith("nonobject", "\"text\"", """{ "vfx/n.avfx": "n" }"""));
        var text = Read("Text");
        Assert.Contains("every change and song switch", Assert.Single(text.Problems));
        Assert.All(text.Groups.SelectMany(g => g.Options), o => Assert.Equal(FileKinds.Other, o.GatedKinds & FileKinds.Other));
    }

    [Fact] // [EDGE-cue-layout-mods-6]
    public void DeepNotChain_PastCap_UnreadableSalvaged_30Deep_Readable()
    {
        string Deep(int n) => And(Setting(11), NotChain(n, Setting(12)));
        var deep = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("White", 11), IdOption("x", 12)),
                      Route("r", Deep(31), "vfx/x.avfx"));   // the innermost Setting at depth 33
        Assert.False(Opt(deep, "S", "White").HasFiles);
        Assert.Equal(FileKinds.Other, Opt(deep, "S", "White").GatedKinds);
        Assert.Equal(FileKinds.Other, Opt(deep, "S", "x").GatedKinds);
        Assert.Single(deep.Problems);

        mods.V4("Ok", "ok", IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("White", 11), IdOption("x", 12)),
                Route("r", Deep(30), "vfx/x.avfx"));   // at depth 32: the last readable
        var ok = Read("Ok");
        Assert.Empty(ok.Problems);
        Assert.True(Opt(ok, "S", "White").HasFiles);
        Assert.Equal(FileKinds.Vfx, Opt(ok, "S", "x").GatedKinds);

        // Past JSON's own depth limit the file is skipped, as before.
        mods.V4("Json", "json", IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("White", 11)),
                Route("r", NotChain(70, Setting(11)), "vfx/x.avfx"));
        var json = Read("Json");
        Assert.Empty(json.Groups);
        Assert.Single(json.Problems);
    }

    [Fact] // [EDGE-cue-layout-mods-7]
    public void HugeLayoutMod_4000Routes_AllCredited_DancePathsCapped()
    {
        var groups = new List<string>
        {
            IdGroup("Sel", 1, "Single", null, null, Enumerable.Range(0, 10).Select(i => IdOption(i == 0 ? "Off" : $"C{i}", 100 + i)).ToArray()),
            IdGroup("Gate", 2, "Single", null, null, IdOption("Off", 200), IdOption("On", 201)),
            IdGroup("Dance", 3, "Single", null, null, IdOption("Off", 300), IdOption("Many", 301)),
        };
        for (int i = 0; i < 4000; i++)
            groups.Add(Route($"route {i}", And(And(Not(And(Not(Setting(200)), Setting(201))), Setting(201)), Setting(101 + i % 9)), $"vfx/r{i}.avfx"));
        for (int i = 0; i < 330; i++)
            groups.Add(Route($"dance {i}", Setting(301), $"chara/human/c0101/animation/a0001/bt_common/emote/d{i % 300}.pap"));
        var r = V4(groups.ToArray());
        Assert.Empty(r.Problems);
        Assert.Equal(4330, r.Groups.Count(g => g.Route));
        for (int i = 1; i < 10; i++) Assert.True(Opt(r, "Sel", $"C{i}").HasFiles);
        var many = Opt(r, "Dance", "Many");
        Assert.Equal(ModReader.MaxDancePaths, many.Dances.Count);
        Assert.Equal(many.Dances.Count, many.Dances.Distinct().Count());
        Assert.Equal(3, Cat(r).Mod("M")!.Groups.Count);

        // Under the cap: a path credited twice, and one the option already has, are kept once.
        const string Own = "chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap";
        const string P = "chara/human/c0101/animation/a0001/bt_common/emote/p.pap";
        mods.V4("Dup", "dup", IdGroup("D", 1, "Single", null, null, IdOption("Off", 10),
                                      IdOption("X", 11, $$"""{ {{Q(Own)}}: "o.pap" }""")),
                Route("a", Setting(11), P), Route("b", Setting(11), P), Route("c", Setting(11), Own));
        Assert.Equal(new[] { Own, P }, Opt(Read("Dup"), "D", "X").Dances);
    }

    [Fact] // [EDGE-cue-layout-mods-8]
    public void V3_GroupFiles_CrossFileRefs_EitherOrder()
    {
        mods.V3("A", "a", IdGroup("Fog", 1, "Single", null, null, IdOption("Off", 10), IdOption("Red", 11)), Route("r", Setting(11), "vfx/x.avfx"));
        mods.V3("B", "b", Route("r", Setting(11), "vfx/x.avfx"), IdGroup("Fog", 1, "Single", null, null, IdOption("Off", 10), IdOption("Red", 11)));
        foreach (var dir in new[] { "A", "B" })
        {
            var r = Read(dir);
            Assert.True(Opt(r, "Fog", "Red").HasFiles);
            Assert.Equal(CueRole.Vfx, Cat(r).Find(dir, "Fog")!.Role);
            Assert.True(Grp(r, "r").Route);
        }
    }

    [Fact] // [EDGE-cue-layout-mods-9]
    public void OptionLevelCondition_RouteJoins_VisibleGatesOwnKinds()
    {
        const string P = "chara/human/c0101/animation/a0001/bt_common/emote/x.pap";
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                   IdGroup("T", 2, "Single", null, null, IdOption("Off", 20), IdOption("Big", 21, """{ "chara/x.mdl": "x" }""", Setting(12))),
                   RouteWith("r", Setting(11), $$"""{ {{Q(P)}}: "x" }""", optionCondition: Setting(12)));
        Assert.True(Opt(r, "S", "A").HasFiles);          // joined as an And: both are credited, neither alone
        Assert.True(Opt(r, "S", "B").HasFiles);
        Assert.Empty(Opt(r, "S", "A").Dances);
        Assert.Equal(FileKinds.Other, Opt(r, "S", "B").GatedKinds & FileKinds.Other);   // T/Big's own kinds gate B
        Assert.False(Opt(r, "S", "B").DanceVfxOnly);
        Assert.Equal(FileKinds.Other, Opt(r, "T", "Big").Kinds);   // its files stay its own
    }

    [Fact] // [EDGE-cue-layout-mods-10]
    public void HiddenConditionalMultiOrMultiOption_NormalGroup()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                   IdGroup("Two", 2, "Single", "[\"Hide\"]", Setting(11), IdOption("Off", 20), IdOption("X", 21, """{ "vfx/x.avfx": "x" }""")),
                   IdGroup("Multi", 3, "Multi", "[\"Hide\"]", Setting(11), IdOption("Y", 31, """{ "vfx/y.avfx": "y" }""")));
        Assert.False(Grp(r, "Two").Route);
        Assert.False(Grp(r, "Multi").Route);
        Assert.False(Opt(r, "S", "A").HasFiles);
        Assert.Equal(FileKinds.Vfx, Opt(r, "S", "A").GatedKinds);
        Assert.Equal(CueRole.Vfx, Cat(r).Find("M", "Two")!.Role);
    }

    [Fact] // [EDGE-cue-layout-mods-11]
    public void HideWithoutCondition_NullCondition_BadLayout_NotRoute_CaseInsensitiveHide()
    {
        string One(string name, string layout, string? cond) =>
            $$"""{ "Name": "{{name}}", "Type": "Single", "Layout": {{layout}}{{(cond == null ? "" : $", \"Condition\": {cond}")}}, "Options": [ { "Name": "Apply", "Files": { "vfx/x.avfx": "x" } } ] }""";
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                   One("noCond", "[\"Hide\"]", null), One("nullCond", "[\"Hide\"]", "null"),
                   One("str", "\"Hide\"", Setting(11)), One("num", "[1]", Setting(11)), One("lower", "[\"hide\"]", Setting(11)));
        Assert.False(Grp(r, "noCond").Route);
        Assert.False(Grp(r, "nullCond").Route);
        Assert.False(Grp(r, "str").Route);
        Assert.False(Grp(r, "num").Route);
        Assert.True(Grp(r, "lower").Route);
        Assert.True(Opt(r, "S", "A").HasFiles);
    }

    [Fact] // [EDGE-cue-layout-mods-12]
    public void VisibleConditionalGroup_StaysCueGroup_RefsGatedWithUnionOfOptions()
    {
        mods.WriteLayoutMod(extraGroups: IdGroup("Cond", 7, "Single", null, Setting(501), IdOption("Off", 70),
                                                 IdOption("V", 71, """{ "vfx/v.avfx": "v" }"""), IdOption("M", 72, """{ "chara/m.mdl": "m" }""")));
        var r = Read();
        Assert.Equal(CueRole.Vfx, Cat(r).Find("Layout", "v6 Rainbow Spotlights")!.Role);
        Assert.Equal(CueRole.Vfx, Cat(r).Find("Layout", "Cond")!.Role);
        Assert.Equal(FileKinds.Vfx | FileKinds.Other, Opt(r, "V5 Rainbow Adventure", "Custom").GatedKinds);
    }

    [Fact] // [EDGE-cue-layout-mods-13]
    public void DuplicateOptionId_FirstWins()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                   IdGroup("T", 2, "Single", null, null, IdOption("Off", 20), IdOption("A2", 11)),
                   Route("r", Setting(11), "vfx/x.avfx"));
        Assert.True(Opt(r, "S", "A").HasFiles);
        Assert.False(Opt(r, "T", "A2").HasFiles);
    }

    [Fact] // [EDGE-cue-layout-mods-14]
    public void RouteWithoutFiles_CreditsNothing()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)), RouteWith("r", Setting(11), "{}"));
        Assert.False(Opt(r, "S", "A").HasFiles);
        Assert.Equal(FileKinds.None, Opt(r, "S", "A").Kinds);
        Assert.Empty(r.Problems);
    }

    [Fact] // [EDGE-cue-layout-mods-15]
    public void RouteOtherAtchManip_NotDanceVfxOnly_PositiveAndNegative_SongOptionNotSoundOnly()
    {
        var r = V4(IdGroup("S", 1, "Multi", null, null, IdOption("Pos", 11), IdOption("Neg", 12), IdOption("Atch", 13), IdOption("Man", 14)),
                   IdGroup("Songs", 2, "Single", null, null, IdOption("Off", 20), IdOption("Tune", 21, """{ "sound/bpmsolona.scd": "t.scd" }""")),
                   Route("other", And(Setting(11), Not(Setting(12))), "chara/x.mdl"),
                   Route("atch", Setting(13), "chara/xls/attachoffset/c0101.atch"),
                   RouteWith("man", Setting(14), "{}", extra: """, "Manipulations": [ { "Type": "Imc" } ]"""),
                   Route("fx", Setting(21), "vfx/x.avfx"));
        Assert.Equal(FileKinds.Other, Opt(r, "S", "Pos").Kinds);
        Assert.Equal(FileKinds.None, Opt(r, "S", "Neg").Kinds);
        Assert.Equal(FileKinds.Other, Opt(r, "S", "Neg").GatedKinds);
        Assert.Equal(FileKinds.Vfx | FileKinds.Attach, Opt(r, "S", "Atch").Kinds);
        Assert.True(Opt(r, "S", "Man").GatedManipulations);
        Assert.True(Opt(r, "S", "Man").HasFiles);
        foreach (var n in new[] { "Pos", "Neg", "Atch", "Man" }) Assert.False(Opt(r, "S", n).DanceVfxOnly);
        Assert.False(Opt(r, "Songs", "Tune").SoundOnly);
        Assert.True(Opt(r, "Songs", "Off").SoundOnly);
    }

    [Fact] // [EDGE-cue-layout-mods-17]
    public void MultiSelectorOption_Credited_MultiOffCredited()
    {
        var r = V4(IdGroup("Lights", 1, "Multi", null, null, IdOption("Off", 10), IdOption("Blue", 11)),
                   Route("a", Setting(10), "vfx/a.avfx"), Route("b", Setting(11), "vfx/b.avfx"));
        Assert.True(Opt(r, "Lights", "Off").HasFiles);   // a Multi "Off" is a real checkbox
        Assert.True(Opt(r, "Lights", "Blue").HasFiles);
        Assert.Equal(CueRole.Vfx, Cat(r).Find("M", "Lights")!.Role);
    }

    [Fact] // [EDGE-cue-layout-mods-18]
    public void RouteClaimsNameIgnoringCase_BeforeSelectorDropsIt_AfterKeepsIt_NonRouteOrdinalUnchanged()
    {
        var before = V4(Route("v5 fog color", Setting(11), "vfx/x.avfx"),
                        IdGroup("V5 Fog Color", 1, "Single", null, null, IdOption("Off", 10), IdOption("Red", 11)));
        Assert.Null(Cat(before).Find("M", "V5 Fog Color"));
        Assert.True(Opt(before, "V5 Fog Color", "Red").HasFiles);   // credit is by Id all the same
        mods.V4("After", "after", IdGroup("V5 Fog Color", 1, "Single", null, null, IdOption("Off", 10), IdOption("Red", 11)),
                Route("V5 FOG COLOR", Setting(11), "vfx/x.avfx"),
                Group("Twin", Off(), VfxOption("A")), Group("twin", Off(), VfxOption("B")));
        var after = Cat(Read("After"));
        Assert.NotNull(after.Find("After", "V5 Fog Color"));
        Assert.NotNull(after.Find("After", "Twin"));
        Assert.NotNull(after.Find("After", "twin"));
    }

    [Fact] // [EDGE-cue-layout-mods-19]
    public void GateOption_GuessedVfx_OverrideApplies()
    {
        mods.WriteLayoutMod();
        var r = Read();
        Assert.True(Opt(r, "v6 Booth", "Default (On)").HasFiles);
        Assert.Equal(CueRole.Vfx, Cat(r).Find("Layout", "v6 Booth")!.Role);
        var over = Cat(r, new CueRoleData { GroupName = "v6 Booth", Role = CueRole.LeaveAlone }).Find("Layout", "v6 Booth")!;
        Assert.Equal(CueRole.LeaveAlone, over.Role);
        Assert.Equal(CueRole.Vfx, over.Guess);
    }

    [Fact] // [EDGE-cue-layout-mods-20]
    public void DuplicateOptionNames_CreditById_OptionByNameFirst()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("A", 12)),
                   Route("r", Setting(12), "vfx/x.avfx"));
        var g = Grp(r, "S");
        Assert.False(g.Options[1].HasFiles);
        Assert.True(g.Options[2].HasFiles);
        Assert.False(Cat(r).Find("M", "S")!.Option("A")!.HasFiles);   // by name, the first: what Penumbra sets by name
    }

    [Fact] // [EDGE-cue-layout-mods-21]
    public void RouteToRouteRef_NoCreditNoGatingNoProblem()
    {
        string first = """{ "Name": "first", "Type": "Single", "Layout": ["Hide"], "Condition": """ + Setting(11)
                       + $$""", "Options": [ { "Name": "Apply", "Id": "{{Id(90)}}", "Files": { "vfx/a.avfx": "a" } } ] }""";
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                   first, Route("second", And(Setting(90), Setting(12)), "chara/x.mdl"));
        Assert.Empty(r.Problems);
        Assert.Equal(FileKinds.Vfx, Opt(r, "S", "A").Kinds);
        Assert.Equal(FileKinds.Vfx, Opt(r, "S", "A").GatedKinds);   // its own route only; the second never reaches it
        Assert.Equal(FileKinds.Other, Opt(r, "S", "B").Kinds);
    }

    [Fact] // [EDGE-cue-layout-mods-22]
    public void ConditionalCombiningImc_RefsGatedOther_ImcManipulations()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                   $$"""{ "Name": "Comb", "Type": "Combining", "Condition": {{Setting(11)}}, "Options": [ { "Name": "x" } ] }""",
                   $$"""{ "Name": "Imc", "Type": "Imc", "Options": [ { "Name": "y", "Condition": {{Setting(12)}} } ] }""");
        Assert.Empty(r.Problems);
        Assert.DoesNotContain(r.Groups, g => g.Name is "Comb" or "Imc");
        Assert.Equal(FileKinds.Other, Opt(r, "S", "A").GatedKinds);
        Assert.False(Opt(r, "S", "A").GatedManipulations);
        Assert.Equal(FileKinds.Other, Opt(r, "S", "B").GatedKinds);
        Assert.True(Opt(r, "S", "B").GatedManipulations);
    }

    [Fact] // [EDGE-cue-layout-mods-23]
    public void UnreadableRoute_NoCredit_OnlySalvagedGated_OthersStillRefreshable()
    {
        mods.WriteLayoutMod(extraGroups: Route("odd", And(Setting(103), Typed("Weird")), "vfx/x.avfx"));
        var r = Read();
        var problem = Assert.Single(r.Problems);
        Assert.Contains("changes to the options they use will redraw", problem);
        var cat = Cat(r);
        Assert.False(cat.Find("Layout", "V5 Fog Color")!.Option("Pink")!.Refreshable);
        Assert.True(cat.Find("Layout", "V5 Fog Color")!.Option("Red")!.Refreshable);
        Assert.True(cat.Find("Layout", "v6 Laser Show")!.Option("Show A")!.Refreshable);
    }

    [Fact] // [EDGE-cue-layout-mods-24]
    public void TypeNames_TrueFalseValid_AnyAllSettingsAndWrongCaseSalvaged()
    {
        var ok = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                    Route("r", And(Setting(11), Typed("True"), Not(Typed("False"))), "vfx/x.avfx"));
        Assert.Empty(ok.Problems);
        Assert.True(Opt(ok, "S", "A").HasFiles);

        mods.V4("Odd", "odd", IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                IdGroup("T", 2, "Single", null, null, IdOption("Off", 20), IdOption("C", 21)),
                IdGroup("U", 3, "Single", null, null, IdOption("Off", 30), IdOption("D", 31)),
                Route("any", Typed("AnySetting", $$""", "Options": [ "{{Id(11)}}" ]"""), "vfx/a.avfx"),
                Route("all", Typed("AllSettings", $$""", "Group": "{{Id(2)}}" """), "vfx/b.avfx"),
                Route("case", $$"""{ "Type": "setting", "Setting": "{{Id(31)}}" }""", "vfx/c.avfx"));
        var r = Read("Odd");
        Assert.Single(r.Problems);
        Assert.Equal(FileKinds.Other, Opt(r, "S", "A").GatedKinds);
        Assert.Equal(FileKinds.None, Opt(r, "S", "B").GatedKinds);
        Assert.All(Grp(r, "T").Options, o => Assert.Equal(FileKinds.Other, o.GatedKinds));
        Assert.Equal(FileKinds.Other, Opt(r, "U", "D").GatedKinds);
        Assert.All(new[] { "A", "B" }, n => Assert.False(Opt(r, "S", n).HasFiles));
    }

    [Fact] // [EDGE-cue-layout-mods-25]
    public void DjTableShape_SingleOffReferencedPositively_NoCredit_StaysOff_NotOn_DoesNotEnableMod()
    {
        mods.WriteLayoutMod();
        var r = Read();
        Assert.False(Opt(r, "V5 DJ Table", "Off").HasFiles);
        Assert.Equal(FileKinds.Vfx, Opt(r, "V5 DJ Table", "Off").GatedKinds);
        var cat = Cat(r);
        var table = cat.Find("Layout", "V5 DJ Table")!;
        Assert.Equal("Off", table.OffOption);
        Assert.False(table.SelectsFiles(new[] { "Off" }));
        var disabled = Initial(cat, ("Layout", null));
        Assert.False(CueFolding.Fold(new[] { C(Set("Layout", "V5 DJ Table", "Off")) }, 0, cat, disabled).IsEnabled("Layout"));
    }

    [Fact] // [EDGE-cue-layout-mods-27]
    public void SameModWithoutHide_BehavesAsBefore()
    {
        mods.WriteLayoutMod(hide: false);
        var r = Read();
        Assert.All(r.Groups, g => Assert.False(g.Route));
        Assert.All(r.Groups.SelectMany(g => g.Options), o => Assert.Equal(FileKinds.None, o.Kinds & ~FileKinds.Vfx));
        Assert.False(Opt(r, "V5 Fog Color", "Red").HasFiles);
        Assert.False(ModReadResult.IsCueGroup(Grp(r, "V5 Fog Color")));
        var cat = Cat(r);
        Assert.Equal(CueRole.LeaveAlone, cat.Find("Layout", "V5 Fog Color")!.Role);
        Assert.True(cat.Find("Layout", "v6 Fog route Red")!.Locked);
    }

    [Fact] // [EDGE-cue-layout-mods-28]
    public void UnreadableNoGuid_ModWideGated_NotRefreshable_SongSwitchNotSoundOnly_ProblemSaysRedraw()
    {
        var r = V4(IdGroup("Songs", 1, "Single", null, null, IdOption("Off", 10),
                           IdOption("a (00:01:00)", 11, """{ "sound/bpmsolona.scd": "a.scd" }"""), IdOption("b (00:01:00)", 12, """{ "sound/bpmsolona.scd": "b.scd" }""")),
                   IdGroup("Fog", 2, "Single", null, null, IdOption("Off", 20), IdOption("Red", 21)),
                   Route("fog", Setting(21), "vfx/x.avfx"),
                   Route("odd", Typed("Weird"), "vfx/y.avfx"));
        var problem = Assert.Single(r.Problems);
        Assert.Contains("every change and song switch in this mod will redraw", problem);
        Assert.All(r.Groups.SelectMany(g => g.Options), o => Assert.False(o.DanceVfxOnly));
        Assert.False(Cat(r).Find("M", "Fog")!.Option("Red")!.Refreshable);
        var lib = new SongLibrary(new[] { r });
        var pen = new FakePenumbra();
        pen.Mods["M"] = On(("Songs", new[] { "a (00:01:00)" }));
        var sw = new SongSwitcher(pen).Select(lib.Get(new SongKey("M", "Songs", "b (00:01:00)"))!, lib);
        Assert.True(sw.Ok);
        Assert.False(sw.SoundOnly);
    }

    [Fact] // [EDGE-cue-layout-mods-9]
    public void RouteCondition_UnreadableSide_Salvaged_LoneFromOneSide()
    {
        const string P = "chara/human/c0101/animation/a0001/bt_common/emote/x.pap";
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12), IdOption("C", 13)),
                   // the option condition is unreadable: the route credits nothing, both sides' Ids are gated
                   RouteWith("r1", Setting(11), """{ "vfx/a.avfx": "a" }""", optionCondition: Typed("Weird", $$""", "Setting": "{{Id(12)}}" """)),
                   // the group side has no positive term: the option side's Lone set decides the dance paths
                   RouteWith("r2", Not(Setting(10)), $$"""{ {{Q(P)}}: "x" }""", optionCondition: Setting(13)));
        Assert.False(Opt(r, "S", "A").HasFiles);
        Assert.Equal(FileKinds.Other, Opt(r, "S", "A").GatedKinds & FileKinds.Other);
        Assert.Equal(FileKinds.Other, Opt(r, "S", "B").GatedKinds & FileKinds.Other);
        Assert.Equal(new[] { P }, Opt(r, "S", "C").Dances);
    }

    [Fact] // [EDGE-cue-layout-mods-5]
    public void UnreadableOptionLevelCondition_OnVisibleOption_Salvaged()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12)),
                   IdGroup("T", 2, "Single", null, null, IdOption("Off", 20),
                           IdOption("V", 21, """{ "vfx/v.avfx": "v" }""", Typed("AllSettings", $$""", "Options": [ "{{Id(11)}}" ]"""))));
        Assert.Single(r.Problems);
        Assert.Equal(FileKinds.Other, Opt(r, "S", "A").GatedKinds);
        Assert.Equal(FileKinds.None, Opt(r, "S", "B").GatedKinds);
    }

    [Fact] // [EDGE-cue-layout-mods-25]
    public void SingleOff_TrimmedAnyCase_NoCredit()
    {
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption(" off ", 10), IdOption("A", 11)),
                   Route("r", And(Setting(10), Setting(11)), "vfx/x.avfx"));
        Assert.False(Opt(r, "S", " off ").HasFiles);
        Assert.Equal(FileKinds.Vfx, Opt(r, "S", " off ").GatedKinds);
        Assert.True(Opt(r, "S", "A").HasFiles);
        Assert.Equal(" off ", Cat(r).Find("M", "S")!.OffOption);
    }

    [Fact] // [EDGE-cue-layout-mods-26]
    public void OrAsSoleAndTerm_LendsLoneToDancePaths()
    {
        const string P = "chara/human/c0101/animation/a0001/bt_common/emote/x.pap";
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11), IdOption("B", 12), IdOption("C", 13)),
                   Route("r", And(Or(Setting(11), Setting(12)), Not(Setting(13)), Typed("True")), P));
        Assert.Equal(new[] { P }, Opt(r, "S", "A").Dances);
        Assert.Equal(new[] { P }, Opt(r, "S", "B").Dances);
        Assert.Empty(Opt(r, "S", "C").Dances);
        Assert.Equal(FileKinds.Dance, Opt(r, "S", "C").GatedKinds);
    }

    [Fact] // [EDGE-cue-layout-mods-23]
    public void SalvageOverCap_NamesNone_ModWide()
    {
        var ids = string.Join(",", Enumerable.Range(0, 5000).Select(i => Q(Id(10_000 + i))));
        var r = V4(IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                   Route("odd", $$"""{ "Type": "AnySetting", "Options": [ "{{Id(11)}}", {{ids}} ] }""", "vfx/x.avfx"));
        Assert.Contains("every change and song switch", Assert.Single(r.Problems));
        Assert.Equal(FileKinds.Other, Opt(r, "S", "Off").GatedKinds);

        // The same on a route's group condition, joined with a readable option condition: still the whole mod.
        foreach (var (dir, cond) in new[] { ("Cap", $$"""{ "Type": "AnySetting", "Options": [ {{ids}} ] }"""), ("Weird", Typed("Weird")) })
        {
            mods.V4(dir, dir, IdGroup("S", 1, "Single", null, null, IdOption("Off", 10), IdOption("A", 11)),
                    RouteWith("r", cond, """{ "vfx/x.avfx": "x" }""", optionCondition: Setting(11)));
            var m = Read(dir);
            Assert.Contains("every change and song switch", Assert.Single(m.Problems));
            Assert.Equal(FileKinds.Other, Opt(m, "S", "Off").GatedKinds);
        }
    }

    [Fact] // [EDGE-cue-layout-mods-8]
    public void V3_SkippedGroupFile_InConditionalMod_ModWide()
    {
        mods.V3("A", "a", IdGroup("Fog", 1, "Single", null, null, IdOption("Off", 10), IdOption("Red", 11)), Route("r", Setting(11), "vfx/x.avfx"),
                "{ not json");
        var r = Read("A");
        Assert.Contains(r.Problems, p => p.Contains("every change and song switch", StringComparison.Ordinal));
        Assert.False(Opt(r, "Fog", "Red").DanceVfxOnly);
        Assert.True(Opt(r, "Fog", "Red").HasFiles);
        // A mod without conditions: a bad file changes nothing more than before.
        mods.V3("B", "b", Group("Fx", Off(), VfxOption("V")), "{ not json");
        var b = Read("B");
        Assert.True(Opt(b, "Fx", "V").DanceVfxOnly);
        Assert.Single(b.Problems);
        // v4: a group in meta.json that can't be read counts the same.
        var v4 = V4(IdGroup("Fog", 1, "Single", null, null, IdOption("Off", 10), IdOption("Red", 11)), Route("r", Setting(11), "vfx/x.avfx"),
                    $$"""{ "Name": "bad", "Type": "Single", "Layout": ["Hide"], "Condition": {{Setting(11)}}, "Options": { "x": 1 } }""");
        Assert.Contains(v4.Problems, p => p.Contains("every change and song switch", StringComparison.Ordinal));
        Assert.False(Opt(v4, "Fog", "Red").DanceVfxOnly);
    }
}
