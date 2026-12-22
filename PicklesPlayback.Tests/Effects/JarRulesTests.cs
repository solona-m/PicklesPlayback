using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>J1–J6 (EVENT_FRAMEWORK.md, "What Cue-cumber accepts"), each broken on a copy of the real Jar 1.</summary>
public class JarRulesTests
{
    private static EffectManifest Jar => EffectFixtures.Manifest(EffectFixtures.Jar1);

    private static (EffectRefusal, UpdateProblem, string?) Check(EffectManifest m, JsonObject? local = null) =>
        JarRules.Check(local ?? EffectFixtures.Release, EffectFixtures.ReleaseShared, EffectFixtures.ReleaseFiles.Keys.ToList(), m);

    /// <summary>The jar with helper <paramref name="i"/> changed by <paramref name="change"/>.</summary>
    private static EffectManifest WithHelper(EffectManifest m, int i, Func<ManifestHelper, ManifestHelper> change)
    {
        var helpers = m.Helpers.Select(h => h with { Value = (JsonObject)h.Value.DeepClone() }).ToList();
        helpers[i] = change(helpers[i]);
        return m with { Helpers = helpers };
    }

    private static int ContentHelper(EffectManifest m) =>
        m.Helpers.Select((h, i) => (h, i)).First(x => x.h.Value["Options"] is JsonArray a && a.OfType<JsonObject>().Any(o => o["Files"] is JsonObject { Count: > 0 })).i;

    [Fact] // [AC-effect-browser-10]
    public void EachRuleJ1ToJ6_RefusedWithMatchingRefusal()
    {
        Assert.Equal((EffectRefusal.None, UpdateProblem.None, (string?)null), Check(Jar));
        J1_UngatedContentGroup_EventNotGated();
        J2_ImcHelper_Rejected();
        J3_PackageGroupBeforeJarMenu_ChangesBase();
        J4_SharedHelper_CaseOnlyReleaseOrLocalFilesCollision_ReusedId_ChangesBase();
        J5_MissingOrEmptyAssetRoot_PrefixBoundary_jar1x_Rejected_CaseIgnored_PackagedRefs_BadManifest();
        J6_BaseGroupReferencesEventOption_ChangesBase();
    }

    [Fact] // [EDGE-effect-browser-50]
    public void J1_UngatedContentGroup_EventNotGated()
    {
        var m = WithHelper(Jar, ContentHelper(Jar), h => { h.Value.Remove("Condition"); return h; });
        Assert.Equal(EffectRefusal.EventNotGated, Check(m).Item1);
        // gated only below the root (And(And(Setting))) doesn't count
        m = WithHelper(Jar, ContentHelper(Jar), h =>
        {
            h.Value["Condition"] = new JsonObject { ["Type"] = "And", ["Conditions"] = new JsonArray(h.Value["Condition"]!.DeepClone()) };
            return h;
        });
        Assert.Equal(EffectRefusal.EventNotGated, Check(m).Item1);
    }

    [Fact] // [EDGE-effect-browser-52]
    public void J2_ImcHelper_Rejected()
    {
        var m = WithHelper(Jar, 0, h => { h.Value["Type"] = "Imc"; return h; });
        Assert.Equal(UpdateProblem.BadManifest, Check(m).Item2);
    }

    [Fact] // [EDGE-effect-browser-53]
    public void J3_PackageGroupBeforeJarMenu_ChangesBase()
    {
        var m = WithHelper(Jar, 3, h => h with { Index = 10 });
        Assert.Equal((EffectRefusal.ChangesBase, "J3"), (Check(m).Item1, Check(m).Item3));
    }

    [Fact] // [EDGE-effect-browser-55]
    public void J4_SharedHelper_CaseOnlyReleaseOrLocalFilesCollision_ReusedId_ChangesBase()
    {
        var jar = Jar;
        Assert.Equal(EffectRefusal.ChangesBase, Check(jar with { SharedHelpers = [jar.Helpers[0]] }).Item1);
        // a file path the release has, differing only in case
        var releasePath = EffectFixtures.ReleaseFiles.Keys.First().ToUpperInvariant();
        var files = jar.Files.Append(new PackageFile("NYE10/" + releasePath, new string('a', 64), 1)).ToList();
        Assert.Equal(EffectRefusal.None, Check(jar with { Files = files }).Item1);   // under the asset root, not the release path
        // a release that ships one of the jar's paths (its keys are folded to lower case, the jar's path isn't)
        var release = EffectFixtures.ReleaseFiles.Keys.Append(ModPaths.Norm(jar.Files[0].Path)).ToList();
        var upper = jar with { Files = jar.Files.Select((f, i) => i == 0 ? f with { Path = f.Path.ToUpperInvariant() } : f).ToList() };
        Assert.Equal(EffectRefusal.ChangesBase, JarRules.Check(EffectFixtures.Release, EffectFixtures.ReleaseShared, release, upper).Refusal);
        // a path the player's meta already uses in Files
        var local = EffectFixtures.Release;
        var someGroup = ((JsonArray)local["Groups"]!).OfType<JsonObject>().First(g => (string?)g["Name"] == "v6 Event Size");
        ((JsonObject)((JsonArray)someGroup["Options"]!)[0]!)["Files"] = new JsonObject { ["vfx/x.atex"] = jar.Files[0].Path.ToUpperInvariant() };
        Assert.Equal(EffectRefusal.ChangesBase, Check(jar, local).Item1);
        // a group Id the mod already has
        var reused = WithHelper(jar, 0, h => { h.Value["Id"] = (string)someGroup["Id"]!; return h; });
        Assert.Equal(EffectRefusal.ChangesBase, Check(reused).Item1);
    }

    [Fact]
    public void J4_ExistingDiskFileUnderAssetRoot_NotARefusal()
    {
        // JarRules never reads the disk: only release and local Files collisions count (EDGE-66)
        Assert.Equal(EffectRefusal.None, Check(Jar).Item1);
    }

    [Fact] // [EDGE-effect-browser-56]
    public void J5_MissingOrEmptyAssetRoot_PrefixBoundary_jar1x_Rejected_CaseIgnored_PackagedRefs_BadManifest()
    {
        var jar = Jar;
        // no asset root and no shared top folder
        Assert.Equal(UpdateProblem.BadManifest, Check(jar with { AssetRoot = null }).Item2);
        Assert.Equal(UpdateProblem.BadManifest, Check(jar with { AssetRoot = "" }).Item2);
        // whole segments only: nye10x/ isn't under nye10
        var files = jar.Files.Select((f, i) => i == 0 ? f with { Path = "nye10x/a.atex" } : f).ToList();
        Assert.Equal(UpdateProblem.BadManifest, Check(jar with { Files = files }).Item2);
        // case ignored
        Assert.Equal(UpdateProblem.None, Check(jar with { AssetRoot = "NYE10" }).Item2);
        // every group lists the jar among its packagedRefs
        var m = WithHelper(jar, 0, h => h with { PackagedRefs = [] });
        Assert.Equal(UpdateProblem.BadManifest, Check(m).Item2);
        // a Files value outside the root
        m = WithHelper(jar, ContentHelper(jar), h =>
        {
            var o = (JsonObject)((JsonArray)h.Value["Options"]!).OfType<JsonObject>().First(o => o["Files"] is JsonObject { Count: > 0 });
            o["Files"] = new JsonObject { ["vfx/a.atex"] = "elsewhere/a.atex" };
            return h;
        });
        Assert.Equal(UpdateProblem.BadManifest, Check(m).Item2);
        // a Setting that resolves nowhere
        m = WithHelper(jar, ContentHelper(jar), h =>
        {
            h.Value["Condition"] = new JsonObject
            {
                ["Type"] = "And",
                ["Conditions"] = new JsonArray(new JsonObject { ["Type"] = "Setting", ["Setting"] = jar.OptionId },
                                               new JsonObject { ["Type"] = "Setting", ["Setting"] = "deadbeef-0000-0000-0000-000000000000" }),
            };
            return h;
        });
        Assert.Equal(EffectRefusal.NeedsMenus, Check(m).Item1);
    }

    [Fact] // [EDGE-effect-browser-54]
    public void J6_BaseGroupReferencesEventOption_ChangesBase()
    {
        var local = EffectFixtures.Release;
        var g = ((JsonArray)local["Groups"]!).OfType<JsonObject>().First(g => (string?)g["Name"] == "v6 Event Size");
        g["Condition"] = new JsonObject { ["Type"] = "Setting", ["Setting"] = EffectFixtures.Jar1 };
        Assert.Equal((EffectRefusal.ChangesBase, "J6"), (Check(Jar, local).Item1, Check(Jar, local).Item3));
    }

    [Fact] // [EDGE-effect-browser-57]
    public void FrameworkDetectedById_EitherName_SameNameOtherIdIsNot()
    {
        var local = EffectFixtures.Release;
        var menu = MetaIndexView.Group(local, JarRules.JarMenuGroupId)!;
        menu["Name"] = "v6 Event Packages";
        Assert.Equal(EffectRefusal.None, Check(Jar, local).Item1);
        menu["Id"] = "aaec8402-e058-5a26-99e3-000000000000";
        menu["Name"] = "v6 Event Jars";
        Assert.Equal(EffectRefusal.NeedsMenus, Check(Jar, local).Item1);
    }
}
