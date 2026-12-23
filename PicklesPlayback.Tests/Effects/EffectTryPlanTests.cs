using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>Which files a try serves and which effects it spawns.</summary>
public class EffectTryPlanTests
{
    private const string Jar1 = "ed4b1357-ec96-5692-b0ce-6f4c3050b7fd";

    private static TrySource FromManifest(EffectManifest m) =>
        new(m.OptionId, m.GroupId, m.Option, m.AllHelpers.Select(h => new TryGroup(h.Index, h.Value)).ToList(), rel => "C:/objects/" + ModPaths.Norm(rel));

    // ------------------------------------------------------------------ conditions

    private static JsonNode S(string id) => new JsonObject { ["Type"] = "Setting", ["Setting"] = id };
    private static JsonNode Op(string type, params JsonNode[] c) => new JsonObject { ["Type"] = type, ["Conditions"] = new JsonArray(c) };
    private static JsonNode Not(JsonNode c) => new JsonObject { ["Type"] = "Not", ["Condition"] = c };

    [Fact] // [EDGE-cue-gates-try-effects-44]
    public void Conditions_Evaluate_TruthTable_UnknownOrDeepFalse()
    {
        var sel = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A" };
        Assert.True(Conditions.Evaluate(null, sel));
        Assert.True(Conditions.Evaluate(S("a"), sel));   // any case
        Assert.False(Conditions.Evaluate(S("b"), sel));
        Assert.True(Conditions.Evaluate(Op("Or", S("b"), S("a")), sel));
        Assert.False(Conditions.Evaluate(Op("And", S("b"), S("a")), sel));
        Assert.True(Conditions.Evaluate(Not(S("b")), sel));
        Assert.True(Conditions.Evaluate(new JsonObject { ["Type"] = "True" }, sel));
        Assert.False(Conditions.Evaluate(new JsonObject { ["Type"] = "False" }, sel));
        Assert.False(Conditions.Evaluate(new JsonObject { ["Type"] = "AnySetting" }, sel));
        Assert.False(Conditions.Evaluate(Not(new JsonObject { ["Type"] = "AnySetting" }), sel));   // unreadable is never true
        JsonNode deep = S("a");
        for (int i = 0; i < 40; i++) deep = Op("And", deep);
        Assert.False(Conditions.Evaluate(deep, sel));
    }

    // ------------------------------------------------------------------ real Jar 1

    [Fact] // [AC-cue-gates-try-effects-11][EDGE-cue-gates-try-effects-43]
    public void Plan_RealJar1_DefaultShowWhenMenuAbsent_PlayersShowWhenPresent()
    {
        var m = EffectFixtures.Manifest(Jar1);
        var plain = EffectTryPlan.Build(FromManifest(m), EffectFixtures.Release, null);
        Assert.Equal(new[] { "Midnight Clock - Pre-show" }, plain.Choices);
        Assert.NotEmpty(plain.Spawn);
        Assert.All(plain.Spawn, p => Assert.StartsWith("vfx/pickles", p));
        Assert.All(plain.Serve.Values, v => Assert.StartsWith("C:/objects/", v));
        Assert.Contains(plain.Serve.Keys, k => k.EndsWith(".atex", StringComparison.Ordinal));   // the jar's textures are served
        Assert.Equal(0, plain.Skipped);

        // the jar installed and another show picked in it: that show plays
        var installed = EffectFixtures.Install(EffectFixtures.Release, Jar1).Meta!;
        var menu = MetaIndex.Groups(installed).First(g => MetaIndex.Text(g["Name"]) == "v6 Jar 1 - New Year's");
        string other = MetaIndex.Text(MetaIndex.Options(menu).ElementAt(3)["Name"]);
        var picked = EffectTryPlan.Build(FromManifest(m), installed,
                                         new Dictionary<string, IReadOnlyList<string>> { ["V6 JAR 1 - NEW YEAR'S"] = new[] { other } });
        Assert.Equal(new[] { other }, picked.Choices);
    }

    [Fact] // [EDGE-cue-gates-try-effects-59]
    public void ManifestWithoutAvfx_NothingToSpawn()
    {
        var cat = EffectFixtures.Catalogue;
        var textures = cat.Effects.First(e => e.GroupName == "v6 DJ Textures" && EffectFixtures.ManifestIds.Contains(e.OptionId));
        Assert.Contains(textures.GroupId, CatalogueFormat.TextureOnlyMenuIds);
        var m = EffectFixtures.Manifest(textures.OptionId);
        Assert.DoesNotContain(m.Files, f => f.Key.EndsWith(".avfx", StringComparison.Ordinal));
        Assert.Empty(EffectTryPlan.Build(FromManifest(m), EffectFixtures.Release, null).Spawn);
        // no texture-only menu's manifest holds an .avfx (others without one are caught by the manifest check before the zip)
        foreach (var e in cat.Effects.Where(e => EffectFixtures.ManifestIds.Contains(e.OptionId) && CatalogueFormat.TextureOnlyMenuIds.Contains(e.GroupId)))
            Assert.DoesNotContain(EffectFixtures.Manifest(e.OptionId).Files, f => f.Key.EndsWith(".avfx", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ synthetic

    private static JsonObject Group(string id, string name, int priority, JsonNode? condition, params JsonObject[] options)
    {
        var g = new JsonObject { ["Id"] = id, ["Name"] = name, ["Type"] = "Single", ["Priority"] = priority, ["Options"] = new JsonArray(options) };
        if (condition != null) g["Condition"] = condition;
        return g;
    }

    private static JsonObject Option(string id, string name, JsonObject? files = null, JsonObject? swaps = null, JsonArray? manips = null)
    {
        var o = new JsonObject { ["Id"] = id, ["Name"] = name };
        if (files != null) o["Files"] = files;
        if (swaps != null) o["FileSwaps"] = swaps;
        if (manips != null) o["Manipulations"] = manips;
        return o;
    }

    private const string Fx = "00000000-0000-0000-0000-0000000000f1";
    private const string FxGroup = "00000000-0000-0000-0000-0000000000f0";

    [Fact] // [AC-cue-gates-try-effects-11][EDGE-cue-gates-try-effects-40]
    public void Plan_GameEffect_SpawnsGamePaths_FileSwapsServedOrLeftOut()
    {
        var option = Option(Fx, "Meditate",
            new JsonObject { ["vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx"] = "fx/a.avfx", ["vfx/action/ab_2kt008/texture/a.atex"] = "fx/a.atex" },
            new JsonObject { ["vfx/action/other/eff/b.avfx"] = "vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx", ["vfx/c.avfx"] = "vfx/game/only.avfx" });
        var src = new TrySource(Fx, FxGroup, option, [], rel => "D:/obj/" + rel);
        var map = EffectTryPlan.Build(src, null, null);
        Assert.Equal("D:/obj/fx/a.avfx", map.Serve["vfx/action/other/eff/b.avfx"]);   // a swap to a served file is served
        Assert.False(map.Serve.ContainsKey("vfx/c.avfx"));                            // a swap to a game file is left to the game
        Assert.Equal(new[] { "vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx", "vfx/action/other/eff/b.avfx" }, map.Spawn);
        Assert.Equal(new[] { "vfx/game/only.avfx" }, map.Game);                       // played from the game itself
    }

    [Fact]
    public void Plan_PublishedGameEffect_OnlyASwap_PlaysTheGamesOwnAvfx()
    {
        // as published (6.58-game-loops): no files, one swap from the V5 VFX slot to the game's .avfx
        var m = EffectFixtures.MeditateParsed();
        var map = EffectTryPlan.Build(FromManifest(m), EffectFixtures.Release, null);
        Assert.Empty(map.Serve);
        Assert.Empty(map.Spawn);
        Assert.Equal(new[] { "vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx" }, map.Game);
    }

    [Fact]
    public void Plan_SwapToAGameTexture_NotPlayed()
    {
        var option = Option(Fx, "Tint", null, new JsonObject { ["vfx/a.atex"] = "vfx/game/b.atex" });
        var map = EffectTryPlan.Build(new TrySource(Fx, FxGroup, option, [], rel => "D:/obj/" + rel), null, null);
        Assert.Empty(map.Game);
        Assert.Empty(map.Spawn);
    }

    [Fact] // [EDGE-cue-gates-try-effects-41]
    public void Plan_LocalMissingFile_SkippedCounted()
    {
        var option = Option(Fx, "Smoke", new JsonObject { ["vfx/a.avfx"] = "fx/a.avfx", ["vfx/b.avfx"] = "fx/gone.avfx" });
        var map = EffectTryPlan.Build(new TrySource(Fx, FxGroup, option, [], rel => rel.Contains("gone") ? null : "E:/mod/" + rel), null, null);
        Assert.Equal(1, map.Skipped);
        Assert.Equal(new[] { "vfx/a.avfx" }, map.Spawn);
    }

    [Fact] // [EDGE-cue-gates-try-effects-42]
    public void Plan_NoDjMod_DefaultsOnly()
    {
        const string size = "00000000-0000-0000-0000-0000000000c1", big = "00000000-0000-0000-0000-0000000000c2";
        var sizes = Group("00000000-0000-0000-0000-0000000000c0", "Size", 0, null, Option(size, "100%"), Option(big, "80%"));
        var atSize = Group("00000000-0000-0000-0000-0000000000d0", "route a", 0, Op("And", S(Fx), S(size)),
                           Option("00000000-0000-0000-0000-0000000000d1", "On", new JsonObject { ["vfx/at100.avfx"] = "f/100.avfx" }));
        var atBig = Group("00000000-0000-0000-0000-0000000000e0", "route b", 0, Op("And", S(Fx), S(big)),
                          Option("00000000-0000-0000-0000-0000000000e1", "On", new JsonObject { ["vfx/at80.avfx"] = "f/80.avfx" }));
        var src = new TrySource(Fx, FxGroup, Option(Fx, "Show"), [new(1, sizes), new(2, atSize), new(3, atBig)], rel => "o/" + rel);
        Assert.Equal(new[] { "vfx/at100.avfx" }, EffectTryPlan.Build(src, null, null).Spawn);   // the size menu at its default
        var local = new JsonObject { ["Groups"] = new JsonArray(sizes.DeepClone()) };
        Assert.Equal(new[] { "vfx/at80.avfx" }, EffectTryPlan.Build(src, local, new Dictionary<string, IReadOnlyList<string>> { ["size"] = new[] { "80%" } }).Spawn);
    }

    [Fact] // [EDGE-cue-gates-try-effects-45]
    public void Plan_PathConflict_PriorityThenIndex_ManifestIndexForManifestOnly_KeysNormalised()
    {
        JsonObject Route(string id, int prio, string file) => Group(id, "r" + id[^2..], prio, S(Fx),
            Option(id[..^1] + "9", "On", new JsonObject { ["VFX\\Same.AVFX"] = file }));
        var low = Route("00000000-0000-0000-0000-0000000000a1", 1, "low.avfx");
        var highLater = Route("00000000-0000-0000-0000-0000000000a2", 5, "high.avfx");
        var tieFirst = Route("00000000-0000-0000-0000-0000000000a3", 9, "tie-first.avfx");
        var tieSecond = Route("00000000-0000-0000-0000-0000000000a4", 9, "tie-second.avfx");
        var src = new TrySource(Fx, FxGroup, Option(Fx, "Show"), [new(40, tieSecond), new(7, low), new(30, highLater), new(12, tieFirst)], rel => "o/" + rel);
        var map = EffectTryPlan.Build(src, null, null);
        Assert.Equal("o/tie-first.avfx", map.Serve["vfx/same.avfx"]);   // priority 9 beats 5 and 1; the tie goes to manifest index 12
        Assert.Equal(new[] { "vfx/same.avfx" }, map.Spawn);
    }

    [Fact] // [EDGE-cue-gates-try-effects-46]
    public void Plan_SpawnCap16_ManipulationsCounted()
    {
        var files = new JsonObject();
        for (int i = 0; i < 20; i++) files[$"vfx/e{i:00}.avfx"] = $"f/{i}.avfx";
        var option = Option(Fx, "Many", files, manips: new JsonArray(new JsonObject(), new JsonObject()));
        var map = EffectTryPlan.Build(new TrySource(Fx, FxGroup, option, [], rel => "o/" + rel), null, null);
        Assert.Equal(EffectTryPlan.MaxSpawns, map.Spawn.Count);
        Assert.Equal("vfx/e00.avfx", map.Spawn[0]);
        Assert.Equal(20, map.Serve.Count);
        Assert.Equal(2, map.Manipulations);
    }
}
