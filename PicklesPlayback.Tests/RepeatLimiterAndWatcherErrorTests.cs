using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class RepeatLimiterTests
{
    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-67]
    public void SameKeyEveryFrame_AllowedOncePerInterval_WithSuppressedCount()
    {
        var now = TimeSpan.Zero;
        var limiter = new RepeatLimiter(TimeSpan.FromSeconds(5), () => now);
        int allowed = 0, lastSuppressed = 0;
        for (int i = 0; i < 600; i++) // 10 s at 60 fps
        {
            if (limiter.Allow(out int s)) { allowed++; lastSuppressed = s; }
            now += TimeSpan.FromSeconds(1.0 / 60);
        }
        Assert.InRange(allowed, 2, 3);
        Assert.InRange(lastSuppressed, 290, 300);
    }

    [Fact] // [EDGE-playback-plugin-67]
    public void ChangingMessageEveryFrame_StillBounded()
    {
        var now = TimeSpan.Zero;
        var limiter = new RepeatLimiter(TimeSpan.FromSeconds(5), () => now);
        int allowed = 0;
        for (int i = 0; i < 600; i++) // a new message text each frame shares the one budget
        {
            if (limiter.Allow(out _)) allowed++;
            now += TimeSpan.FromSeconds(1.0 / 60);
        }
        Assert.InRange(allowed, 2, 3);
    }
}

public class ModWatcherErrorTests
{
    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-62]
    public void WatcherError_CountsAsChange_AndRearms()
    {
        using var mods = new ModFixtures();
        mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off()));
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Muzik" });
        Assert.Equal(1, w.ArmedCount);
        w.Watch(mods.Root, new[] { "Muzik" });
        Assert.Equal(1, w.ArmRuns); // unchanged and healthy: skipped
        w.OnWatcherError();
        Assert.True(w.TakeChanged());
        Assert.False(w.TakeChanged());
        w.Watch(mods.Root, new[] { "Muzik" }); // same set, but broken: re-armed rather than skipped
        Assert.Equal(2, w.ArmRuns);
        Assert.Equal(1, w.ArmedCount);
    }
}
