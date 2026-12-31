using PicklesPlayback.Library;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.TagWriter;

namespace PicklesPlayback.Tests;

/// <summary>The reader of a dance's animation, on made-up and hostile files (docs/design/dances-and-vfx.md, "Standing at a venue's booth").</summary>
public class HavokTagfileTests
{
    [Theory] // [EDGE-venue-dance-place-4]
    [InlineData(3)]
    [InlineData(5)]
    public void ReadsWhatTheFixtureWrote(int version)
    {
        var w = new TagWriter(version)
            .Type("Base", 0, ("id", IntT, null, 0))
            .Type("Part", 0, ("name", Str, null, 0), ("size", Real, null, 0), ("list", Arr | IntT, null, 0), ("unused", IntT, null, 0))
            .Type("Whole", 1, ("parts", Arr | Struct, "Part", 0), ("three", Tup | IntT, null, 3), ("one", Struct, "Base", 0), ("raw", Arr | ByteT, null, 0), ("other", Ref, "Base", 0));
        w.Object(3, true, true, true, true, true, true).Int(-12345678901);
        w.Int(2).Bits(true, true, true, false).Text("a").Text("b").Floats(1.5f, 2.5f).Ints(7).Ints(8, 9);
        w.Int(4).Int(1).Int(2).Int(3);
        w.Bits(true).Int(64);
        w.Int(3).Raw(1, 2, 3);
        w.Int(1);
        byte[] file = w.End();
        var o = Assert.Single(HavokTagfile.Read(file).Objects);
        Assert.Equal(("Whole", -12345678901L, 1L), (o.Class, o.Values["id"], o.Values["other"]));
        var parts = (List<HavokTagfile.Obj>)o.Values["parts"];
        Assert.Equal(["a", "b"], parts.Select(p => p.Values["name"]));
        Assert.Equal([1.5f, 2.5f], parts.Select(p => BitConverter.ToSingle(file, ((HavokTagfile.Block)p.Values["size"]).At)));
        Assert.Equal([8, 9], (List<long>)parts[1].Values["list"]);
        Assert.False(parts[0].Values.ContainsKey("unused"));
        Assert.Equal([1, 2, 3], (List<long>)o.Values["three"]);
        Assert.Equal(64L, ((HavokTagfile.Obj)o.Values["one"]).Values["id"]);
        var raw = (HavokTagfile.Block)o.Values["raw"];
        Assert.Equal(new byte[] { 1, 2, 3 }, file.AsSpan(raw.At, raw.Count).ToArray());
    }

    [Fact] // [EDGE-venue-dance-place-4]
    public void CutShortAnywhere_OnlyWingFormatException()
    {
        foreach (var format in Enum.GetValues<Fmt>())
        {
            byte[] file = HavokFixtures.Make(format);
            HavokTagfile.Read(file);
            for (int n = 0; n < file.Length; n++) Assert.Throws<WingFormatException>(() => HavokTagfile.Read(file.AsSpan(0, n)));
        }
    }

    private static TagWriter Valid() => new TagWriter().Type("Base", 0, ("id", IntT, null, 0)).Object(1, true).Int(5);

    [Theory] // [EDGE-venue-dance-place-4]
    [InlineData("structs without bytes")]
    [InlineData("structs over the limit")]
    [InlineData("structs together")]
    [InlineData("references")]
    [InlineData("numbers")]
    [InlineData("raw bytes")]
    [InlineData("negative count")]
    [InlineData("members through parents")]
    [InlineData("members")]
    [InlineData("types")]
    [InlineData("own parent")]
    [InlineData("later parent")]
    [InlineData("nesting")]
    [InlineData("long string")]
    [InlineData("string number")]
    [InlineData("type number")]
    [InlineData("endless number")]
    [InlineData("unknown class")]
    [InlineData("unknown tag")]
    [InlineData("void member")]
    public void HostileAfterAValidStart_Refused_WithinTheAllocationCeiling(string what)
    {
        var w = Valid();
        w.Type("Empty", 0);
        (string, int, string?, int)[] Many(int n, string prefix) => Enumerable.Range(0, n).Select(i => (prefix + i, IntT, (string?)null, 0)).ToArray();
        switch (what)
        {
            case "structs without bytes": w.Type("T", 0, ("a", Arr | Struct, "Base", 0)).Object(3, true).Int(int.MaxValue).Bits(false); break;
            case "structs over the limit": w.Type("T", 0, ("a", Arr | Struct, "Empty", 0)).Object(3, true).Int(HavokTagfile.MaxItems); break;
            case "structs together":
                w.Type("T", 0, ("a", Arr | Struct, "Empty", 0));
                for (int i = 0; i < 5; i++) w.Object(3, true).Int(HavokTagfile.MaxItems / 4);
                break;
            case "references": w.Type("T", 0, ("a", Arr | Ref, "Base", 0)).Object(3, true).Int(200_000); break;
            case "numbers": w.Type("T", 0, ("a", Arr | IntT, null, 0)).Object(3, true).Int(long.MaxValue >> 2).Int(4); break;
            case "raw bytes": w.Type("T", 0, ("a", Arr | Vec12, null, 0)).Object(3, true).Int(1L << 60); break;
            case "negative count": w.Type("T", 0, ("a", Arr | ByteT, null, 0)).Object(3, true).Int(-1); break;
            case "members through parents":
                w.Type("P0", 0, Many(100, "a")).Type("P1", 3, Many(100, "b")).Type("P2", 4, Many(100, "c"));
                break;
            case "members": w.Type("T", 0, Many(HavokTagfile.MaxMembers + 1, "m")); break;
            case "types": for (int i = 0; i < HavokTagfile.MaxTypes; i++) w.Type("T" + i, 0); break;
            case "own parent": w.Type("T", 3); break;
            case "later parent": w.Type("T", 4).Type("U", 0); break;
            case "nesting":
                w.Type("T", 0, ("a", Struct, "T", 0)).Object(3, true);
                for (int i = 0; i < 1000; i++) w.Bits(true);
                break;
            case "long string": w.Int(2).Int(HavokTagfile.MaxString + 1).Raw(new byte[HavokTagfile.MaxString + 1]).Int(0).Int(0).Int(0); break;
            case "string number": w.Int(2).Int(-999).Int(0).Int(0).Int(0); break;
            case "type number": w.Object(9); break;
            case "endless number": w.Raw(Enumerable.Repeat((byte)0xFE, 40).ToArray()); break;
            case "unknown class": w.Type("T", 0, ("a", Struct, "Nobody", 0)).Object(3, true).Bits(true); break;
            case "unknown tag": w.Int(33); break;
            case "void member": w.Type("T", 0, ("a", 0, null, 0)).Object(3, true); break;
        }
        byte[] file = w.End();
        HavokTagfile.Read(Valid().End());   // the start is fine
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<WingFormatException>(() => HavokTagfile.Read(file));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 << 20);
    }

    [Fact] // [EDGE-venue-dance-place-4]
    public void MostAFileMayHold_StaysWithinTheAllocationCeiling()
    {
        byte[] file = Valid().Type("T", 0, ("a", Arr | Struct, "Base", 0)).Object(2, true).Int(HavokTagfile.MaxItems / 2 - 50).Bits(true).Int(4)
            .Raw(new byte[HavokTagfile.MaxItems / 2 - 50]).End();
        long before = GC.GetAllocatedBytesForCurrentThread();
        try { HavokTagfile.Read(file); } catch (WingFormatException) { }   // its columns are charged too
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 << 20);
    }

    [Fact] // [EDGE-venue-dance-place-4]
    public void NewerVersion_NoClassLayoutAfterTheHeader_Refused()
    {
        byte[] magic = [0x1E, 0x0D, 0xB0, 0xCA, 0xCE, 0xFA, 0x11, 0xD0];
        Assert.Throws<WingFormatException>(() => HavokTagfile.Read([.. magic, 2, 10, 2, 65, .. Enumerable.Repeat((byte)0x15, 200)]));
        Assert.Throws<WingFormatException>(() => HavokTagfile.Read([.. magic, 2, 12]));   // version 6
    }
}
