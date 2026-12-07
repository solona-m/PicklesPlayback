using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

[Trait("Speed", "Slow")]
public class ModWatcherTests
{
    private static bool WaitFor(Func<bool> check)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until)
        {
            if (check()) return true;
            Thread.Sleep(25);
        }
        return false;
    }

    [Fact]
    public void JsonWrite_InWatchedMod_Signals_OtherFilesDont()
    {
        using var mods = new ModFixtures();
        mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off()));
        mods.V4("Other", "Other Mod", ModFixtures.Group("X", ModFixtures.Off()));
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Muzik" });

        mods.WriteFile("Other", "group_001_x.json", "{}");
        mods.WriteFile("Muzik", "notes.txt", "hi");
        Thread.Sleep(300);
        Assert.False(w.TakeChanged());

        mods.WriteFile("Muzik", "group_002_party.json", "{}");
        Assert.True(WaitFor(w.TakeChanged));
        Thread.Sleep(200);
        w.TakeChanged();
        Assert.False(w.TakeChanged());
    }

    [Fact]
    public void MissingFolder_NoThrow()
    {
        using var mods = new ModFixtures();
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Nope" });
        Assert.False(w.TakeChanged());
    }
}
