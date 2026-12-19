using System.Text;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate;

public class UpdateFormatsTests
{
    private static (byte[] Data, ChannelEntry Entry) Manifest(Action<JsonObject> edit)
    {
        var pub = new FakePublisher();
        var (meta, files) = UpdateFixtures.V1();
        pub.Publish(meta, files);
        var m = JsonNode.Parse(pub.Files["releases/1.json"])!.AsObject();
        edit(m);
        var data = Encoding.UTF8.GetBytes(m.ToJsonString());
        return (data, new ChannelEntry(1, "6.45", "releases/1.json", UpdateFixtures.Sha(data), 1, 1));
    }

    [Theory] // [EDGE-dj-mod-autoupdate-18]
    [InlineData("../evil.dll")]
    [InlineData("C:/Windows/evil.dll")]
    [InlineData("/rooted.avfx")]
    [InlineData("ppe-table-animation/f1.atex")]
    [InlineData("a/PROGRA~1/x.avfx")]
    [InlineData("a/con.avfx")]
    [InlineData("a/b./c.avfx")]
    [InlineData("meta.json")]
    public void UnsafeManifestPathsRejected(string path)
    {
        var (data, entry) = Manifest(m => m["files"]!.AsArray()[0]!["path"] = path);
        Assert.Throws<UpdateException>(() => UpdateFormats.ParseManifest(data, entry, UpdateFixtures.Ident));
    }

    [Theory] // [EDGE-dj-mod-autoupdate-18]
    [InlineData("sha")]
    [InlineData("size")]
    [InlineData("dup")]
    public void BadShaSizeOrCaseDuplicateRejected(string kind)
    {
        var (data, entry) = Manifest(m =>
        {
            var files = m["files"]!.AsArray();
            if (kind == "sha") files[0]!["sha256"] = "ABC";
            if (kind == "size") files[0]!["size"] = -1;
            if (kind == "dup") files.Add(new JsonObject { ["path"] = files[0]!["path"]!.GetValue<string>().ToUpperInvariant(), ["sha256"] = files[0]!["sha256"]!.GetValue<string>(), ["size"] = 1 });
        });
        Assert.Throws<UpdateException>(() => UpdateFormats.ParseManifest(data, entry, UpdateFixtures.Ident));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-18]
    public void BadChannelRefsAndOversizeRejected()
    {
        var pub = new FakePublisher();
        var (meta, files) = UpdateFixtures.V1();
        pub.Publish(meta, files);
        var ch = JsonNode.Parse(pub.Files["channel.json"])!.AsObject();
        ch["releases"]![0]!["manifest"] = "https://evil.test/releases/1.json";
        Assert.Throws<UpdateException>(() => UpdateFormats.ParseChannel(Encoding.UTF8.GetBytes(ch.ToJsonString())));
        Assert.Throws<UpdateException>(() => UpdateFormats.ParseChannel(new byte[UpdateFormats.MaxChannelBytes + 1]));
        Assert.Throws<UpdateException>(() => UpdateFormats.ParseChannel(Encoding.UTF8.GetBytes("{not json")));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-49]
    public void ManifestShaMismatchRejected()
    {
        var (data, entry) = Manifest(_ => { });
        var e = Assert.Throws<UpdateException>(() => UpdateFormats.ParseManifest(data, entry with { Sha256 = new string('0', 64) }, UpdateFixtures.Ident));
        Assert.Equal(UpdateProblem.BadManifest, e.Problem);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-19]
    public void PointerMustBeHttpsAndMatchIdentifier()
    {
        byte[] P(string channel) => Encoding.UTF8.GetBytes($"{{\"schema\":1,\"identifier\":\"{UpdateFixtures.Ident}\",\"channel\":\"{channel}\"}}");
        Assert.Equal(UpdateEnv.Link, UpdateFormats.ParsePointer(P(UpdateEnv.Link)).Channel);
        Assert.Throws<UpdateException>(() => UpdateFormats.ParsePointer(P("http://dl.example.test/channel.json")));
        Assert.Throws<UpdateException>(() => UpdateFormats.ParsePointer(P("https://dl.example.test/latest.json")));
        Assert.Throws<UpdateException>(() => UpdateFormats.ParsePointer(Encoding.UTF8.GetBytes("{\"schema\":1,\"identifier\":\"nope\",\"channel\":\"https://a.test/channel.json\"}")));
        Assert.False(UpdateFormats.IsChannelUrl("https://user:pw@a.test/channel.json"));
    }
}
