using PicklesPlayback.ModUpdate;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate;

public sealed class UpdaterLockTests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "cu-lock-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(temp, "sub", "mod-update.lock");

    public void Dispose() => Directory.Delete(temp, true);

    [Fact] // [AC-missing-meta-6]
    public void OneHolderAtATime_FreeAfterDispose_NeverRetakenAfterDispose()
    {
        using var first = new UpdaterLock(File);
        using var second = new UpdaterLock(File);
        Assert.True(first.TryTake());
        Assert.True(first.TryTake());
        Assert.False(second.TryTake());
        Assert.Equal(UpdaterLock.OtherClient, second.Refusal);
        first.Dispose();
        Assert.False(first.TryTake());
        Assert.True(second.TryTake());
        Assert.Null(second.Refusal);
    }

    [Fact] // [EDGE-missing-meta-19]
    public void CantBeOpened_NamesTheExceptionTypeOnly()
    {
        Directory.CreateDirectory(File);   // a folder in its place
        using var l = new UpdaterLock(File);
        Assert.False(l.TryTake());
        Assert.Equal(nameof(UnauthorizedAccessException), l.Refusal);
    }
}
