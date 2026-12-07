using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;

namespace PicklesPlayback.Tests;

// [AC-playback-plugin-2][EDGE-playback-plugin-31][EDGE-playback-plugin-32]
public class SongModScannerTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    private void SongMod(string dir) => mods.V4(dir, dir, Group("G", Off(), SongOption("Song", "a.scd")));

    private Dictionary<string, string> List(params string[] dirs) => dirs.ToDictionary(d => d, d => d);

    [Fact]
    public void FindsOnlyModsWithSongs_BaseModIgnored()
    {
        SongMod("Muzik");
        mods.V4("Base", "Base", Group("Dances", PlainOption("Dance")));
        var r = SongModScanner.Scan(mods.Root, List("Muzik", "Base"), null, CancellationToken.None);
        Assert.Equal(new[] { "Muzik" }, r.SongMods.Select(m => m.ModDirectory));
        Assert.Equal(2, r.Scanned);
        Assert.True(r.FullScan);
    }

    [Fact]
    public void FirstRun_AutoTicksUpToTwo_NotThree()
    {
        SongMod("A");
        SongMod("B");
        var two = SongModScanner.Scan(mods.Root, List("A", "B"), null, CancellationToken.None);
        Assert.Equal(new[] { "A", "B" }, SongModScanner.AutoPick(two));

        SongMod("C");
        var three = SongModScanner.Scan(mods.Root, List("A", "B", "C"), null, CancellationToken.None);
        Assert.Empty(SongModScanner.AutoPick(three));
    }

    [Fact]
    public void MissingConfiguredMod_ReportedNotFound()
    {
        SongMod("Here");
        var r = SongModScanner.Scan(mods.Root, List("Here", "DeletedOnDisk"), new[] { "Here", "DeletedOnDisk", "NotInPenumbra" }, CancellationToken.None);
        Assert.Equal(new[] { "Here" }, r.SongMods.Select(m => m.ModDirectory));
        Assert.Equal(new[] { "DeletedOnDisk", "NotInPenumbra" }, r.NotFound);
    }

    [Fact] // [EDGE-playback-plugin-49]
    public async Task Cancellation_StopsBetweenMods()
    {
        SongMod("A");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SongModScanner.ScanAsync(mods.Root, List("A"), null, cts.Token));
    }
}
