using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Tests.Support;

/// <summary>
/// The real 6.586 data in Fixtures/Effects (made by tools/effect-fixtures/make_golden.py from Pickles' public site) and
/// small synthetic metas for the edge cases.
/// </summary>
public static class EffectFixtures
{
    public const string Version = "6.586";
    public const string BackRed = "e6183464-954e-5233-a444-1c7c60a9961a";
    public const string Jar1 = "ed4b1357-ec96-5692-b0ce-6f4c3050b7fd";

    public static string Dir => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Effects");

    public static byte[] Bytes(string name)
    {
        var path = Path.Combine(Dir, name);
        if (!name.EndsWith(".gz", StringComparison.Ordinal)) return File.ReadAllBytes(path);
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }

    private static JsonObject Json(string name) => MetaFormat.Parse(Bytes(name));

    private static readonly Lazy<JsonObject> release = new(() => Json($"release-{Version}-meta.json.gz"));
    private static readonly Lazy<JsonObject> slim = new(() => Json($"slim-{Version}-meta.json.gz"));
    private static readonly Lazy<Catalogue> catalogue = new(() => CatalogueFormat.Parse(Bytes($"catalogue-{Version}.json.gz")));
    private static readonly Lazy<Dictionary<string, string>> releaseFiles = new(() =>
    {
        var m = JsonNode.Parse(Bytes($"release-{Version}-manifest.json.gz"))!;
        return ((JsonArray)m["files"]!).Select(f => (Key: ModPaths.Norm((string)f!["path"]!), Sha: (string)f["sha256"]!))
                                       .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().Sha, StringComparer.Ordinal);
    });
    private static readonly Lazy<Dictionary<string, byte[]>> manifestBytes = new(() =>
    {
        var all = (JsonArray)JsonNode.Parse(Bytes($"manifests-{Version}.json.gz"))!;
        var map = all.ToDictionary(m => (string)m!["optionId"]!, m => Encoding.UTF8.GetBytes(m!.ToJsonString()), StringComparer.OrdinalIgnoreCase);
        map[Jar1] = Bytes($"jar-{Jar1}.json.gz");
        return map;
    });

    public const string Meditate = "af23b091-6e4f-5975-affc-b575d9595021";

    /// <summary>A game effect (Meditate): the live 6.587 catalogue's entry for a game effect (6.58-game-loops), as published.</summary>
    public static CatalogueEffect MeditateEntry() => CatalogueFormat.Parse(Encoding.UTF8.GetBytes("""
        {"schema":1,"kind":"pickles-v6-catalogue","version":"6.586","source":{"identifier":"0ef099cb-c38e-5fca-afa5-7d4e0f584fcf"},
         "effects":[{"optionId":"af23b091-6e4f-5975-affc-b575d9595021","optionName":"Meditate (ab_2kt008c1t)",
           "groupId":"df5f9c5c-e0cb-5840-a31c-65d76a3b8837","groupName":"V5 VFX","optionIndex":15,
           "contentHash":"6460f8b2e743298e4709536e269fd41379cf55fa5db83adf56ba70aea1e628fc","totalSize":0,
           "creator":"Square Enix (game effect)","gamePath":"vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx",
           "package":"packages/6.58-game-loops/af23b091-6e4f-5975-affc-b575d9595021.zip",
           "packageSha256":"79c2488002c66de561a643bf1d6a82997f224b6900d3ca90995433eb4136d009","packageSize":1235}]}
        """)).Find(Meditate)!;

    public static byte[] MeditateManifest()
    {
        using var zip = new System.IO.Compression.ZipArchive(new System.IO.MemoryStream(Bytes($"game-{Meditate}.zip")));
        using var s = zip.GetEntry(Meditate + ".json")!.Open();
        using var ms = new System.IO.MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static EffectManifest MeditateParsed() => EffectManifestFormat.Parse(MeditateManifest(), MeditateEntry());

    /// <summary>A fresh copy each time: tests change them.</summary>
    public static JsonObject Release => (JsonObject)release.Value.DeepClone();

    public static JsonObject ReleaseShared => release.Value;

    public static JsonObject Slim => (JsonObject)slim.Value.DeepClone();

    public static Catalogue Catalogue => catalogue.Value;

    public static IReadOnlyDictionary<string, string> ReleaseFiles => releaseFiles.Value;

    public static IEnumerable<string> ManifestIds => manifestBytes.Value.Keys;

    public static byte[] ManifestBytes(string optionId) => manifestBytes.Value[optionId];

    public static EffectManifest Manifest(string optionId) =>
        EffectManifestFormat.Parse(ManifestBytes(optionId), Catalogue.Find(optionId) ?? throw new KeyNotFoundException(optionId));

    public static IReadOnlyDictionary<string, int> CatalogueIndexes =>
        Catalogue.Effects.ToDictionary(e => e.OptionId, e => e.OptionIndex, StringComparer.OrdinalIgnoreCase);

    public static EffectMergeResult Install(JsonObject local, string optionId) =>
        EffectMerge.Install(local, ReleaseShared, ReleaseFiles, Manifest(optionId), Catalogue.Find(optionId)!, CatalogueIndexes);

    public static EffectRecord Record(string optionId, EffectMergeResult r)
    {
        var e = Catalogue.Find(optionId)!;
        bool releaseEffect = MetaIndexView.HasOption(ReleaseShared, optionId);
        return new EffectRecord(EffectRecord.Done, EffectRecord.Add, e.IsJar ? EffectRecord.KindEvent : EffectRecord.KindEffect, releaseEffect,
                                e.GroupId, Version, releaseEffect ? r.InsertedHelpers : Manifest(optionId).AllHelpers.Select(h => h.Id).ToList(),
                                new Dictionary<string, string>());
    }

    /// <summary>The view make_golden.py hashes: Single defaults as option Ids, groups and options sorted by Id.</summary>
    public static string Hash(JsonObject meta)
    {
        var m = (JsonObject)meta.DeepClone();
        var groups = ((JsonArray)m["Groups"]!).Select(g => (JsonObject)g!.DeepClone()).ToList();
        foreach (var g in groups)
        {
            var opts = ((g["Options"] as JsonArray) ?? []).Select(o => o!.DeepClone()).ToList();
            if ((string?)g["Type"] == "Single" && MetaNormalizer.Long(g["DefaultSettings"]) is long d && d >= 0 && d < opts.Count)
                g["DefaultSettings"] = opts[(int)d]!["Id"]?.DeepClone();
            if (g["Options"] != null)
                g["Options"] = new JsonArray(opts.OrderBy(o => (string?)o!["Id"] ?? "", StringComparer.Ordinal).ToArray());
        }
        m["Groups"] = new JsonArray(groups.OrderBy(g => (string?)g["Id"] ?? "", StringComparer.Ordinal).Select(g => (JsonNode)g).ToArray());
        return PyJson.Sha256(m);
    }
}

public static class MetaIndexView
{
    public static bool HasOption(JsonObject meta, string optionId) =>
        ((JsonArray)meta["Groups"]!).OfType<JsonObject>()
            .SelectMany(g => (g["Options"] as JsonArray ?? []).OfType<JsonObject>())
            .Any(o => string.Equals((string?)o["Id"], optionId, StringComparison.OrdinalIgnoreCase));

    public static JsonObject? Group(JsonObject meta, string id) =>
        ((JsonArray)meta["Groups"]!).OfType<JsonObject>().FirstOrDefault(g => string.Equals((string?)g["Id"], id, StringComparison.OrdinalIgnoreCase));
}
