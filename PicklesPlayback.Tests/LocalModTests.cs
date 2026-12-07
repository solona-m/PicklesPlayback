using PicklesPlayback.Library;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>
/// Reads a real song mod when PICKLES_MOD_ROOT (Penumbra's mod folder) and PICKLES_MOD_DIR (the mod's folder name)
/// are set; otherwise does nothing. Never hard-codes a local path.
/// </summary>
public class LocalModTests
{
    [Fact] // [AC-playback-plugin-2]
    public void RealSongMod_ParsesEverySong_WhenConfigured()
    {
        string? root = Environment.GetEnvironmentVariable("PICKLES_MOD_ROOT");
        string? dir = Environment.GetEnvironmentVariable("PICKLES_MOD_DIR");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(dir)) return;

        var r = ModReader.Read(root, dir, CancellationToken.None);
        Assert.True(r.Found);
        Assert.Empty(r.Problems);
        var lib = new SongLibrary(new[] { r });
        Assert.NotEmpty(lib.Songs);
        int withLength = lib.Songs.Count(s => s.Parsed.Length != null);
        int withKey = lib.Songs.Count(s => s.Parsed.CamelotCode != null);
        Console.WriteLine($"songs={lib.Songs.Count} groups={lib.Groups.Count} length={withLength} key={withKey} " +
                          $"duplicates={lib.Songs.Count(s => s.Flags.HasFlag(SongFlag.DuplicateName))} noOff={lib.GroupsWithoutOff.Count}");
        Assert.True(withLength > lib.Songs.Count * 0.9);
    }
}
