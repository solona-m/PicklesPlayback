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
}

/// <summary>The store's one-downloader lock and the clear that waits for an effect try to end.</summary>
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
