using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

/// <summary>packs/n/index.json: anything off and the whole index is refused.</summary>
public class PackFormatTests
{
    private readonly FakePublisher pub = new();

    public PackFormatTests()
    {
        var (m, f) = V1();
        pub.Publish(m, f);
        for (int i = 0; i < 10; i++) f[$"wings/{i}.avfx"] = B("wing " + i);
        f["wings/same a.avfx"] = f["wings/same b.avfx"] = B("same");
        m["Version"] = "6.46";
        pub.Publish(m, f);
        pub.PublishPacks(2, 1, p => p is "wings/1.avfx" or "wings/2.avfx" or "wings/5.avfx", p => p is "wings/7.avfx" or "wings/8.avfx");
    }

    private IReadOnlyList<UpdatePack> Parse() =>
        UpdateFormats.ParsePacks(pub.Files["packs/2/index.json"], UpdateFormats.ParseChannel(pub.Files["channel.json"]), pub.Release(2));

    private void Refused(Action<JsonObject> edit)
    {
        Parse();   // good before the edit
        var index = pub.Index(2);
        edit(index);
        pub.WriteIndex(2, index);
        Assert.Equal(UpdateProblem.BadManifest, Assert.Throws<UpdateException>(Parse).Problem);
    }

    private int At(string path) => pub.Release(2).Files.ToList().FindIndex(f => f.Path == path);

    [Fact] // [AC-update-packs-1]
    public void ParsesRangesInManifestOrder()
    {
        Assert.Equal(2, pub.Index(2)["packs"]![0]!["ranges"]!.AsArray().Count);   // 1-2 and 5: disjoint
        var packs = Parse();
        Assert.Equal(["wings/1.avfx", "wings/2.avfx", "wings/5.avfx"], packs[0].Files.Select(f => f.Path));
        Assert.Equal(["wings/7.avfx", "wings/8.avfx"], packs[1].Files.Select(f => f.Path));
        Assert.Equal(12, packs[1].RawSize);
    }

    [Theory] // [EDGE-update-packs-2]
    [InlineData("schema", "2")]
    [InlineData("kind", "\"other\"")]
    [InlineData("codec", "\"zip\"")]
    [InlineData("identifier", "\"11111111-1111-4a5b-8c7d-123456789abc\"")]
    [InlineData("seq", "1")]
    [InlineData("version", "\"6.45\"")]
    [InlineData("manifestSha256", "\"0000000000000000000000000000000000000000000000000000000000000000\"")]
    [InlineData("fromManifestSha256", "\"0000000000000000000000000000000000000000000000000000000000000000\"")]
    [InlineData("fromSeq", "0")]    // not in the channel
    [InlineData("packs", "{}")]
    [InlineData("packs", "[1]")]
    public void WrongHeaderRefused(string field, string json) => Refused(i => i[field] = JsonNode.Parse(json));

    [Fact] // [EDGE-update-packs-2]
    public void FromReleaseNotOlderRefused() => Refused(i =>
    {
        i["fromSeq"] = 2;
        i["fromManifestSha256"] = i["manifestSha256"]!.DeepClone();   // right for release 2: only the order is wrong
    });

    [Fact] // [EDGE-update-packs-2]
    public void TooLargeOrNotJsonRefused()
    {
        foreach (var bytes in new[] { B("not json"), B(pub.Index(2).ToJsonString() + new string(' ', UpdateFormats.MaxPackIndexBytes)) })
        {
            pub.Files["packs/2/index.json"] = bytes;
            Assert.Equal(UpdateProblem.BadManifest, Assert.Throws<UpdateException>(Parse).Problem);
        }
    }

    [Theory] // [EDGE-update-packs-3]
    [InlineData("[]")]
    [InlineData("7")]
    [InlineData("[[]]")]
    [InlineData("[[1]]")]
    [InlineData("[[-1,2]]")]
    [InlineData("[[1,0]]")]
    [InlineData("[[1,-1]]")]
    [InlineData("[[0,1000]]")]
    [InlineData("[[1000,1]]")]
    [InlineData("[[1,2147483647]]")]
    [InlineData("[[2147483647,2147483647]]")]
    [InlineData("[[1,4294967297]]")]
    [InlineData("[[1.5,1]]")]
    [InlineData("[[\"1\",1]]")]
    public void BadRangesRefused(string ranges) => Refused(i => i["packs"]![0]!["ranges"] = JsonNode.Parse(ranges));

    [Fact] // [EDGE-update-packs-3]
    public void RangeOfThreeNumbersRefused() => Refused(i =>
    {
        // right for one file, so only the third number is wrong
        var p = i["packs"]![0]!;
        p["ranges"] = new JsonArray(new JsonArray(At("wings/1.avfx"), 1, 1));
        p["count"] = 1;
        p["rawSize"] = 6;
    });

    [Theory] // [EDGE-update-packs-4]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void UnpackedSizeLimit(long over, bool allowed)
    {
        // the manifest agrees with the index about the size: only the limit can refuse it
        var target = pub.Release(2);
        int one = At("wings/1.avfx");
        target = target with { Files = [.. target.Files.Select((f, n) => n == one ? f with { Size = (64L << 20) + over } : f)] };
        var index = pub.Index(2);
        var p = index["packs"]![0]!;
        p["ranges"] = new JsonArray(new JsonArray(one, 1));
        p["count"] = 1;
        p["rawSize"] = (64L << 20) + over;
        var channel = UpdateFormats.ParseChannel(pub.Files["channel.json"]);
        IReadOnlyList<UpdatePack> Parse() => UpdateFormats.ParsePacks(B(index.ToJsonString()), channel, target);
        if (allowed) Assert.Equal(64L << 20, Parse()[0].RawSize);
        else Assert.Equal(UpdateProblem.BadManifest, Assert.Throws<UpdateException>(Parse).Problem);
    }

    [Theory] // [EDGE-update-packs-3]
    [InlineData("overlapping")]
    [InlineData("repeated")]
    [InlineData("two packs")]
    public void ContentListedTwiceRefused(string how)
    {
        int one = At("wings/1.avfx"), seven = At("wings/7.avfx");
        Refused(i =>
        {
            // count and rawSize are kept right, so only the repeat is wrong
            var p = i["packs"]![how == "two packs" ? 1 : 0]!;
            p["ranges"] = JsonNode.Parse(how switch { "overlapping" => $"[[{one},2],[{one + 1},2]]", "repeated" => $"[[{one},1],[{one},1]]", _ => $"[[{one},1],[{seven},1]]" });
            p["count"] = how == "overlapping" ? 4 : 2;
            p["rawSize"] = how == "overlapping" ? 24 : 12;
        });
    }

    [Theory] // [EDGE-update-packs-4]
    [InlineData("count", 2)]
    [InlineData("count", 4)]
    [InlineData("rawSize", 17)]
    [InlineData("rawSize", 19)]
    [InlineData("rawSize", 0)]
    [InlineData("size", 0)]
    [InlineData("size", (65L << 20) + 1)]
    public void BadCountOrSizeRefused(string field, long value) => Refused(i => i["packs"]![0]![field] = value);

    [Fact] // [EDGE-update-packs-4]
    public void SameContentAtTwoPathsRefused() => Refused(i =>
    {
        var p = i["packs"]![0]!;
        p["ranges"] = new JsonArray(new JsonArray(At("wings/same a.avfx"), 2));
        p["count"] = 2;
        p["rawSize"] = 8;
    });

    [Theory] // [EDGE-update-packs-5]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("aaaa")]
    [InlineData("../aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n")]
    public void BadDigestRefused(string sha) => Refused(i => i["packs"]![0]!["sha256"] = sha);
}
