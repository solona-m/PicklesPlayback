using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Booth;

namespace PicklesPlayback.Tests.Support;

/// <summary>
/// The booth picture contract files: made by the Playlist Editor's own code from synthetic effects (its
/// devtools/ScdAudioTests/BoothContractTests.cs, which also says how to renew them).
/// </summary>
internal static class BoothFixtures
{
    public const string Desk = "desk", Display = "display", Both = "both";
    public const string LaptopAtlas = "vfx/ppe_v6_atlas/0badf00d_1_laptop.atex", ScreenAtlas = "vfx/ppe_v6_atlas/0badf00d_2_screen.atex";

    public static byte[] File(string name) => System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Booth", name.Replace('/', '\\')));

    /// <summary>release: old or new. kind: stock, animated or hidden.</summary>
    public static byte[] Effect(string release, string kind, string name) => File($"{release}/{kind}/{name}.avfx");

    /// <summary>The file after a change to its chunks.</summary>
    public static byte[] Mutate(byte[] file, Action<AvfxTree> change)
    {
        var tree = AvfxTree.TryParse(file)!;
        change(tree);
        return tree.ToBytes();
    }

    /// <summary>The particle drawing this texture.</summary>
    public static AvfxTree Particle(AvfxTree root, string texture)
    {
        int index = root.All("Tex").Select(t => t.Text()).ToList().FindIndex(t => t.Contains(texture));
        return root.All("Ptcl").First(p => p.Child("TC1")!.Child("TLst")!.Data![0] == index);
    }

    public static AvfxTree ModelOf(AvfxTree root, AvfxTree particle) => root.All("Modl").ElementAt(particle.Child("Data")!.ReadInt("MdNo"));

    /// <summary>Changes one half-precision number of every vertex of a model.</summary>
    public static void ShiftVertices(AvfxTree model, int at, double by)
    {
        var data = (byte[])model.Data!.Clone();
        for (int o = 8 + at; o < 8 + 4 * AvfxParts.VertexBytes; o += AvfxParts.VertexBytes)
            BitConverter.GetBytes((Half)((double)BitConverter.ToHalf(data, o) + by)).CopyTo(data, o);
        model.Data = data;
    }
}

/// <summary>A published DJ mod whose booth files are the contract files, installed with the editor's pictures and records.</summary>
internal static class BoothMod
{
    public const string Desk = "sizing/desk/desk.avfx", Display = "sizing/display/display.avfx", Both = "street/both.avfx", Gear = "sizing/gear/gear.avfx";
    public static readonly string[] Booths = [Desk, Display, Both];

    public static string Name(string path) => Path.GetFileNameWithoutExtension(path);

    /// <summary>One release: old, new, or third (as new, with the screens somewhere else again).</summary>
    public static (JsonObject Meta, Dictionary<string, byte[]> Files) Release(string release)
    {
        var (meta, files) = UpdateFixtures.V1();
        meta["Version"] = release switch { "old" => "6.58", "new" => "6.587", _ => "6.59" };
        meta["Groups"]!.AsArray().Add(UpdateFixtures.Group("Setup", "Single", 0,
            UpdateFixtures.Option("Stage", ("vfx/desk.avfx", Desk), ("vfx/display.avfx", Display), ("vfx/gear.avfx", Gear)),
            UpdateFixtures.Option("Street", ("vfx/desk.avfx", Both))));
        foreach (var b in Booths) files[b] = Stock(release, b);
        files[Gear] = UpdateFixtures.B("gear " + release);
        return (meta, files);
    }

    public static byte[] Stock(string release, string booth)
    {
        if (release != "third") return BoothFixtures.Effect(release, "stock", Name(booth));
        return BoothFixtures.Mutate(BoothFixtures.Effect("new", "stock", Name(booth)), r => BoothFixtures.ShiftVertices(BoothFixtures.ModelOf(r, BoothFixtures.Particle(r, "wood")), 4, 0.25));
    }

    /// <summary>What the editor makes of this release's file with the player's pictures.</summary>
    public static byte[] Animated(string release, string booth) => release != "third" ? BoothFixtures.Effect(release, "animated", Name(booth))
        : BoothEdits.Apply(Stock("third", booth), BoothEdits.Read(Stock("old", booth), Animated("old", booth))!)!;

    /// <summary>The old release with the pictures installed; <paramref name="releases"/> published in that order.</summary>
    public static UpdateEnv Install(string installed = "old", bool records = true, params string[] releases)
    {
        var env = new UpdateEnv();
        env.EditorTextures = Path.Combine(env.Temp, "textures");
        var (meta, files) = Release(installed);
        foreach (var o in UpdateFixtures.Find(meta, "Setup")["Options"]!.AsArray())
        {
            o!["Files"]![BoothFixtures.LaptopAtlas] = "ppe-v6-atlas\\0badf00d_1_laptop.atex";
            o["Files"]![BoothFixtures.ScreenAtlas] = "ppe-v6-atlas\\0badf00d_2_screen.atex";
        }
        foreach (var b in Booths) files[b] = Animated("old", b);
        files["ppe-v6-atlas/0badf00d_1_laptop.atex"] = UpdateFixtures.B("laptop picture");
        files["ppe-v6-atlas/0badf00d_2_screen.atex"] = UpdateFixtures.B("screen picture");
        if (records)
        {
            Directory.CreateDirectory(Path.Combine(Folder(env), "pristine"));
            System.IO.File.WriteAllBytes(State(env), BoothFixtures.File("animated-state.json"));
            foreach (var b in Booths) System.IO.File.WriteAllBytes(Copy(env, Stock("old", b)), Stock("old", b));
        }
        foreach (var r in releases.Length > 0 ? releases : ["old", "new"]) Publish(env, r);
        return env.Install(meta, files);
    }

    public static void Publish(UpdateEnv env, string release)
    {
        var (meta, files) = Release(release);
        env.Publisher.Publish(meta, files);
    }

    public static string Folder(UpdateEnv env) => Path.Combine(env.EditorTextures!, UpdateEnv.Dir, "laptop-feed");
    public static string State(UpdateEnv env) => Path.Combine(Folder(env), "state.json");
    public static string Copy(UpdateEnv env, byte[] stock) => Path.Combine(Folder(env), "pristine", UpdateFixtures.Sha(stock).ToUpperInvariant() + ".avfx");

    public static JsonObject Row(byte[] state, string booth) => JsonNode.Parse(state)!["Files"]!.AsArray().OfType<JsonObject>()
        .Single(r => ModPaths.Norm((string)r["Relative"]!) == booth);
}
