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
