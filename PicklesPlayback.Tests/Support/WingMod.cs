using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Wings;
using static PicklesPlayback.Tests.Support.UpdateFixtures;
using W = PicklesPlayback.Tests.Support.WingFixtures;

namespace PicklesPlayback.Tests.Support;

/// <summary>A made-up pack: its own dances and, as from V6.588, the shared wing timeline by height, depth and scale.</summary>
internal static class WingMod
{
    public const string PublishedGroup = "Dances", MyGroup = "My dances";
    public const string Race = "c0101", OtherRace = "c0201";

    /// <summary>The release: with shared wings and clean dances, or as before with the wings in every dance.</summary>
    public static (JsonObject Meta, Dictionary<string, byte[]> Files) Release(bool shared = true, string? version = null)
    {
        var (meta, files) = V1();
        meta["Version"] = version ?? (shared ? "6.588" : "6.587");
        AddWings(meta, files, shared);
        return (meta, files);
    }

    public static void AddWings(JsonObject meta, Dictionary<string, byte[]> files, bool shared = true)
    {
        var groups = meta["Groups"]!.AsArray();
        var dances = new List<JsonObject>();
        for (int i = 0; i < 3; i++)
        {
            string file = $"dances/{i}/loop.pap";
            files[file] = shared ? W.Clean($"vfx/own{i}.avfx") : W.Old($"vfx/own{i}.avfx");
            dances.Add(Option("Dance " + i, (W.Loop(Race), file)));
        }
        groups.Add(Group(PublishedGroup, "Single", 0, [.. dances]));
        if (shared) foreach (var g in Shared(files)) groups.Add(g);
    }

    private static List<JsonObject> Shared(Dictionary<string, byte[]> files)
    {
        var off = Option("Wings Off");
        off["Id"] = WingSupport.WingsOff;
        files["wings/a.avfx"] = B("wings a");
        var wings = Group("Wings", "Single", 0, off, Option("Wings A", (TmbWings.EffectPath, "wings/a.avfx")));
        wings["Id"] = WingSupport.WingsGroup;
        var groups = new List<JsonObject> { wings };
        var steps = new List<List<string>>();
        for (int s = 0; s < 3; s++)
        {
            var g = Group("Slider " + s, "Single", 0, Option($"Slider {s} low"), Option($"Slider {s} high"));
            g["Id"] = WingSupport.Sliders[s];
            steps.Add(g["Options"]!.AsArray().Select(o => o!["Id"]!.GetValue<string>()).ToList());
            groups.Add(g);
        }
        foreach (var (h, d, c) in from h in steps[0] from d in steps[1] from c in steps[2] select (h, d, c))
        {
            string name = $"fit {groups.Count}", file = $"wings/{groups.Count}.tmb";
            files[file] = B(name);
            var g = Group(name, "Single", 0, Option(name, (WingSupport.SharedTimeline, file)));
            g["Condition"] = And(Not(On(WingSupport.WingsOff)), On(h), On(d), On(c));
            groups.Add(g);
        }
        return groups;
    }

    public static JsonObject On(string id) => new() { ["Type"] = "Setting", ["Setting"] = id };
    public static JsonObject Not(JsonObject c) => new() { ["Type"] = "Not", ["Condition"] = c };
    public static JsonObject And(params JsonObject[] parts) => new() { ["Type"] = "And", ["Conditions"] = new JsonArray([.. parts]) };

    /// <summary>Adds a dance of the player's to the copy: an option in their own group.</summary>
    public static void AddDance(JsonObject meta, Dictionary<string, byte[]> files, string name, params (string Game, string File, byte[] Data)[] content)
    {
        var groups = meta["Groups"]!.AsArray();
        var mine = groups.OfType<JsonObject>().FirstOrDefault(g => g["Name"]!.GetValue<string>() == MyGroup);
        if (mine == null) groups.Add(mine = Group(MyGroup, "Single", 0, Option("None")));
        mine["Options"]!.AsArray().Add(Option(name, content.Select(c => (c.Game, c.File)).ToArray()));
        foreach (var (_, file, data) in content) files[file] = data;
    }

    /// <summary>A copy on the given release, published and checked once, with the player's dances added before that.</summary>
    public static UpdateEnv Install(bool shared = true, Action<JsonObject, Dictionary<string, byte[]>>? add = null, bool pickles = true)
    {
        var env = new UpdateEnv();
        if (pickles) env.BuiltIn[Ident] = UpdateEnv.Link;
        var (meta, files) = Release(shared);
        env.Publisher.Publish(meta, files);
        (meta, files) = Release(shared);
        (add ?? ((m, f) => AddDance(m, f, "Mine", File("mine/loop.pap", W.Old()))))(meta, files);
        return env.Install(meta, files);
    }

    public static (string, string, byte[]) File(string path, byte[] data, string race = Race) => (W.Loop(race), path, data);
}
