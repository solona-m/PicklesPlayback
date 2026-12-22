using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>The C# merge against Pickles' own assemble() on the real 6.586 data (golden.json, from make_golden.py).</summary>
public class EffectMergeGoldenTests
{
    private static JsonObject Golden => (JsonObject)JsonNode.Parse(EffectFixtures.Bytes("golden.json"))!;

    private static IEnumerable<(string[] Ids, string[] Chain, string Sha)> Selections() =>
        ((JsonArray)Golden["selections"]!).Select(s => (((JsonArray)s!["ids"]!).Select(x => (string)x!).ToArray(),
                                                         ((JsonArray)s["chainOrder"]!).Select(x => (string)x!).ToArray(), (string)s["sha"]!));

    private static (JsonObject Meta, Dictionary<string, EffectRecord> Records) Chain(IEnumerable<string> ids)
    {
        var meta = EffectFixtures.Slim;
        var records = new Dictionary<string, EffectRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            var r = EffectFixtures.Install(meta, id);
            Assert.True(r.Ok, $"{id}: {r.Refusal} {r.Problem} {r.Detail}");
            meta = r.Meta!;
            records[id] = EffectFixtures.Record(id, r);
        }
        return (meta, records);
    }

    [Fact] // [AC-effect-browser-3]
    public void Fast_BackRed_NoHelpers()
    {
        var sel = Selections().First(s => s.Ids.SequenceEqual([EffectFixtures.BackRed]));
        var (meta, records) = Chain(sel.Ids);
        Assert.Empty(records[EffectFixtures.BackRed].Helpers);
        Assert.Equal(sel.Sha, EffectFixtures.Hash(meta));
    }

    [Fact]
    public void Hash_MatchesPythonOnTheInputs()
    {
        Assert.Equal((string)Golden["fullSha"]!, EffectFixtures.Hash(EffectFixtures.Release));
    }

    [Fact, Trait("Speed", "Slow")] // [AC-effect-browser-3]
    public void Batch_MatchesPythonAssemble()
    {
        foreach (var s in Selections())
            Assert.Equal(s.Sha, EffectFixtures.Hash(Chain(s.Ids).Meta));
    }

    [Fact, Trait("Speed", "Slow")] // [AC-effect-browser-3]
    public void Chained_MatchesBatchMenus()
    {
        foreach (var s in Selections())
            Assert.Equal(s.Sha, EffectFixtures.Hash(Chain(s.Chain).Meta));
    }

    [Fact, Trait("Speed", "Slow")] // [AC-effect-browser-4]
    public void Uninstall_IsInverse()
    {
        string slim = EffectFixtures.Hash(EffectFixtures.Slim);
        var rnd = new Random(6586);
        foreach (var s in Selections())
        {
            var (meta, records) = Chain(s.Chain);
            var order = s.Ids.OrderBy(_ => rnd.Next()).ToList();
            // take half out: what is left matches Pickles' build of the rest
            var keep = order.Skip(order.Count / 2).OrderBy(x => x, StringComparer.Ordinal).ToList();
            foreach (var id in order.Take(order.Count / 2))
            {
                var r = EffectMerge.Uninstall(meta, EffectFixtures.ReleaseShared, id, records[id]);
                Assert.True(r.Ok, $"{id}: {r.Refusal}");
                meta = r.Meta!;
            }
            Assert.Equal(EffectFixtures.Hash(Chain(keep).Meta), EffectFixtures.Hash(meta));
            foreach (var id in keep)
                meta = EffectMerge.Uninstall(meta, EffectFixtures.ReleaseShared, id, records[id]).Meta!;
            Assert.Equal(slim, EffectFixtures.Hash(meta));
        }
    }

    [Fact] // [AC-effect-browser-13]
    public void RealJar1_HelpersAllGatedAtRoot()
    {
        var m = EffectFixtures.Manifest(EffectFixtures.Jar1);
        foreach (var h in m.Helpers.Where(h => h.Value["Options"] is JsonArray a && a.OfType<JsonObject>().Any(o => o["Files"] is JsonObject { Count: > 0 })))
            Assert.True(Conditions.GatedAtRoot(h.Value["Condition"], m.OptionId), (string?)h.Value["Name"]);
        // never on after download: the jar menu's default stays Off
        var r = EffectFixtures.Install(EffectFixtures.Release, EffectFixtures.Jar1);
        Assert.True(r.Ok, $"{r.Refusal} {r.Problem} {r.Detail}");
        var menu = MetaIndexView.Group(r.Meta!, JarRules.JarMenuGroupId)!;
        Assert.Equal("Off", (string?)((JsonArray)menu["Options"]!)[(int)MetaNormalizer.Long(menu["DefaultSettings"])!]!["Name"]);
    }

    [Fact] // [AC-effect-browser-9] [EDGE-effect-browser-44]
    public void RealJar1_OnFullAndSlim_InstallThenUninstall_Identical()
    {
        foreach (var start in new[] { EffectFixtures.Release, EffectFixtures.Slim })
        {
            var before = MetaNormalizer.Canon(start);
            var r = EffectFixtures.Install(start, EffectFixtures.Jar1);
            Assert.True(r.Ok, $"{r.Refusal} {r.Problem} {r.Detail}");
            Assert.Equal(((JsonArray)start["Groups"]!).Count + 91, ((JsonArray)r.Meta!["Groups"]!).Count);
            var u = EffectMerge.Uninstall(r.Meta!, EffectFixtures.ReleaseShared, EffectFixtures.Jar1, EffectFixtures.Record(EffectFixtures.Jar1, r));
            Assert.Equal(before, MetaNormalizer.Canon(u.Meta!));
        }
    }

    [Fact] // [EDGE-effect-browser-42]
    public void RealJar1_WithoutFramework_NeedsMenus()
    {
        var meta = EffectFixtures.Release;
        var groups = (JsonArray)meta["Groups"]!;
        groups.Remove(MetaIndexView.Group(meta, JarRules.JarMenuGroupId));
        var r = EffectFixtures.Install(meta, EffectFixtures.Jar1);
        Assert.Equal(EffectRefusal.NeedsMenus, r.Refusal);
    }
}
