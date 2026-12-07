using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class RepeatLimiterTests
{
    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-67][EDGE-playback-plugin-80]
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

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-80]
    public void DifferentKeyWithinInterval_HeldBack_CountedInTotal()
    {
        // One shared budget: a different message inside the interval is held back too (the text isn't a key).
        var now = TimeSpan.Zero;
        var limiter = new RepeatLimiter(TimeSpan.FromSeconds(5), () => now);
        Assert.True(limiter.Allow(out _));    // "a"
        now = TimeSpan.FromSeconds(1);
        Assert.False(limiter.Allow(out _));   // "a" again
        Assert.False(limiter.Allow(out _));   // "b"
        now = TimeSpan.FromSeconds(5);
        Assert.True(limiter.Allow(out int suppressed)); // "c"
        Assert.Equal(2, suppressed);
    }

    [Fact] // [AC-playback-plugin-13][EDGE-playback-plugin-80]
    public void ChangingMessageEveryFrame_StillBounded()
    {
        var now = TimeSpan.Zero;
        var limiter = new RepeatLimiter(TimeSpan.FromSeconds(5), () => now);
        int allowed = 0, reported = 0;
        for (int i = 0; i < 600; i++) // "boom " + i every frame, 10 s at 60 fps
        {
            if (limiter.Allow(out int s)) { allowed++; reported += s; }
            now += TimeSpan.FromSeconds(1.0 / 60);
        }
        Assert.InRange(allowed, 2, 3);
        Assert.InRange(reported, 1, 600 - allowed); // everything held back before the last line is counted in it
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
