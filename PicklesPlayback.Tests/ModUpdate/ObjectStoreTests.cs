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
}
