using PicklesPlayback.ModUpdate;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

public class BaseMatcherTests
{
    private static Manifest M(int seq, string version, Dictionary<string, byte[]> files) =>
        new(seq, version, Ident, "DJ Test Mod", "", new string('a', 64), 1, files.Select(f => new ManifestFile(f.Key, Sha(f.Value), f.Value.Length)).ToList());

    private static Dictionary<string, (string, string)> Disk(Dictionary<string, byte[]> files) =>
        files.ToDictionary(f => ModPaths.Norm(f.Key), f => (f.Key, Sha(f.Value)));

    [Fact] // [AC-dj-mod-autoupdate-9]
    public void PicksBestMatchingSameVersionBuild()
    {
        var a = V1().Files;
        var b = V1().Files;
        b["venue/nebula.avfx"] = B("nebula b");
        var disk = V1().Files;
        disk["venue/nebula.avfx"] = B("nebula b");
        disk["songs/x.scd"] = B("mine");
        Assert.Equal(2, BaseMatcher.Pick(Disk(disk), "6.45", [M(1, "6.45", a), M(2, "6.45", b), M(3, "6.46", b)])!.Seq);
    }

    [Fact] // [AC-dj-mod-autoupdate-9]
    public void TieGoesToHigherSeq() =>
        Assert.Equal(2, BaseMatcher.Pick(Disk(V1().Files), "6.45", [M(1, "6.45", V1().Files), M(2, "6.45", V1().Files)])!.Seq);

    [Fact] // [AC-dj-mod-autoupdate-9] [EDGE-dj-mod-autoupdate-27]
    public void NoMatchMeansNoUpdate()
    {
        var disk = V1().Files.ToDictionary(f => f.Key, f => B("other " + f.Key));
        Assert.Null(BaseMatcher.Pick(Disk(disk), "5.0", [M(1, "6.45", V1().Files)]));
    }
}
