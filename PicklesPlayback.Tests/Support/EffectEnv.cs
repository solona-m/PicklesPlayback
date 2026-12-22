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
/// The made-up world (<see cref="EffectWorld"/>) installed slim in an <see cref="UpdateEnv"/>, its release published,
/// and each package published on the same fake site as Pickles publishes hers (manifest, zip, catalogue).
/// </summary>
internal sealed class EffectEnv : IDisposable
{
    public EffectWorld World { get; }
    public UpdateEnv Env { get; } = new();
    public Dictionary<string, byte[]> ReleaseFileBytes { get; } = new(StringComparer.Ordinal);
    private readonly List<JsonObject> entries = new();
    public Catalogue Catalogue { get; private set; } = null!;

    public ModUpdater Updater => Env.Updater;

    public EffectEnv(bool framework = false)
    {
        World = new EffectWorld(framework: framework);
        foreach (var key in World.ReleaseFiles.Keys) ReleaseFileBytes[key] = UpdateFixtures.B(key);
        var slimFiles = new Dictionary<string, byte[]> { ["venue/off.avfx"] = ReleaseFileBytes["venue/off.avfx"], ["lights/spots.avfx"] = ReleaseFileBytes["lights/spots.avfx"] };
        Env.Install(World.Slim, slimFiles);
        Env.Publisher.Publish(World.Release, ReleaseFileBytes);
        Env.Check().GetAwaiter().GetResult();   // the updater matches the copy to its release
        Publish(World.Manifest(EffectWorld.Aurora));
        Publish(World.Manifest(EffectWorld.Nebula));
    }

    public static JsonObject ManifestJson(EffectManifest m) => new()
    {
        ["schema"] = 1, ["optionId"] = m.OptionId, ["optionName"] = (string?)m.Option["Name"], ["groupId"] = m.GroupId, ["groupName"] = "Venue",
        ["source"] = new JsonObject { ["modVersion"] = "6.586", ["identifier"] = m.SourceIdentifier },
        ["contentHash"] = m.ContentHash,
        ["option"] = new JsonObject { ["index"] = m.OptionIndex, ["value"] = m.Option.DeepClone() },
        ["helpers"] = Helpers(m.Helpers), ["sharedHelpers"] = Helpers(m.SharedHelpers),
        ["files"] = new JsonArray(m.Files.Select(f => (JsonNode)new JsonObject { ["path"] = f.Path, ["sha256"] = f.Sha256, ["size"] = f.Size }).ToArray()),
        ["assetRoot"] = m.AssetRoot,
    };

    private static JsonArray Helpers(IEnumerable<ManifestHelper> hs) =>
        new(hs.Select(h => (JsonNode)new JsonObject
        {
            ["index"] = h.Index, ["packagedRefs"] = new JsonArray(h.PackagedRefs.Select(r => (JsonNode)r).ToArray()), ["value"] = h.Value.DeepClone(),
        }).ToArray());

    /// <summary>Publishes the package: its manifest, its zip (files from <paramref name="files"/>, else the release's) and a catalogue entry.</summary>
    public void Publish(EffectManifest m, Dictionary<string, byte[]>? files = null, EffectSection section = EffectSection.Pickles, string? kind = null,
                        byte[]? zipOverride = null)
    {
        string pkg = $"packages/6.586/{m.OptionId}";
        Env.Publisher.Files[pkg + ".json"] = Encoding.UTF8.GetBytes(ManifestJson(m).ToJsonString());
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var f in m.Files)
            {
                var data = files != null && files.TryGetValue(f.Path, out var d) ? d
                         : ReleaseFileBytes.TryGetValue(f.Key, out var r) ? r : UpdateFixtures.B(f.Path);
                using var s = zip.CreateEntry(f.Path).Open();
                s.Write(data);
            }
        var zipBytes = zipOverride ?? ms.ToArray();
        Env.Publisher.Files[pkg + ".zip"] = zipBytes;
        entries.RemoveAll(e => (string?)e["optionId"] == m.OptionId);
        var entry = new JsonObject
        {
            ["optionId"] = m.OptionId, ["optionName"] = (string?)m.Option["Name"], ["groupId"] = m.GroupId, ["groupName"] = "Venue",
            ["contentHash"] = m.ContentHash, ["optionIndex"] = m.OptionIndex, ["creator"] = section == EffectSection.Untested ? "Square Enix (game effect)" : "Pickles",
            ["package"] = pkg + ".zip", ["packageSha256"] = UpdateFixtures.Sha(zipBytes), ["packageSize"] = zipBytes.Length,
        };
        if (kind != null) entry["kind"] = kind;
        entries.Add(entry);
        Catalogue = CatalogueFormat.Parse(Encoding.UTF8.GetBytes(new JsonObject
        {
            ["schema"] = 1, ["kind"] = CatalogueFormat.Kind, ["version"] = "6.586",
            ["source"] = new JsonObject { ["identifier"] = UpdateFixtures.Ident },
            ["effects"] = new JsonArray(entries.Select(e => (JsonNode)e.DeepClone()).ToArray()),
        }.ToJsonString()));
    }

    public bool Add(string optionId) =>
        Updater.RequestEffect(new EffectRequest(EffectAction.Add, optionId, Catalogue.Find(optionId)!.OptionName, Catalogue.Find(optionId), Catalogue));

    public bool Remove(string optionId) =>
        Updater.RequestEffect(new EffectRequest(EffectAction.Remove, optionId, optionId, Catalogue.Find(optionId), Catalogue));

    /// <summary>Ticks until the change is no longer in progress (or the ticks run out).</summary>
    public EffectStatus Run(int ticks = 12)
    {
        for (int i = 0; i < ticks && (i == 0 || Updater.Effect.Busy); i++) Env.Run(1);
        return Updater.Effect;
    }

    public JsonObject Meta() => Env.Meta();

    public IReadOnlyDictionary<string, EffectRecord> Records => new EffectStore(Env.State).For(UpdateFixtures.Ident, Env.ModFolder);

    public void Dispose() => Env.Dispose();
}
