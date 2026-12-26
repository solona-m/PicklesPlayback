using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

/// <summary>Which packs are used, and what comes out of them.</summary>
public sealed class PackFetcherTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "cu-packs-" + Guid.NewGuid().ToString("N"));
    private readonly FakePublisher pub = new();
    private readonly FakeUpdateSource source;
    private readonly ObjectStore store;
    private readonly List<string> log = new();
    private readonly Dictionary<string, byte[]> added = new();
    private Func<long?> free = () => null;

    public PackFetcherTests()
    {
        source = new FakeUpdateSource(pub);
        store = new ObjectStore(dir) { BusyWait = (_, _) => Task.CompletedTask };
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private void Publish()
    {
        var (m, f) = V1();
        pub.Publish(m, f);
        foreach (var (k, v) in added) f[k] = v;
        pub.Publish(m, f, "6.46");
    }

    /// <summary>40 files, wings/00 to wings/39.</summary>
    private void Wings()
    {
        for (int i = 0; i < 40; i++) added[$"wings/{i:00}.avfx"] = B("wing " + i);
        Publish();
    }

    private static Func<string, bool> Between(int from, int to) =>
        p => p.StartsWith("wings/", StringComparison.Ordinal) && int.Parse(p[6..8]) is var n && n >= from && n <= to;

    private async Task<PackFetcher> Fetch(IEnumerable<string>? missing = null, IUpdateSource? from = null, CancellationToken ct = default)
    {
        var fetcher = new PackFetcher(from ?? source, store, () => free(), log.Add);
        var want = (missing ?? added.Keys).Select(p => (Sha(added[p]), (long)added[p].Length)).ToList();
        await fetcher.Fetch(UpdateFormats.ParseChannel(pub.Files["channel.json"]), pub.Release(2), want, ct);
        return fetcher;
    }

    private bool Has(string path) => store.Has(Sha(added[path]), added[path].Length);

    private void NoParts() => Assert.Empty(Directory.Exists(dir) ? Directory.GetFiles(dir, "*.part") : []);

    private static byte[] Noise(int size, int seed)
    {
        var b = new byte[size];
        new Random(seed).NextBytes(b);
        return b;
    }

    [Fact] // [AC-update-packs-5] [EDGE-update-packs-15]
    public async Task PackUsedOnlyWhenItCostsLess()
    {
        for (int i = 0; i < 40; i++) added[$"wings/{i:00}.avfx"] = Noise(20, 1000 + i);   // doesn't compress
        for (int i = 0; i < 4; i++) added[$"big/{i}.avfx"] = Noise(150_000, i);
        for (int i = 0; i < 4; i++) added[$"one/{i}.avfx"] = Noise(50, 100 + i);
        Publish();
        var refs = pub.PublishPacks(2, 1, Between(0, 39), p => p.StartsWith("big/", StringComparison.Ordinal), p => p.StartsWith("one/", StringComparison.Ordinal));
        Assert.True(pub.Files[refs[0]].Length > 20 * 20);   // larger than the files it replaces, but one request instead of 20
        var missing = Enumerable.Range(0, 20).Select(i => $"wings/{i:00}.avfx").Concat(["big/0.avfx", "big/1.avfx", "one/0.avfx"]);
        var f = await Fetch(missing);
        Assert.Equal(["packs/2/index.json", refs[0]], source.Requests);
        Assert.Equal(20, f.Stored);
        Assert.All(Enumerable.Range(0, 40), i => Assert.Equal(i < 20, Has($"wings/{i:00}.avfx")));
        NoParts();
    }

    [Theory] // [EDGE-update-packs-9]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("plain")]
    [InlineData("bad end")]
    public async Task WrongLengthOrNotGzip_Refused(string how)
    {
        Wings();
        pub.PublishPacks(2, 1, Between(0, 39));
        var contents = Enumerable.Range(0, 40).Select(i => added[$"wings/{i:00}.avfx"]).ToList();
        byte[] pack = how switch
        {
            "short" => PackFixtures.Gzip([.. contents.Take(39)]),
            "long" => PackFixtures.Gzip([.. contents, new byte[8 << 20]]),
            "plain" => contents.SelectMany(c => c).ToArray(),
            // a second gzip member whose contents aren't deflate data
            _ => [.. PackFixtures.Gzip([.. contents]), 0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 3, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff],
        };
        pub.ReplacePack(2, 0, pack);
        var f = await Fetch();
        Assert.Equal(how switch { "short" => 39, "plain" => 0, _ => 40 }, f.Stored);
        Assert.Contains("pack: ShaMismatch", Assert.Single(log));
        NoParts();
    }

    /// <summary>Records the size limit each download gets.</summary>
    private sealed class Limits(IUpdateSource inner) : IUpdateSource
    {
        public List<long> Seen { get; } = new();
        public Task<byte[]> Get(string relative, long maxBytes, CancellationToken ct) => inner.Get(relative, maxBytes, ct);

        public Task Download(string relative, string file, long maxBytes, CancellationToken ct)
        {
            Seen.Add(maxBytes);
            return inner.Download(relative, file, maxBytes, ct);
        }
    }

    [Theory] // [EDGE-update-packs-7]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OtherBytesThanTheIndexSays_NeverOpened(bool longer)
    {
        Wings();
        var pack = pub.PublishPacks(2, 1, Between(0, 39))[0];
        long size = pub.Files[pack].Length;
        // both unpack to the right contents: only the pack's own size and hash are wrong
        byte[] other = [.. pub.Files[pack]];
        if (longer) other = [.. other, 0];
        else other[4] ^= 1;   // the header's time stamp
        using (var gz = new System.IO.Compression.GZipStream(new MemoryStream(other), System.IO.Compression.CompressionMode.Decompress))
        using (var ms = new MemoryStream())
        {
            gz.CopyTo(ms);
            Assert.Equal(Enumerable.Range(0, 40).SelectMany(i => added[$"wings/{i:00}.avfx"]), ms.ToArray());
        }
        pub.Files[pack] = other;
        var limits = new Limits(source);
        var f = await Fetch(from: limits);
        Assert.Equal(0, f.Stored);
        Assert.Equal([size], limits.Seen);   // asked for once, and for no more than the index says
        Assert.Contains("0 pack(s) brought 0 of 40", Assert.Single(log));
        NoParts();
    }

    [Theory] // [EDGE-update-packs-11]
    [InlineData("altered", "altered", 2)]
    [InlineData("altered", "dropped", 2)]
    [InlineData("missing", "altered", 4)]   // a 404 is one small request and doesn't count
    public async Task SecondFailedPack_StopsPacks(string first, string second, int asked)
    {
        Wings();
        var refs = pub.PublishPacks(2, 1, Between(0, 9), Between(10, 19), Between(20, 29), Between(30, 39));
        string How(string r) => r == refs[0] ? first : r == refs[1] ? second : "";
        source.Tamper = (r, b) => How(r) == "altered" ? b.Reverse().ToArray() : b;
        source.FailWith = r => How(r) switch
        {
            "missing" => new HttpRequestException("gone", null, System.Net.HttpStatusCode.NotFound), "dropped" => new HttpRequestException("dropped"), _ => null,
        };
        var f = await Fetch();
        Assert.Equal(refs.Take(asked), source.Requests.Skip(1).Distinct());
        Assert.Equal(asked == 4 ? 20 : 0, f.Stored);
    }

    [Fact] // [EDGE-update-packs-19]
    public async Task SpaceRunsOutBetweenPacks_RestSkipped()
    {
        Wings();
        var refs = pub.PublishPacks(2, 1, Between(0, 19), Between(20, 39));
        int asked = 0;
        free = () => ++asked == 1 ? long.MaxValue : 1000;
        var f = await Fetch();
        Assert.Equal(["packs/2/index.json", refs[0]], source.Requests);
        Assert.Equal(20, f.Stored);
        Assert.Contains("no room for a pack", Assert.Single(log));
    }

    /// <summary>A download that doesn't notice the cancel.</summary>
    private sealed class Deaf(IUpdateSource inner) : IUpdateSource
    {
        public Task<byte[]> Get(string relative, long maxBytes, CancellationToken ct) => inner.Get(relative, maxBytes, default);
        public Task Download(string relative, string file, long maxBytes, CancellationToken ct) => inner.Download(relative, file, maxBytes, default);
    }

    [Theory] // [EDGE-update-packs-20]
    [InlineData(0)]     // the first member is stored
    [InlineData(20)]    // it is discarded; stops there or at the first one to store, whichever comes first
    public async Task CancelledWhileUnpacking_LeavesNoPart(int firstMissing)
    {
        Wings();
        pub.PublishPacks(2, 1, Between(0, 39));
        using var cts = new CancellationTokenSource();
        free = () => { cts.Cancel(); return null; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Fetch(Enumerable.Range(firstMissing, 20).Select(i => $"wings/{i:00}.avfx"), new Deaf(source), cts.Token));
        Assert.Empty(Directory.GetFiles(dir));
        Assert.Empty(log);
    }

    [Fact] // [EDGE-update-packs-28] [EDGE-update-packs-29]
    public void WhichUnpackErrorsArethePacks()
    {
        Assert.True(PackFetcher.PackFailed(new UpdateException(UpdateProblem.ShaMismatch)));
        Assert.True(PackFetcher.PackFailed(new IOException("full", unchecked((int)0x80070070))));
        Assert.False(PackFetcher.PackFailed(new IOException("in use", unchecked((int)0x80070020))));
        Assert.False(PackFetcher.PackFailed(new UnauthorizedAccessException()));
    }

    public sealed class SampleFactAttribute : FactAttribute
    {
        public SampleFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("PICKLES_PACK_SAMPLE") == null) Skip = "set PICKLES_PACK_SAMPLE to an extracted update pack sample";
        }
    }

    /// <summary>Pickles' own packs, which are private: checked on her machine or Solona's, never committed.</summary>
    [SampleFact, Trait("Speed", "Slow")] // [AC-update-packs-1]
    public async Task RealSample_WhenConfigured()
    {
        var folder = Environment.GetEnvironmentVariable("PICKLES_PACK_SAMPLE")!;
        var sample = new SampleSource(folder);
        var channel = UpdateFormats.ParseChannel(await sample.Get("channel.json", 0, default));
        async Task<Manifest> Release(int seq) => UpdateFormats.ParseManifest(await sample.Get($"releases/{seq}.json", 0, default), channel.Entry(seq)!, channel.Identifier);
        var old = (await Release(6)).Files.Select(f => f.Sha256).ToHashSet();
        var target = await Release(7);
        var missing = target.Files.Where(f => !old.Contains(f.Sha256)).DistinctBy(f => f.Sha256).Select(f => (f.Sha256, f.Size)).ToList();
        var packs = UpdateFormats.ParsePacks(await sample.Get("packs/7/index.json", 0, default), channel, target);
        var there = packs.Where(p => File.Exists(Path.Combine(folder, "v6", "update", UpdateFormats.PackRef(7, p.Sha256)))).ToList();
        Assert.NotEmpty(there);
        var fetcher = new PackFetcher(sample, store, () => null, log.Add);
        await fetcher.Fetch(channel, target, missing, default);
        Assert.Equal(12_822, missing.Count);
        Assert.Equal(there.Sum(p => p.Files.Count), fetcher.Stored);
        Assert.All(there.SelectMany(p => p.Files), f => Assert.True(store.Has(f.Sha256, f.Size)));
        NoParts();
    }
}
