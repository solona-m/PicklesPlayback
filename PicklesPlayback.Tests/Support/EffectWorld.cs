using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.Support;

/// <summary>
/// A small made-up release split the way Pickles' splitter splits hers: "Venue" holds Off (base only), Aurora and Nebula
/// (packages); H_A is Aurora's own helper, H_AN is shared by both.
/// </summary>
internal sealed class EffectWorld
{
    public static readonly string Aurora = Id("opt:Aurora"), Nebula = Id("opt:Nebula"), Off = Id("opt:Off"), Venue = Id("grp:Venue");
    public static readonly string HA = Id("grp:H_A"), HAN = Id("grp:H_AN");

    public JsonObject Release { get; }
    public JsonObject Slim { get; }
    public Dictionary<string, string> ReleaseFiles { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> Indexes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static JsonObject Setting(string id) => new() { ["Type"] = "Setting", ["Setting"] = id };

    public static JsonObject Or(params JsonNode[] cs) => new() { ["Type"] = "Or", ["Conditions"] = new JsonArray(cs) };

    public static JsonObject Helper(string name, JsonObject condition, string file)
    {
        var g = Group(name, "Single", 0, Option(name + " on", ("vfx/" + name + ".avfx", "helpers/" + name + ".avfx")));
        g["Condition"] = condition;
        g["Layout"] = new JsonArray("Hide");
        return g;
    }

    public static readonly string JarMenu = PicklesPlayback.Effects.JarRules.JarMenuGroupId;

    public EffectWorld(bool implicitDefault = false, bool framework = false)
    {
        var venue = Group("Venue", "Single", 0,
            Option("Off", ("vfx/venue.avfx", "venue/off.avfx")),
            Option("Aurora", ("vfx/venue.avfx", "venue/aurora.avfx")),
            Option("Nebula", ("vfx/venue.avfx", "venue/nebula.avfx")));
        if (implicitDefault) venue.Remove("DefaultSettings");
        Release = Meta("6.586", venue, Group("Lights", "Multi", 0, Option("Spots", ("vfx/spots.avfx", "lights/spots.avfx"))),
                       Helper("H_A", Setting(Aurora), "a"), Helper("H_AN", Or(Setting(Aurora), Setting(Nebula)), "an"));
        if (framework)
        {   // the event framework as Pickles' 6.586 base has it: the jar menu with Off only, after the menus players use
            var jars = Group("v6 Event Jars", "Single", 0, Option("Off"));
            jars["Id"] = JarMenu;
            ((JsonArray)Release["Groups"]!).Insert(2, jars);
        }
        foreach (var f in new[] { "venue/off.avfx", "venue/aurora.avfx", "venue/nebula.avfx", "lights/spots.avfx", "helpers/h_a.avfx", "helpers/h_an.avfx" })
            ReleaseFiles[f] = UpdateFormats.Sha256(B(f));
        Indexes[Aurora] = 1;
        Indexes[Nebula] = 2;
        Slim = (JsonObject)Release.DeepClone();
        var groups = (JsonArray)Slim["Groups"]!;
        var opts = (JsonArray)((JsonObject)groups[0]!)["Options"]!;
        opts.RemoveAt(2);
        opts.RemoveAt(1);
        groups.Remove(Find(Slim, HAN));
        groups.Remove(Find(Slim, HA));
    }

    public JsonObject Find(JsonObject meta, string id) => MetaIndexView.Group(meta, id)!;

    public JsonObject ReleaseGroup(string id) => (JsonObject)Find(Release, id).DeepClone();

    public EffectManifest Manifest(string optionId)
    {
        var venue = Find(Release, Venue);
        var opts = ((JsonArray)venue["Options"]!).OfType<JsonObject>().ToList();
        int index = opts.FindIndex(o => (string?)o["Id"] == optionId);
        var helpers = new List<ManifestHelper>();
        var shared = new List<ManifestHelper> { new(3, [Aurora, Nebula], ReleaseGroup(HAN)) };
        var files = new List<PackageFile> { File(optionId == Aurora ? "venue/aurora.avfx" : "venue/nebula.avfx"), File("helpers/h_an.avfx") };
        if (optionId == Aurora)
        {
            helpers.Add(new ManifestHelper(2, [Aurora], ReleaseGroup(HA)));
            files.Add(File("helpers/h_a.avfx"));
        }
        var option = (JsonObject)opts[index].DeepClone();
        return new EffectManifest(optionId, Venue, Ident, index, option, helpers, shared, files, null,
                                  EffectManifestFormat.ContentHash(option, helpers, shared, files));
    }

    public PackageFile File(string path) => new(path, ReleaseFiles[path], path.Length);

    public static CatalogueEffect Entry(EffectManifest m, EffectSection section = EffectSection.Pickles) =>
        new(m.OptionId, (string?)m.Option["Name"] ?? "", m.GroupId, "Venue", m.OptionIndex, m.ContentHash, 0, "Pickles",
            $"packages/6.586/{m.OptionId}.zip", new string('0', 64), 1, null, null, "", "", null, section);

    public EffectMergeResult Install(JsonObject local, EffectManifest m, EffectSection section = EffectSection.Pickles) =>
        EffectMerge.Install(local, Release, ReleaseFiles, m, Entry(m, section), Indexes);

    public EffectMergeResult Install(JsonObject local, string optionId) => Install(local, Manifest(optionId));

    public EffectRecord Record(EffectManifest m, EffectMergeResult r) =>
        new(EffectRecord.Done, EffectRecord.Add, EffectRecord.KindEffect, MetaIndexView.HasOption(Release, m.OptionId), m.GroupId, "6.586",
            MetaIndexView.HasOption(Release, m.OptionId) ? r.InsertedHelpers : m.AllHelpers.Select(h => h.Id).ToList(),
            new Dictionary<string, string>());

    public JsonObject Must(EffectMergeResult r) => r.Meta ?? throw new InvalidOperationException($"{r.Refusal} {r.Problem} {r.Detail}");

    public static List<string> OptionNames(JsonObject group) =>
        ((JsonArray)group["Options"]!).OfType<JsonObject>().Select(o => (string)o["Name"]!).ToList();

    /// <summary>A jar: an option in the jar menu and its phase menu, gated on it, files under its own folder.</summary>
    public EffectManifest Jar(string name, string root, bool gated = true)
    {
        var option = UpdateFixtures.Option(name);
        var oid = (string)option["Id"]!;
        var phase = Group("v6 " + name, "Single", 1, Option(name + " Off"),
                          Option(name + " Pre-show", ("vfx/" + root + "/show.avfx", root + "/show.avfx")));
        phase["Condition"] = gated ? new JsonObject { ["Type"] = "And", ["Conditions"] = new JsonArray(Setting(oid)) } : null;
        if (!gated) phase.Remove("Condition");
        int after = ((JsonArray)Release["Groups"]!).Count;
        var helpers = new List<ManifestHelper> { new(after, [oid], phase) };
        var files = new List<PackageFile> { new(root + "/show.avfx", UpdateFormats.Sha256(B(root + "/show.avfx")), (root + "/show.avfx").Length) };
        return new EffectManifest(oid, JarMenu, Ident, 1, option, helpers, [], files, root,
                                  EffectManifestFormat.ContentHash(option, helpers, [], files));
    }

    /// <summary>A game effect: an option the release doesn't have, with one helper of its own.</summary>
    public EffectManifest Added(string name, string? helperId = null, string file = "game/x.avfx", JsonObject? condition = null, string? parent = null)
    {
        var option = UpdateFixtures.Option(name);
        option["Files"] = new JsonObject { ["vfx/" + name + ".avfx"] = file };
        var oid = (string)option["Id"]!;
        var h = Helper("G_" + name, condition ?? Setting(oid), "g");
        if (helperId != null) h["Id"] = helperId;
        if (parent != null) h["ParentSetting"] = parent;
        var helpers = new List<ManifestHelper> { new(99, [oid], h) };
        var files = new List<PackageFile> { new(file, new string('c', 64), 3) };
        return new EffectManifest(oid, Venue, Ident, 3, option, helpers, [], files, null, EffectManifestFormat.ContentHash(option, helpers, [], files));
    }
}
