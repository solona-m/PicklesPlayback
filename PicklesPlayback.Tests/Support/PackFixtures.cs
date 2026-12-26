using System.IO.Compression;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Tests.Support;

/// <summary>Update packs as Pickles publishes them: gzipped file contents in manifest order, and an index of [start, count] ranges.</summary>
internal static class PackFixtures
{
    public static byte[] Gzip(params byte[][] contents)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            foreach (var c in contents) gz.Write(c);
        return ms.ToArray();
    }

    /// <summary>Publishes one pack for each group of paths, and the index. Returns the packs' refs.</summary>
    public static List<string> PublishPacks(this FakePublisher pub, int seq, int fromSeq, params Func<string, bool>[] groups)
    {
        var channel = UpdateFormats.ParseChannel(pub.Files["channel.json"]);
        var target = Release(pub, seq);
        var list = new JsonArray();
        var refs = new List<string>();
        foreach (var group in groups)
        {
            var at = Enumerable.Range(0, target.Files.Count).Where(i => group(target.Files[i].Path)).ToList();
            var ranges = new JsonArray();
            for (int i = 0, n; i < at.Count; i += n)
            {
                for (n = 1; i + n < at.Count && at[i + n] == at[i] + n; n++) { }
                ranges.Add(new JsonArray(at[i], n));
            }
            var contents = at.Select(i => pub.Files[UpdateFormats.ObjectRef(target.Files[i].Sha256)]).ToArray();
            var pack = Gzip(contents);
            list.Add(new JsonObject
            {
                ["group"] = "test", ["sha256"] = UpdateFixtures.Sha(pack), ["size"] = pack.Length, ["rawSize"] = contents.Sum(c => c.Length),
                ["count"] = at.Count, ["ranges"] = ranges,
            });
            refs.Add(UpdateFormats.PackRef(seq, UpdateFixtures.Sha(pack)));
            pub.Files[refs[^1]] = pack;
        }
        pub.WriteIndex(seq, new JsonObject
        {
            ["schema"] = 1, ["kind"] = "pickles-update-packs", ["codec"] = "gzip-concat-v1", ["identifier"] = UpdateFixtures.Ident,
            ["seq"] = seq, ["version"] = target.Version, ["manifestSha256"] = channel.Entry(seq)!.Sha256,
            ["fromSeq"] = fromSeq, ["fromManifestSha256"] = channel.Entry(fromSeq)!.Sha256, ["packs"] = list,
        });
        return refs;
    }

    public static Manifest Release(this FakePublisher pub, int seq) =>
        UpdateFormats.ParseManifest(pub.Files[$"releases/{seq}.json"], UpdateFormats.ParseChannel(pub.Files["channel.json"]).Entry(seq)!, UpdateFixtures.Ident);

    public static JsonObject Index(this FakePublisher pub, int seq) => JsonNode.Parse(pub.Files[UpdateFormats.PackIndexRef(seq)])!.AsObject();

    public static void WriteIndex(this FakePublisher pub, int seq, JsonObject index) =>
        pub.Files[UpdateFormats.PackIndexRef(seq)] = UpdateFixtures.B(index.ToJsonString());

    /// <summary>Swaps a pack's bytes, with the index saying so: only the contents are wrong.</summary>
    public static string ReplacePack(this FakePublisher pub, int seq, int number, byte[] pack)
    {
        var index = pub.Index(seq);
        var p = index["packs"]![number]!;
        p["sha256"] = UpdateFixtures.Sha(pack);
        p["size"] = pack.Length;
        pub.WriteIndex(seq, index);
        var at = UpdateFormats.PackRef(seq, UpdateFixtures.Sha(pack));
        pub.Files[at] = pack;
        return at;
    }

    public static ObjectStore Objects(this UpdateEnv env) =>
        (ObjectStore)typeof(ModUpdater).GetField("objects", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(env.Updater)!;
}

/// <summary>An extracted "cue-cumber-v6.588" sample folder, served as the site would.</summary>
internal sealed class SampleSource(string folder) : IUpdateSource
{
    private string Find(string relative)
    {
        var file = new[] { "v6/update", "reference" }.Select(d => Path.Combine(folder, d, relative)).FirstOrDefault(File.Exists);
        return file ?? throw new HttpRequestException("404", null, System.Net.HttpStatusCode.NotFound);
    }

    public Task<byte[]> Get(string relative, long maxBytes, CancellationToken ct) => File.ReadAllBytesAsync(Find(relative), ct);

    public Task Download(string relative, string file, long maxBytes, CancellationToken ct)
    {
        File.Copy(Find(relative), file, overwrite: true);
        return Task.CompletedTask;
    }
}
