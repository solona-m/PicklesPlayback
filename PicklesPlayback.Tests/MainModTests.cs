using System.Security;
using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class MainModResolverTests
{
    private static readonly Dictionary<string, string> List = new()
    {
        ["Gimme Mod"] = "Gimme Pickle's DJ Muzik", ["Other"] = "Other Muzik", ["Base"] = "Base Mod",
    };

    private static int Count(string dir) => dir switch { "Gimme Mod" => 10, "Other" => 20, _ => 0 };

    [Fact] // [AC-playback-plugin-17]
    public void RegistryInstalledAndInUse_IsFollowed_FromRegistry()
    {
        var r = MainModResolver.Resolve("Gimme Mod", List, new[] { "Other", "Gimme Mod" }, Count);
        Assert.Equal(new FollowedMod("Gimme Mod", "Gimme Pickle's DJ Muzik", MainModOrigin.Registry), r.Followed);
        Assert.Null(r.EditorNote);
    }

    [Fact] // [AC-playback-plugin-17]
    public void RegistryMatchedCaseInsensitively_UsesListSpelling()
    {
        var r = MainModResolver.Resolve("gimme MOD", List, new[] { "Gimme Mod" }, Count);
        Assert.Equal("Gimme Mod", r.Followed!.Directory);
        Assert.Equal(MainModOrigin.Registry, r.Followed.Origin);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-84]
    public void RegistryNotInstalled_FallsBackToMostSongs_NoteSaysNotInstalled()
    {
        var r = MainModResolver.Resolve("Gone", List, new[] { "Gimme Mod", "Other" }, Count);
        Assert.Equal(new FollowedMod("Other", "Other Muzik", MainModOrigin.MostSongs), r.Followed);
        Assert.Equal("Pickles Playlist Editor's DJ mod 'Gone' isn't installed in Penumbra.", r.EditorNote);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-94][EDGE-playback-plugin-93]
    public void RegistryNotAmongSongMods_FallsBackToMostSongs_NoteSaysNotASongMod()
    {
        var r = MainModResolver.Resolve("Base", List, new[] { "Gimme Mod" }, Count);
        Assert.Equal("Gimme Mod", r.Followed!.Directory);
        Assert.Equal(MainModOrigin.MostSongs, r.Followed.Origin);
        Assert.Equal("Pickles Playlist Editor's DJ mod 'Base' isn't one of your song mods.", r.EditorNote);
    }

    [Fact] // [AC-playback-plugin-17]
    public void MostSongs_TieGoesToFirstInOrder()
    {
        var r = MainModResolver.Resolve(null, List, new[] { "Other", "Gimme Mod" }, _ => 5);
        Assert.Equal("Other", r.Followed!.Directory);
        Assert.Null(r.EditorNote);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-91]
    public void NoRegistryNoSongMods_None()
    {
        Assert.Equal(new MainModResolution(null, null), MainModResolver.Resolve(null, List, Array.Empty<string>(), Count));
        Assert.Null(MainModResolver.Resolve("  ", null, new[] { "Base" }, Count).Followed); // a chosen mod with no songs isn't followed
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-32][EDGE-playback-plugin-93]
    public void DefaultFromRegistry_OnlyWhenInstalledWithSongs()
    {
        var withSongs = new[] { "Gimme Mod", "Other" };
        Assert.Equal("Gimme Mod", MainModResolver.DefaultFromRegistry("GIMME mod", List, withSongs));
        Assert.Null(MainModResolver.DefaultFromRegistry("Base", List, withSongs));   // installed, no songs
        Assert.Null(MainModResolver.DefaultFromRegistry("Gone", List, withSongs));   // not installed
        Assert.Null(MainModResolver.DefaultFromRegistry(null, List, withSongs));
        Assert.Null(MainModResolver.DefaultFromRegistry("Gimme Mod", null, withSongs));
    }
}

public class RegistryMainModSourceTests
{
    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-89]
    public void RequestsOnlyModName_FromScdConverterKey()
    {
        var calls = new List<(string, string)>();
        var src = new RegistryMainModSource(new FakeLog(), () => true, (k, v) => { calls.Add((k, v)); return " Gimme Mod "; });
        Assert.Equal("Gimme Mod", src.ReadModName());
        Assert.Equal(new[] { (@"SOFTWARE\ScdConverter", "ModName") }, calls);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-89]
    public void Source_NoEnumerationNoWritesNoOtherValues()
    {
        string c = Repo.Read("PicklesPlayback/Library/MainModSource.cs");
        Assert.Contains("writable: false", c);
        foreach (var bad in new[] { "GetValueNames", "SetValue", "CreateSubKey", "DeleteValue", "DeleteSubKey", "writable: true", "SoundCloud" })
            Assert.DoesNotContain(bad, c);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-86]
    public void NotWindows_NullWithoutReading()
    {
        int reads = 0;
        var src = new RegistryMainModSource(new FakeLog(), () => false, (_, _) => { reads++; return "Gimme Mod"; });
        Assert.Null(src.ReadModName());
        Assert.Equal(0, reads);
    }

    public static IEnumerable<object?[]> BadValues() => new[]
    {
        new object?[] { null }, new object?[] { "" }, new object?[] { "  " }, new object?[] { 42 },
        new object?[] { new SecurityException() }, new object?[] { new UnauthorizedAccessException() }, new object?[] { new IOException() },
        new object?[] { new InvalidOperationException() },
    };

    [Theory] // [AC-playback-plugin-17][EDGE-playback-plugin-86]
    [MemberData(nameof(BadValues))]
    public void MissingEmptyNonStringOrThrowing_Null(object? value)
    {
        var src = new RegistryMainModSource(new FakeLog(), () => true, (_, _) => value is Exception e ? throw e : value);
        Assert.Null(src.ReadModName());
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-86][EDGE-playback-plugin-89]
    public void OutcomeLoggedAtDebugOncePerChange_OnlyModName()
    {
        var log = new FakeLog();
        object? value = "Gimme Mod";
        var src = new RegistryMainModSource(log, () => true, (_, _) => value);
        for (int i = 0; i < 100; i++) src.ReadModName();
        Assert.Single(log.Lines);
        value = null;
        src.ReadModName();
        Assert.Equal(2, log.Lines.Count);
        Assert.All(log.Lines, l => Assert.Equal("Debug", l.Level));
        Assert.Contains("Gimme Mod", log.Lines[0].Text);
    }

    [Fact] // [AC-playback-plugin-17][EDGE-playback-plugin-103]
    public void OnlyMainModSourceTouchesTheRegistry()
    {
        string[] tokens = { "Microsoft.Win32", "Registry.", "RegistryKey", "RegistryHive", "RegistryView", "advapi32" };
        string root = Path.Combine(Repo.Root, "PicklesPlayback");
        foreach (var f in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (rel.StartsWith("obj/") || rel.StartsWith("bin/")) continue;
            string c = File.ReadAllText(f);
            if (rel == "Library/MainModSource.cs") { Assert.DoesNotContain("global using", c); continue; }
            foreach (var t in tokens) Assert.False(c.Contains(t), $"{rel} mentions {t}");
        }
        foreach (var f in Directory.GetFiles(Repo.Root, "*.*proj", SearchOption.AllDirectories)
                     .Concat(Directory.GetFiles(Repo.Root, "*.props", SearchOption.AllDirectories)))
        {
            if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            Assert.DoesNotContain("Microsoft.Win32", File.ReadAllText(f));
        }
    }
}
