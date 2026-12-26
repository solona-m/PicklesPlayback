using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

public sealed class ObjectStoreTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "cu-objects-" + Guid.NewGuid().ToString("N"));
    private readonly FakePublisher pub = new();
    private readonly FakeUpdateSource source;
    private readonly ObjectStore store;
    private readonly byte[] data = B("venue bytes");

    public ObjectStoreTests()
    {
        source = new FakeUpdateSource(pub);
        store = new ObjectStore(dir);
        pub.Files[UpdateFormats.ObjectRef(Sha(data))] = data;
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [Fact] // [AC-dj-mod-autoupdate-3] [EDGE-dj-mod-autoupdate-13]
    public async Task ReusesVerifiedStagedObjects()
    {
        await store.Fetch(source, Sha(data), data.Length, CancellationToken.None);
        await store.Fetch(source, Sha(data), data.Length, CancellationToken.None);
        Assert.Single(source.Requests);
    }

    [Fact] // [AC-dj-mod-autoupdate-3] [EDGE-dj-mod-autoupdate-13]
    public async Task CancelledDownloadLeavesNoPart()
    {
        source.FailWith = _ => new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.Fetch(source, Sha(data), data.Length, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-16]
    public async Task ShaOrSizeMismatchDiscarded()
    {
        source.Tamper = (_, b) => B("venue bytez");
        Assert.Equal(UpdateProblem.ShaMismatch,
            (await Assert.ThrowsAsync<UpdateException>(() => store.Fetch(source, Sha(data), data.Length, CancellationToken.None))).Problem);
        Assert.Empty(Directory.GetFiles(dir));
        Assert.False(store.Has(Sha(data), data.Length));
    }

    [Fact] // [AC-booth-realign-1]
    public void PutStoresByHash()
    {
        string sha = store.Put(data);
        Assert.Equal(Sha(data), sha);
        Assert.True(store.Has(sha, data.Length));
        File.WriteAllText(store.PathOf(sha), "went bad");
        Assert.Equal(sha, store.Put(data));
        Assert.Equal(data, File.ReadAllBytes(store.PathOf(sha)));
        Assert.Single(Directory.GetFiles(dir));   // no .part left
        store.Drop(sha);
        store.Drop(sha);
        Assert.Empty(Directory.GetFiles(dir));
    }

    private static Action<Memory<byte>> From(byte[] all)
    {
        var stream = new MemoryStream(all);
        return into => stream.ReadExactly(into.Span);
    }

    [Fact] // [EDGE-update-packs-8]
    public void PutNext_WrongHash_StoresNothing()
    {
        Directory.CreateDirectory(dir);
        Assert.Equal(UpdateProblem.ShaMismatch,
            Assert.Throws<UpdateException>(() => store.PutNext(Sha(data), data.Length, From(B("venue bytez")), CancellationToken.None)).Problem);
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact] // [EDGE-update-packs-23]
    public void PutNext_LargerThanTheBufferAndEmpty()
    {
        Directory.CreateDirectory(dir);
        var large = new byte[300_001];
        new Random(1).NextBytes(large);
        var next = From([.. large, .. data]);   // one stream: each object takes exactly its own bytes
        store.PutNext(Sha(large), large.Length, next, CancellationToken.None);
        store.PutNext(Sha([]), 0, next, CancellationToken.None);
        store.PutNext(Sha(data), data.Length, next, CancellationToken.None);
        Assert.Equal(large, File.ReadAllBytes(store.PathOf(Sha(large))));
        Assert.True(store.Has(Sha([]), 0));
        Assert.Equal(data, File.ReadAllBytes(store.PathOf(Sha(data))));
        Assert.Equal(3, Directory.GetFiles(dir).Length);
    }
}

/// <summary>The store's one-holder lock and the clear that waits for an effect try to end.</summary>
public sealed class ObjectStoreLockTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "cu-objlock-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private ObjectStore WithOne()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "abc"), "x");
        return new ObjectStore(dir);
    }

    [Fact] // [EDGE-cue-gates-try-effects-31]
    public async Task ObjectStore_ClearWhileLocked_RunsOnRelease()
    {
        var store = WithOne();
        var held = await store.Lock(CancellationToken.None);
        store.Clear();
        Assert.True(File.Exists(Path.Combine(dir, "abc")));   // a download holds the store
        Assert.True(store.ClearPending);
        held.Dispose();
        store.ClearIfPending();   // the updater's next Tick
        Assert.False(File.Exists(Path.Combine(dir, "abc")));
        Assert.False(store.ClearPending);
    }

    [Fact] // [EDGE-cue-gates-try-effects-32]
    public async Task ObjectStore_LockSerialises_CancelledWaitReleasesNothing()
    {
        var store = WithOne();
        var first = await store.Lock(CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var second = store.Lock(cts.Token);
        Assert.False(second.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        var third = store.Lock(CancellationToken.None);
        Assert.False(third.IsCompleted);   // the cancelled wait took nothing, released nothing
        first.Dispose();
        first.Dispose();   // twice: still one release
        (await third).Dispose();
        var fourth = store.Lock(CancellationToken.None);
        Assert.True(fourth.IsCompleted);
        (await fourth).Dispose();
        // only the outermost callers take the lock
        var root = PlayEmoteTests.SourceRoot();
        var objects = File.ReadAllText(Path.Combine(root, "ModUpdate", "ObjectStore.cs"));
        int fetch = Needle.At(objects, "public async Task Fetch(");
        Assert.DoesNotContain("Lock(", objects[fetch..objects.IndexOf("public void Clear()", fetch, StringComparison.Ordinal)]);
        Assert.DoesNotContain("Lock(", File.ReadAllText(Path.Combine(root, "Effects", "EffectPackages.cs")));
    }

    [Fact] // [EDGE-cue-gates-try-effects-67]
    public void RemoveRefused_NoObjectsClear_ThenClears()
    {
        var store = WithOne();
        bool removed = false;
        int asked = 0;
        store.BeforeClear = () => { asked++; return removed; };
        store.Clear();
        Assert.True(File.Exists(Path.Combine(dir, "abc")));
        Assert.True(store.ClearPending);
        store.ClearIfPending();
        Assert.Equal(2, asked);
        removed = true;
        store.ClearIfPending();
        Assert.False(File.Exists(Path.Combine(dir, "abc")));
        Assert.False(store.ClearPending);
        store.ClearIfPending();
        Assert.Equal(3, asked);   // nothing pending: not asked again
    }
}

/// <summary>An update's objects, fetched several at a time.</summary>
public sealed class ObjectStoreFetchAllTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "cu-fetchall-" + Guid.NewGuid().ToString("N"));
    private readonly FakePublisher pub = new();
    private readonly FakeUpdateSource source;
    private readonly ObjectStore store;
    private readonly List<TimeSpan> waits = new();

    public ObjectStoreFetchAllTests()
    {
        source = new FakeUpdateSource(pub);
        store = new ObjectStore(dir) { BusyWait = (t, _) => { lock (waits) waits.Add(t); return Task.CompletedTask; } };
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private List<(string Sha256, long Size)> Objects(int count)
    {
        var list = new List<(string, long)>();
        for (int i = 0; i < count; i++)
        {
            var data = B("wing " + i);
            pub.Files[UpdateFormats.ObjectRef(Sha(data))] = data;
            list.Add((Sha(data), data.Length));
        }
        return list;
    }

    private Task FetchAll(List<(string, long)> wanted, CancellationToken ct = default) => store.FetchAll(source, wanted, ct);

    private static HttpRequestException Refused(int? status) => new("refused", null, (System.Net.HttpStatusCode?)status);

    [Fact] // [AC-update-parallel-download-1]
    public async Task FetchAll_RunsSixteenAtOnce_NeverMore()
    {
        var wanted = Objects(40);
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new DownloadGate(source, _ => true) { Body = (_, _, _, ct) => open.Task.WaitAsync(ct) };
        var all = FetchAll(wanted);
        await gate.Full.Task.WaitAsync(DownloadGate.Guard);
        await Task.Delay(200);   // a 17th would come now
        Assert.Equal(16, gate.InFlight);
        open.SetResult();
        await all.WaitAsync(DownloadGate.Guard);
        Assert.Equal(16, gate.Max);
        Assert.All(wanted, w => Assert.True(store.Has(w.Sha256, w.Size)));
    }

    [Fact] // [EDGE-update-parallel-download-2]
    public async Task FetchAll_WaitsForSlowSiblingBeforeReturning()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new DownloadGate(source, _ => true);
        gate.Body = async (n, _, _, ct) =>
        {
            if (n == 1)
            {
                await gate.Full.Task;
                throw Refused(404);
            }
            try { await DownloadGate.Forever(ct); }
            finally { if (n == 2) await release.Task; }
        };
        var all = FetchAll(Objects(40));
        await gate.Full.Task.WaitAsync(DownloadGate.Guard);
        await DownloadGate.Until(() => gate.InFlight == 1);
        await Task.Delay(50);
        Assert.False(all.IsCompleted);
        release.SetResult();
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => all.WaitAsync(DownloadGate.Guard));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, e.StatusCode);
        Assert.Equal(0, gate.InFlight);
    }

    [Theory] // [AC-update-parallel-download-5] [EDGE-update-parallel-download-3]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FetchAll_StoppedMidway_LeavesNoPartFiles(bool siblingFails)
    {
        using var cts = new CancellationTokenSource();
        var parts = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int written = 0;
        var gate = new DownloadGate(source, _ => true);
        gate.Body = async (n, _, file, ct) =>
        {
            await File.WriteAllTextAsync(file, "wi", ct);
            if (Interlocked.Increment(ref written) == ObjectStore.ParallelFetches) parts.SetResult();
            if (n == 1 && siblingFails)
            {
                await parts.Task;
                throw Refused(404);
            }
            await DownloadGate.Forever(ct);
        };
        var all = FetchAll(Objects(40), cts.Token);
        await parts.Task.WaitAsync(DownloadGate.Guard);
        if (siblingFails) await Assert.ThrowsAsync<HttpRequestException>(() => all.WaitAsync(DownloadGate.Guard));
        else
        {
            Assert.Equal(16, Directory.GetFiles(dir, "*.part").Length);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => all.WaitAsync(DownloadGate.Guard));
        }
        Assert.Empty(Directory.GetFiles(dir));
        Assert.Equal(0, gate.InFlight);
    }

    [Fact] // [EDGE-update-parallel-download-6]
    public async Task FetchAll_NothingWanted_RequestsNothing()
    {
        await FetchAll([]);
        Assert.Empty(source.Requests);
    }

    [Fact] // [EDGE-update-parallel-download-7]
    public async Task FetchAll_FewerThanTheBound_FetchesAll()
    {
        var wanted = Objects(3);
        await FetchAll(wanted);
        Assert.All(wanted, w => Assert.True(store.Has(w.Sha256, w.Size)));
        Assert.Equal(3, source.Requests.Count);
    }

    [Theory] // [AC-update-parallel-download-6]
    [InlineData(429)]
    [InlineData(503)]
    public async Task FetchAll_BusyThenServed_Completes(int status)
    {
        var wanted = Objects(1);
        source.FailWith = _ => source.Requests.Count <= 2 ? Refused(status) : null;
        await FetchAll(wanted);
        Assert.True(store.Has(wanted[0].Sha256, wanted[0].Size));
        Assert.Equal(3, source.Requests.Count);
        Assert.Equal(ObjectStore.BusyWaits.Take(2), waits);
    }

    [Fact] // [AC-update-parallel-download-7]
    public async Task FetchAll_AlwaysBusy_GivesUpAfterTheLastWait()
    {
        source.FailWith = _ => Refused(429);
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => FetchAll(Objects(1)));
        Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, e.StatusCode);
        Assert.Equal(5, source.Requests.Count);
        Assert.Equal(ObjectStore.BusyWaits, waits);
        // longer than a one-minute limit, short enough not to look stuck
        Assert.InRange(waits.Sum(w => w.TotalMinutes), 1.0, 5.0);
    }

    [Theory] // [EDGE-update-parallel-download-8]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(null)]
    public async Task FetchAll_OtherFailures_NotRetried(int? status)
    {
        source.FailWith = _ => Refused(status);
        await Assert.ThrowsAsync<HttpRequestException>(() => FetchAll(Objects(1)));
        Assert.Single(source.Requests);
        Assert.Empty(waits);
    }

    [Fact] // [EDGE-update-parallel-download-10]
    public async Task FetchAll_SiblingFailsDuringBusyWait_ItsProblemIsThrown()
    {
        var wanted = Objects(2);
        string busy = UpdateFormats.ObjectRef(wanted[0].Sha256);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken seen = default;
        store.BusyWait = (_, ct) =>
        {
            seen = ct;
            waiting.SetResult();
            return DownloadGate.Forever(ct);
        };
        source.BeforeDownload = (r, _, _) => r == busy ? Task.CompletedTask : waiting.Task;
        source.FailWith = r => Refused(r == busy ? 429 : 404);
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => FetchAll(wanted).WaitAsync(DownloadGate.Guard));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, e.StatusCode);
        Assert.True(seen.IsCancellationRequested);
    }

    [Fact] // [EDGE-update-parallel-download-11]
    public async Task Fetch_Busy_FailsAtOnce()
    {
        var (sha, size) = Objects(1)[0];
        source.FailWith = _ => Refused(429);
        await Assert.ThrowsAsync<HttpRequestException>(() => store.Fetch(source, sha, size, CancellationToken.None));
        Assert.Single(source.Requests);
        Assert.Empty(waits);
    }
}
