using PicklesPlayback.ModUpdate.Booth;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate.Booth;

public class AvfxTreeTests
{
    private static readonly byte[] Good = BoothFixtures.Effect("old", "animated", BoothFixtures.Both);

    private static byte[] Chunk(string name, byte[] data, int? size = null) =>
        [.. name.PadRight(4, '\0').Reverse().Select(c => (byte)c), .. BitConverter.GetBytes(size ?? data.Length), .. data];

    [Fact] // [EDGE-booth-realign-1]
    public void MalformedInputNeverThrows()
    {
        for (int n = 0; n < Good.Length; n++)
        {
            var cut = Good[..n];
            Assert.Null(AvfxTree.TryParse(cut));
            Assert.Null(BoothEdits.Read(cut, Good));
            Assert.Null(BoothEdits.Read(Good, cut));
        }
        // every size field, and everything that looks like one, broken in turn
        for (int at = 4; at + 4 <= Good.Length; at += 4)
            foreach (int bad in new[] { -1, int.MinValue, int.MaxValue, 3 })
            {
                var broken = (byte[])Good.Clone();
                BitConverter.GetBytes(bad).CopyTo(broken, at);
                _ = BoothEdits.Read(BoothFixtures.Effect("old", "stock", BoothFixtures.Both), broken);
                _ = BoothEdits.Read(broken, Good);
            }
        Assert.Null(AvfxTree.TryParse(new byte[AvfxTree.MaxBytes + 1]));
        Assert.Null(AvfxTree.TryParse(Chunk("AVFX", Enumerable.Repeat(Chunk("Ver", []), AvfxTree.MaxChunks + 1).SelectMany(c => c).ToArray())));
        foreach (var part in new byte[][] { [], [1, 2, 3], Chunk("VDrw", [1, 2, 3, 4], -4), Chunk("VDrw", [1, 2, 3, 4], 64), new byte[36] })
        {
            Assert.Null(AvfxParts.UvBounds(part, 0));
            Assert.False(AvfxParts.IsLaptopQuad(part));
            Assert.False(AvfxParts.OnlyMoved(part, part));
            Assert.False(AvfxParts.OnlyRescaled(part, part));
        }
    }

    [Fact] // [AC-booth-realign-4]
    public void RoundTripsExactlyOrRefuses()
    {
        // odd sizes with padding that isn't zero, an empty leaf, a container too short to expand, bytes after the root
        byte[] body = [.. Chunk("SdNm", [1, 2, 3]), 0xAA, .. Chunk("Ver", []), .. Chunk("Ptcl", [9, 9, 9, 9]), .. Chunk("Ptcl", Chunk("TC1", Chunk("TLst", [7]).Concat(new byte[] { 0xBB, 0xCC, 0xDD }).ToArray()))];
        byte[] file = [.. Chunk("AVFX", body), 5, 6, 7];
        var tree = AvfxTree.TryParse(file);
        Assert.NotNull(tree);
        Assert.Equal(file, tree!.ToBytes());
        Assert.Equal(7, tree.All("Ptcl").Last().Child("TC1")!.ReadInt("TLst"));
        Assert.Null(AvfxTree.TryParse(Chunk("AVFX", [.. body, 1, 2, 3])));   // bytes that belong to no chunk
        foreach (var release in new[] { "old", "new" })
            Assert.Equal(BoothFixtures.Effect(release, "stock", "both"), AvfxTree.TryParse(BoothFixtures.Effect(release, "stock", "both"))!.ToBytes());
    }
}
