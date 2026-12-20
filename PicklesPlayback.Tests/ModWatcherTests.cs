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

    [Fact] // [AC-playback-plugin-14]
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

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-63]
    public void MissingFolder_NoThrow()
    {
        using var mods = new ModFixtures();
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Nope" });
        Assert.False(w.TakeChanged());
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-63]
    public void FolderDeletedThenRecreated_RearmedOnNextWatch()
    {
        using var mods = new ModFixtures();
        mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off()));
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Muzik" });
        Directory.Delete(Path.Combine(mods.Root, "Muzik"), true);
        Thread.Sleep(300);
        mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off()));
        Thread.Sleep(300);
        w.TakeChanged();
        w.Watch(mods.Root, new[] { "Muzik" });
        mods.WriteFile("Muzik", "group_009_new.json", "{}");
        Assert.True(WaitFor(w.TakeChanged));
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-63]
    public void FolderMissingAtFirstWatch_WatchedOnceItExists()
    {
        using var mods = new ModFixtures();
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Muzik" });
        Assert.Equal(0, w.ArmedCount);
        mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off()));
        w.Watch(mods.Root, new[] { "Muzik" });
        Assert.Equal(1, w.ArmedCount);
        mods.WriteFile("Muzik", "group_009_new.json", "{}");
        Assert.True(WaitFor(w.TakeChanged));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-69]
    public void IgnoresCuFiles()
    {
        using var mods = new ModFixtures();
        mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off()));
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Muzik" });
        mods.WriteFile("Muzik", "meta.json.cu-new", "{}");
        Thread.Sleep(300);
        Assert.False(w.TakeChanged());
    }

    [Fact] // [EDGE-dj-mod-autoupdate-54]
    public void SuppressedFolderIgnored()
    {
        using var mods = new ModFixtures();
        mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off()));
        using var w = new ModWatcher(new FakeLog());
        w.Watch(mods.Root, new[] { "Muzik" });
        string folder = Path.Combine(mods.Root, "Muzik");
        ModWatcher.Suppress(folder, true);
        try
        {
            mods.WriteFile("Muzik", "group_002_party.json", "{}");
            Thread.Sleep(300);
            Assert.False(w.TakeChanged());
        }
        finally { ModWatcher.Suppress(folder, false); }
        mods.WriteFile("Muzik", "group_003_more.json", "{}");
        Assert.True(WaitFor(w.TakeChanged));
    }
}
