using PicklesPlayback.ModUpdate.Booth;
using Xunit;
using static PicklesPlayback.Tests.Support.BoothFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Booth;

public class BoothEditsTests
{
    private static BoothEdit Edit(string kind, string name) => BoothEdits.Read(Effect("old", "stock", name), Effect("old", kind, name))!;

    [Theory] // [AC-booth-realign-1]
    [InlineData("animated", Desk)]
    [InlineData("animated", Display)]
    [InlineData("hidden", Display)]
    [InlineData("hidden", Both)]
    public void ScreenEditMovesToNewStock(string kind, string name)
    {
        // exactly what the editor itself makes of the new release's file
        Assert.Equal(Effect("new", kind, name), BoothEdits.Apply(Effect("new", "stock", name), Edit(kind, name)));
    }

    [Fact] // [EDGE-booth-realign-5]
    public void BothLayersMove()
    {
        var edit = Edit("animated", Both);
        Assert.Equal((LaptopAtlas, 1, ScreenAtlas, 2, "Animated"),
                     (edit.Laptop!.AtlasPath, edit.Laptop.Generation, edit.Screen!.AtlasPath, edit.Screen.Generation, edit.LaptopMode));
        Assert.Equal(Effect("new", "animated", Both), BoothEdits.Apply(Effect("new", "stock", Both), edit));
        Assert.Equal([LaptopAtlas, ScreenAtlas], BoothEdits.Atlases(Effect("old", "animated", Both)));
        Assert.Equal(("Hidden", "None"), (Edit("hidden", Both).LaptopMode, Edit("animated", Desk).LaptopMode));
    }

    public static TheoryData<string, Action<AvfxTree>> ExtraChanges => new()
    {
        { "a header value", r => r.SetInt("Ver", 1) },
        { "the booth's own geometry", r => ShiftVertices(ModelOf(r, Particle(r, "wood")), 4, 0.25) },
        { "the screen's place", r => ShiftVertices(ModelOf(r, Particle(r, ScreenAtlas)), 4, 0.25) },
        { "the feed's UVs", r => ShiftVertices(ModelOf(r, Particle(r, LaptopAtlas)), 20, 0.25) },
        { "another particle's texture", r => Particle(r, "wood").Child("TC1")!.Child("TLst")!.Data = [1, 0, 0, 0] },
        { "the screen's colour", r => Particle(r, ScreenAtlas).Child("Col")!.Child("A")!.SetInt("KeyC", 1) },
        { "the screen's texture slot", r => Particle(r, ScreenAtlas).Child("TC1")!.SetInt("bEna", 0) },
        { "the screen's UV kind", r => { var uv = (byte[])Particle(r, ScreenAtlas).Child("UvSt")!.Data!.Clone(); uv[8] = 1; Particle(r, ScreenAtlas).Child("UvSt")!.Data = uv; } },
        { "an emitter item", r => r.Child("Emit")!.Child("ItPr")!.SetInt("bEnb", 0) },
        { "a texture's name", r => r.Child("Tex")!.Data = "vfx/booth/mine.atex\0"u8.ToArray() },
        { "a removed particle", r => r.Children!.Remove(r.Child("Ptcl")!) },
        { "an added texture", r => r.Children!.Insert(r.Children.FindLastIndex(c => c.Name == "Tex") + 1, AvfxTree.Leaf("Tex", "vfx/mine.atex\0"u8.ToArray())) },
        { "an added model", r => r.Children!.Add(AvfxTree.Leaf("Modl", [])) },
        { "a texture count", r => r.SetInt("TxCn", 9) },
        { "a second atlas that nothing plays", r => r.Children!.Insert(r.Children.FindLastIndex(c => c.Name == "Tex") + 1, AvfxTree.Leaf("Tex", "vfx/ppe_v6_atlas/0badf00d_3_screen.atex\0"u8.ToArray())) },
    };

    [Theory] // [AC-booth-realign-4] [EDGE-booth-realign-2]
    [MemberData(nameof(ExtraChanges))]
    public void AnyExtraChangeIsRefused(string what, Action<AvfxTree> change)
    {
        var stock = Effect("old", "stock", Both);
        var edited = Mutate(Effect("old", "animated", Both), change);
        Assert.False(edited.AsSpan().SequenceEqual(Effect("old", "animated", Both)), what);
        Assert.Null(BoothEdits.Read(stock, edited));
    }

    [Fact] // [AC-booth-realign-4]
    public void OnlyAPublishedFileExplainsAnEdit()
    {
        Assert.Null(BoothEdits.Read(Effect("new", "stock", Both), Effect("old", "animated", Both)));   // another release's booth
        Assert.Null(BoothEdits.Read(Effect("old", "stock", Desk), Effect("old", "stock", Desk)));      // nothing to move
        Assert.Null(BoothEdits.Read(Effect("old", "stock", Both), Mutate(Effect("old", "stock", Both), r => ShiftVertices(ModelOf(r, Particle(r, "wood")), 4, 1))));
        // one of two feeds hidden is nothing the editor does when both show the same picture's texture
        byte[] same = Mutate(Effect("old", "stock", Display), r => { foreach (var t in r.All("Tex").Where(t => t.Text().Contains("feed_b"))) t.Data = "vfx/dj_display/feed_a.atex\0"u8.ToArray(); });
        byte[] oneHidden = Mutate(same, r => r.All("Emit").First().Child("ItPr")!.All("bEnb").Last().Data = new byte[4]);
        Assert.Null(BoothEdits.Read(same, oneHidden));
    }

    [Fact] // [EDGE-booth-realign-3]
    public void ShiftedIndexesStillMatch()
    {
        int Index(string release) => AvfxTree.TryParse(Effect(release, "stock", Both))!.All("Tex").ToList().FindIndex(t => t.Text().Contains("custom_screen"));
        Assert.NotEqual(Index("old"), Index("new"));
        var made = AvfxTree.TryParse(BoothEdits.Apply(Effect("new", "stock", Both), Edit("animated", Both))!)!;
        Assert.Equal(ScreenAtlas, made.All("Tex").Last().Text());
        Assert.Equal(made.All("Tex").Count(), made.ReadInt("TxCn"));
        Assert.Equal(made.All("Tex").Count() - 1, Particle(made, ScreenAtlas).Child("TC1")!.ReadInt("TxNo"));
    }

    [Fact] // [EDGE-booth-realign-4]
    public void ChangedScreenParticleIsRefused()
    {
        var edit = Edit("animated", Desk);
        var stock = Effect("new", "stock", Desk);
        byte[]? On(Action<AvfxTree> change) => BoothEdits.Apply(Mutate(stock, change), edit);
        const string screen = "custom_screen";
        Assert.NotNull(On(r => ShiftVertices(ModelOf(r, Particle(r, screen)), 0, 0.25)));   // a moved screen, same UVs
        Assert.Null(On(r => ShiftVertices(ModelOf(r, Particle(r, screen)), 20, 0.25)));     // other UVs
        Assert.Null(On(r => { var uv = (byte[])Particle(r, screen).Child("UvSt")!.Data!.Clone(); uv[^1] ^= 1; Particle(r, screen).Child("UvSt")!.Data = uv; }));
        Assert.Null(On(r => Particle(r, screen).Child("TC1")!.SetInt("bEna", 0)));
        Assert.Null(On(r => Particle(r, "wood").Child("TC1")!.Child("TLst")!.Data = Particle(r, screen).Child("TC1")!.Child("TLst")!.Data));   // two screens
        Assert.Null(On(r => r.All("Tex").First(t => t.Text().Contains(screen)).Data = "vfx/dj_display/other.atex\0"u8.ToArray()));
    }

    [Fact] // [EDGE-booth-realign-7]
    public void ChangedLaptopQuadIsRefused()
    {
        foreach (var kind in new[] { "animated", "hidden" })
        {
            var edit = Edit(kind, Display);
            var stock = Effect("new", "stock", Display);
            Assert.Null(BoothEdits.Apply(Mutate(stock, r => ShiftVertices(ModelOf(r, Particle(r, "feed_a")), 0, 0.002)), edit));   // still a laptop quad, but moved
            Assert.Null(BoothEdits.Apply(Mutate(stock, r => ShiftVertices(ModelOf(r, Particle(r, "feed_a")), 4, 0.25)), edit));    // no laptop quad any more
            Assert.Null(BoothEdits.Apply(Mutate(stock, r => Particle(r, "wood").Child("Data")!.SetInt("MdNo", Particle(r, "feed_a").Child("Data")!.ReadInt("MdNo"))), Edit("animated", Display)));   // shared model
        }
        Assert.Null(BoothEdits.Apply(Effect("new", "stock", Both), Edit("animated", Display)));   // one feed instead of two
    }
}
