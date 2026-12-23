using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

public class ConditionsTests
{
    private static JsonObject S(string id) => new() { ["Type"] = "Setting", ["Setting"] = id };
    private static JsonObject Not(JsonNode c) => new() { ["Type"] = "Not", ["Condition"] = c };
    private static JsonObject And(params JsonNode[] cs) => new() { ["Type"] = "And", ["Conditions"] = new JsonArray(cs) };
    private static JsonObject Or(params JsonNode[] cs) => new() { ["Type"] = "Or", ["Conditions"] = new JsonArray(cs) };
    private static HashSet<string> Set(params string[] ids) => new(ids, System.StringComparer.OrdinalIgnoreCase);

    private const string A = "00000000-0000-0000-0000-00000000000a", B = "00000000-0000-0000-0000-00000000000b",
                         L = "00000000-0000-0000-0000-00000000000c", S30 = "00000000-0000-0000-0000-00000000001e";

    [Fact] // [AC-effect-browser-3]
    public void Prune_PortsPythonCases()
    {
        // Not of an absent Setting is TRUE (test_not_refs_no_ownership_and_prune_true)
        Assert.Null(Conditions.Prune(Not(S(B)), Set(B), out var k1));
        Assert.True(k1);
        // FALSE in And, and Or of only FALSE (test_prune_false_drops_helper_true_removes_condition)
        Assert.Null(Conditions.Prune(And(S(A), S(S30)), Set(A), out var k2));
        Assert.False(k2);
        Assert.Null(Conditions.Prune(Or(S(A)), Set(A), out var k3));
        Assert.False(k3);
        // untouched nodes come back as the same object (test_prune_keeps_untouched_nodes)
        var cond = And(S(S30), Or(S(L)));
        Assert.Same(cond, Conditions.Prune(cond, Set(A), out var k4));
        Assert.Null(k4);
        // the neutral element is dropped (test_only_with_not_excluded_package: And(L, Not(B)) → And(L))
        var p = Conditions.Prune(And(S(L), Not(S(B))), Set(B), out _);
        Assert.Equal(And(S(L)).ToJsonString(), p!.ToJsonString());
        // an empty And stays as it is; a dangling ref is kept
        var empty = And();
        Assert.Same(empty, Conditions.Prune(empty, Set(A), out _));
        var dang = S("deadbeef-0000-0000-0000-000000000000");
        Assert.Same(dang, Conditions.Prune(dang, Set(A), out _));
        // PruneGroup: FALSE drops, TRUE strips the Condition, key order kept
        var g = new JsonObject { ["Name"] = "H", ["Condition"] = And(S(L), Not(S(B))), ["Id"] = "x" };
        Assert.Null(Conditions.PruneGroup(new JsonObject { ["Condition"] = S(A) }, Set(A)));
        Assert.False(Conditions.PruneGroup(new JsonObject { ["Name"] = "n", ["Condition"] = Not(S(A)) }, Set(A))!.ContainsKey("Condition"));
        Assert.Equal("[\"Name\",\"Condition\",\"Id\"]", new JsonArray(Conditions.PruneGroup(g, Set(B))!.Select(kv => (JsonNode)kv.Key).ToArray()).ToJsonString());
        // Refs, GatedAtRoot, Valid
        Assert.Equal(new[] { L, B }, Conditions.Refs(And(S(L), Not(S(B)))));
        Assert.True(Conditions.GatedAtRoot(And(S(A), Or(S(L))), A));
        Assert.False(Conditions.GatedAtRoot(Or(S(A), S(L)), A));
        Assert.False(Conditions.GatedAtRoot(And(And(S(A))), A));
        Assert.False(Conditions.Valid(new JsonObject { ["Type"] = "Xor" }));
        Assert.Throws<UpdateException>(() => Conditions.Prune(new JsonObject { ["Type"] = "Xor" }, Set(A), out _));
    }
}

public class PyJsonTests
{
    [Fact] // [AC-effect-browser-3]
    public void MatchesPythonEscapingAndNumbers()
    {
        // expected strings are what python -c 'json.dumps(x, separators=(",",":"), ensure_ascii=False)' prints
        var node = JsonNode.Parse("{\"b\":1,\"a\":[\"\\u00e9\\\"\\\\\\n\\t\\u0001\\u007f/\",1.0,0.1,1e-5,1.5e16,-0.0,123456789012345678901,2.50,true,null]}");
        Assert.Equal("{\"b\":1,\"a\":[\"é\\\"\\\\\\n\\t\\u0001\u007f/\",1.0,0.1,1e-05,1.5e+16,-0.0,123456789012345678901,2.5,true,null]}",
                     PyJson.Dumps(node));
        Assert.Equal("100.0", PyJson.Repr(100));
        Assert.Equal("0.0001", PyJson.Repr(0.0001));
        Assert.Equal("1e+16", PyJson.Repr(1e16));
        Assert.Equal("1234567890123456.0", PyJson.Repr(1234567890123456));
        Assert.Equal("0.30000000000000004", PyJson.Repr(0.1 + 0.2));
    }

    [Fact]
    public void SortKeys_SortsEveryObjectByCodePoint()
    {
        // python -c 'json.dumps({"b":{"z":1,"a":[{"y":0,"B":0}]},"a":1,"é":2}, separators=(",",":"), sort_keys=True, ensure_ascii=False)'
        var node = JsonNode.Parse("{\"b\":{\"z\":1,\"a\":[{\"y\":0,\"B\":0}]},\"a\":1,\"\u00e9\":2}");
        Assert.Equal("{\"a\":1,\"b\":{\"a\":[{\"B\":0,\"y\":0}],\"z\":1},\"é\":2}", PyJson.Dumps(node, sortKeys: true));
        Assert.Equal("{\"b\":{\"z\":1,\"a\":[{\"y\":0,\"B\":0}]},\"a\":1,\"é\":2}", PyJson.Dumps(node));   // default keeps the order
    }
}

public class EffectManifestTests
{
    [Fact] // [AC-effect-browser-3]
    public void ContentHash_MatchesPublished()
    {
        int n = 0;
        foreach (var id in EffectFixtures.ManifestIds)
        {
            var m = EffectFixtures.Manifest(id);   // Parse checks the hash against the catalogue
            Assert.Equal(EffectFixtures.Catalogue.Find(id)!.ContentHash, m.ContentHash);
            n++;
        }
        Assert.Equal(481, n);
    }

    [Fact]
    public void ChangedManifest_BadManifest()
    {
        var node = JsonNode.Parse(EffectFixtures.ManifestBytes(EffectFixtures.BackRed))!;
        node["option"]!["value"]!["Name"] = "Back 6 - Blue";
        var x = Assert.Throws<UpdateException>(() =>
            EffectManifestFormat.Parse(Encoding.UTF8.GetBytes(node.ToJsonString()), EffectFixtures.Catalogue.Find(EffectFixtures.BackRed)!));
        Assert.Equal(UpdateProblem.BadManifest, x.Problem);
    }

    [Fact] // [EDGE-effect-browser-31]
    public void UnsafeFileSwaps_Rejected()
    {
        var e = EffectFixtures.Catalogue.Find(EffectFixtures.BackRed)!;
        foreach (var bad in new[] { "../../x.avfx", "C:/x.avfx", "vfx/../../x" })
        {
            var node = JsonNode.Parse(EffectFixtures.ManifestBytes(EffectFixtures.BackRed))!;
            node["option"]!["value"]!["FileSwaps"] = new JsonObject { ["vfx/a.avfx"] = bad };
            var x = Assert.Throws<UpdateException>(() => EffectManifestFormat.Parse(Encoding.UTF8.GetBytes(node.ToJsonString()), e));
            Assert.Equal(UpdateProblem.UnsafePath, x.Problem);
        }
    }

    private const string Meditate = "af23b091-6e4f-5975-affc-b575d9595021";

    /// <summary>The live 6.587 catalogue's entry for a game effect (6.58-game-loops), as published.</summary>
    private static CatalogueEffect MeditateEntry() => CatalogueFormat.Parse(Encoding.UTF8.GetBytes("""
        {"schema":1,"kind":"pickles-v6-catalogue","version":"6.586","source":{"identifier":"0ef099cb-c38e-5fca-afa5-7d4e0f584fcf"},
         "effects":[{"optionId":"af23b091-6e4f-5975-affc-b575d9595021","optionName":"Meditate (ab_2kt008c1t)",
           "groupId":"df5f9c5c-e0cb-5840-a31c-65d76a3b8837","groupName":"V5 VFX","optionIndex":15,
           "contentHash":"6460f8b2e743298e4709536e269fd41379cf55fa5db83adf56ba70aea1e628fc","totalSize":0,
           "creator":"Square Enix (game effect)","gamePath":"vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx",
           "package":"packages/6.58-game-loops/af23b091-6e4f-5975-affc-b575d9595021.zip",
           "packageSha256":"79c2488002c66de561a643bf1d6a82997f224b6900d3ca90995433eb4136d009","packageSize":1235}]}
        """)).Find(Meditate)!;

    private static byte[] MeditateManifest()
    {
        using var zip = new System.IO.Compression.ZipArchive(new System.IO.MemoryStream(EffectFixtures.Bytes($"game-{Meditate}.zip")));
        using var s = zip.GetEntry(Meditate + ".json")!.Open();
        using var ms = new System.IO.MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Serves only the published zip: a game effect has no sibling manifest.</summary>
    private sealed class ZipOnlySite(string path, byte[] zip) : IUpdateSource
    {
        public Task<byte[]> Get(string relative, long maxBytes, System.Threading.CancellationToken ct) =>
            relative == path ? Task.FromResult(zip) : throw new UpdateException(UpdateProblem.NotFound);
        public Task Download(string relative, string file, long maxBytes, System.Threading.CancellationToken ct) => throw new System.NotSupportedException();
    }

    [Fact]
    public async Task GameEffect_PublishedPackage_Accepted()
    {
        // every game effect said "The update on the server is damaged": VFX Browser hashes the option alone, keys sorted
        var e = MeditateEntry();
        var m = await EffectPackages.Manifest(new ZipOnlySite(e.Package, EffectFixtures.Bytes($"game-{Meditate}.zip")), e, default);
        Assert.Equal(Meditate, m.OptionId);
        Assert.Equal(e.ContentHash, m.ContentHash);
        Assert.Empty(m.Files);
        Assert.Empty(m.AllHelpers);
        Assert.Equal("vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx", (string?)m.Option["FileSwaps"]!["vfx/alinapickle2.avfx"]);
    }

    [Fact]
    public void GameEffect_ChangedSwap_BadManifest()
    {
        var node = JsonNode.Parse(MeditateManifest())!;
        node["option"]!["value"]!["FileSwaps"]!["vfx/alinapickle2.avfx"] = "vfx/action/ab_2kt008/eff/other.avfx";
        var x = Assert.Throws<UpdateException>(() => EffectManifestFormat.Parse(Encoding.UTF8.GetBytes(node.ToJsonString()), MeditateEntry()));
        Assert.Equal(UpdateProblem.BadManifest, x.Problem);
    }

    [Fact]
    public void GameEffectHash_NotAcceptedForAPackageWithFiles()
    {
        // the option-only hash would skip the files: a package that has any must match the splitter's hash
        var bytes = EffectFixtures.ManifestBytes(EffectFixtures.BackRed);
        var m = EffectFixtures.Manifest(EffectFixtures.BackRed);
        Assert.NotEmpty(m.Files);
        var e = EffectFixtures.Catalogue.Find(EffectFixtures.BackRed)! with { ContentHash = EffectManifestFormat.GameEffectHash(m.Option) };
        var x = Assert.Throws<UpdateException>(() => EffectManifestFormat.Parse(bytes, e));
        Assert.Equal(UpdateProblem.BadManifest, x.Problem);
    }

    [Fact]
    public void Jar1_HasNoAssetRoot_SharedTopFolderUsed()
    {
        var m = EffectFixtures.Manifest(EffectFixtures.Jar1);
        Assert.Equal("nye10", m.AssetRoot);
        Assert.Equal(91, m.Helpers.Count);
    }
}

public class CatalogueFormatTests
{
    private static byte[] Cat(params JsonObject[] effects) => Encoding.UTF8.GetBytes(new JsonObject
    {
        ["schema"] = 1, ["kind"] = "pickles-v6-catalogue", ["version"] = "6.586",
        ["source"] = new JsonObject { ["identifier"] = "0ef099cb-c38e-5fca-afa5-7d4e0f584fcf" },
        ["effects"] = new JsonArray(effects.Select(e => (JsonNode)e.DeepClone()).ToArray()),
    }.ToJsonString());

    private static JsonObject Entry(string id, string group = "11111111-1111-1111-1111-111111111111", string groupName = "v6 Back")
    {
        var sha = new string('a', 64);
        return new JsonObject
        {
            ["optionId"] = id, ["optionName"] = "Back 6 - Red", ["groupId"] = group, ["groupName"] = groupName, ["contentHash"] = sha,
            ["optionIndex"] = 3, ["creator"] = "Pickles", ["package"] = $"packages/6.586/{id}.zip", ["packageSha256"] = sha, ["packageSize"] = 10,
        };
    }

    private const string Id1 = "e6183464-954e-5233-a444-1c7c60a9961a";

    [Fact] // [EDGE-effect-browser-2]
    public void InvalidEntry_UnknownKind_EventWrongGroupId_Skipped_InvalidTopLevelThrows()
    {
        var unknown = Entry("e6183464-954e-5233-a444-1c7c60a99610");
        unknown["kind"] = "wallpaper";
        var wrongEvent = Entry("e6183464-954e-5233-a444-1c7c60a99611");
        wrongEvent["kind"] = "event";
        var badPath = Entry("e6183464-954e-5233-a444-1c7c60a99612");
        badPath["package"] = "../packages/x.zip";
        var tooBig = Entry("e6183464-954e-5233-a444-1c7c60a99613");
        tooBig["packageSize"] = CatalogueFormat.MaxPackageBytes + 1;
        var c = CatalogueFormat.Parse(Cat(Entry(Id1), unknown, wrongEvent, badPath, tooBig, new JsonObject()));
        Assert.Single(c.Effects);
        Assert.Equal(5, c.Skipped);
        Assert.Throws<UpdateException>(() => CatalogueFormat.Parse(Encoding.UTF8.GetBytes("{\"schema\":2}")));
        Assert.Throws<UpdateException>(() => CatalogueFormat.Parse(Encoding.UTF8.GetBytes("nope")));
    }

    [Fact] // [EDGE-effect-browser-3]
    public void StillShapes_StringObjectNull_ClipNull()
    {
        var s = Entry(Id1);
        s["still"] = $"previews/files/{Id1}/0123456789abcdef.still.jpg";
        Assert.NotNull(CatalogueFormat.Parse(Cat(s)).Effects[0].Still);
        s["still"] = new JsonObject { ["path"] = $"previews/files/{Id1}/0123456789abcdef.still.jpg", ["sha256"] = new string('b', 64), ["size"] = 100 };
        Assert.Equal(new string('b', 64), CatalogueFormat.Parse(Cat(s)).Effects[0].Still!.Sha256);
        s["still"] = null;
        s["clip"] = null;
        var e = CatalogueFormat.Parse(Cat(s)).Effects[0];
        Assert.Null(e.Still);
        Assert.Null(e.Clip);
        s["still"] = "https://elsewhere.example/x.jpg";   // only the published shape
        Assert.Null(CatalogueFormat.Parse(Cat(s)).Effects[0].Still);
    }

    [Fact] // [EDGE-effect-browser-37]
    public void DancesGroupDropped()
    {
        var c = CatalogueFormat.Parse(Cat(Entry(Id1), Entry("e6183464-954e-5233-a444-1c7c60a99619", groupName: "V5 Dances")));
        Assert.Single(c.Effects);
        Assert.Equal(0, c.Skipped);
    }

    [Fact]
    public void RealCatalogue_Sections()
    {
        var c = EffectFixtures.Catalogue;
        Assert.Equal("6.586", c.Version);
        Assert.Equal(EffectSection.Event, c.Find(EffectFixtures.Jar1)!.Section);
        Assert.Equal(EffectSection.Pickles, c.Find(EffectFixtures.BackRed)!.Section);
        Assert.Equal(0, c.Skipped);
    }
}
