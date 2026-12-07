using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace PicklesPlayback.Tests;

internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PicklesPlayback.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    public static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));
}

// [AC-playback-plugin-16] Private plugin: shipped from the owner's machine via unlisted-plugins, never by CI.
public class DistributionPolicyTests
{
    [Fact] // [AC-playback-plugin-16][EDGE-playback-plugin-77]
    public void NoWorkflowPublishes()
    {
        string dir = Path.Combine(Repo.Root, ".github", "workflows");
        Assert.Empty(Directory.Exists(dir) ? Directory.GetFiles(dir, "*.y*ml") : Array.Empty<string>());
    }
}

public class PluginManifestTests
{
    [Fact] // [AC-playback-plugin-16][EDGE-playback-plugin-68][AC-playback-plugin-11][EDGE-playback-plugin-116]
    public void Csproj_ManifestFields()
    {
        string c = Repo.Read("PicklesPlayback/PicklesPlayback.csproj");
        Assert.Contains("<DalamudApiLevel>15</DalamudApiLevel>", c);
        Assert.Contains("<AssemblyName>PicklesPlayback</AssemblyName>", c);
        Assert.Contains("Cue-cumber", c);
        Assert.Contains("<RepoUrl>https://github.com/solona-m/unlisted-plugins</RepoUrl>", c);
        Assert.DoesNotContain("raw.githubusercontent.com", c);   // a private repo's raw files aren't public
        Assert.DoesNotContain("<IconUrl>", c);
        Assert.Contains("Penumbra", c);
        Assert.Contains("/pickles", c);
        Assert.True(File.Exists(Path.Combine(Repo.Root, "PicklesPlayback", "images", "icon.png")));
    }

    [Fact]
    public void SdkPinnedInGlobalJson()
    {
        Assert.Contains("\"Dalamud.NET.Sdk\": \"15.0.0\"", Repo.Read("global.json"));
        Assert.Contains("<Import Project=\"Sdk.props\" Sdk=\"Dalamud.NET.Sdk\" />", Repo.Read("PicklesPlayback/PicklesPlayback.csproj"));
    }

    [Fact]
    public void BuildNumber_Positive_TitleCarriesIt()
    {
        Assert.True(Plugin.BuildNumber >= 1);
        Assert.Contains("###PicklesPlaybackMain", Repo.Read("PicklesPlayback/Gui/MainWindow.cs"));
    }

    [Fact]
    public void Solution_ListsBothProjects()
    {
        string slnx = Repo.Read("PicklesPlayback.slnx").Replace('\\', '/');
        Assert.Contains("PicklesPlayback/PicklesPlayback.csproj", slnx);
        Assert.Contains("PicklesPlayback.Tests/PicklesPlayback.Tests.csproj", slnx);
    }
}

public class ReadmeTests
{
    [Fact] // [AC-playback-plugin-16][AC-playback-plugin-3][AC-playback-plugin-20][EDGE-playback-plugin-46][EDGE-playback-plugin-82][EDGE-playback-plugin-88]
    public void Readme_CoversUsageLimitsAndPublishing()
    {
        string r = Repo.Read("README.md");
        foreach (var s in new[] { "/pickles", "Penumbra", "No pause or seek", "publish-plugin.sh", "check-package.ps1", "(00:03:04)", "MIT", "temporary setting",
                                  "git status --porcelain", "full test suite", "--filter",
                                  "Pickles Playlist Editor", "Look for song mods again", "re-read along with it",
                                  "folder", "Drag", "header", "Right-click", "Queue next", "Filter compatible", "emote", "Autoplay delay",
                                  "it replaces any emote you're doing", "cut short" })
            Assert.Contains(s, r);
        Assert.DoesNotContain("-AllowDirty", r); // the escape hatch is for the script's own tests
        Assert.Contains("Filter by\n  name, artist, BPM range or Camelot key", r.Replace("\r\n", "\n"));   // no playlist filter
        Assert.True(File.Exists(Path.Combine(Repo.Root, "LICENSE")));
    }
}

[Trait("Speed", "Slow")]
public class PackageCheckScriptTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("pp-pkg-").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git objects are read-only
        Directory.Delete(dir, true);
    }

    private string Zip(string? internalName = "PicklesPlayback", string version = "2612.1.0.0", string? changelog = null, bool dll = true, int padBytes = 0)
    {
        string path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".zip");
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        if (internalName != null)
        {
            var manifest = new Dictionary<string, object?> { ["InternalName"] = internalName, ["AssemblyVersion"] = version };
            if (changelog != null) manifest["Changelog"] = changelog;
            using var w = new StreamWriter(z.CreateEntry("PicklesPlayback.json").Open());
            w.Write(JsonSerializer.Serialize(manifest));
        }
        if (dll) using (var s = z.CreateEntry("PicklesPlayback.dll", CompressionLevel.NoCompression).Open()) s.Write(new byte[16 + padBytes]);
        return path;
    }

    private static (int Code, string Err) Run(string zip, string version, string changelog = "", string max = "4MB",
                                              string? script = null, bool allowDirty = true)
    {
        script ??= Path.Combine(Repo.Root, "tools", "check-package.ps1");
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                                  $"& '{script}' -Zip '{zip}' -Version '{version}' -Changelog '{changelog}' -MaxBytes {max} "
                                  + (allowDirty ? "-AllowDirty" : "") + "; exit $LASTEXITCODE" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, err);
    }

    [Fact]
    public void Good_Passes() => Assert.Equal(0, Run(Zip(), "2612.1.0.0").Code);

    [Fact]
    public void Changelog_MustMatch()
    {
        Assert.Equal(0, Run(Zip(changelog: "Fixes"), "2612.1.0.0", "Fixes").Code);
        var (code, err) = Run(Zip(changelog: "Old"), "2612.1.0.0", "Fixes");
        Assert.Equal(1, code);
        Assert.Contains("Changelog", err);
    }

    [Theory]
    [InlineData("Other", "2612.1.0.0", true, "InternalName")]
    [InlineData("PicklesPlayback", "2612.9.0.0", true, "AssemblyVersion")]
    [InlineData("PicklesPlayback", "2612.1.0.0", false, "PicklesPlayback.dll")]
    [InlineData(null, "2612.1.0.0", true, "PicklesPlayback.json")]
    public void Bad_Fails_NamingTheCheck(string? name, string version, bool dll, string check)
    {
        var (code, err) = Run(Zip(name, version, dll: dll), "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains(check, err);
    }

    [Fact] // [AC-playback-plugin-16][EDGE-playback-plugin-82]
    public void DirtyTree_Fails_UnlessAllowDirty()
    {
        string repo = Path.Combine(dir, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "tools"));
        string script = Path.Combine(repo, "tools", "check-package.ps1");
        File.Copy(Path.Combine(Repo.Root, "tools", "check-package.ps1"), script);
        Git(repo, "init", "-q");
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        File.WriteAllText(Path.Combine(repo, "new.txt"), "x");
        var (code, err) = Run(Zip(), "2612.1.0.0", script: script, allowDirty: false);
        Assert.Equal(1, code);
        Assert.Contains("clean", err);
        Assert.Equal(0, Run(Zip(), "2612.1.0.0", script: script, allowDirty: true).Code);
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "file");
        Assert.Equal(0, Run(Zip(), "2612.1.0.0", script: script, allowDirty: false).Code);
    }

    private static void Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void Oversize_Fails() => Assert.Contains("size", Run(Zip(padBytes: 3000), "2612.1.0.0", max: "1000").Err);
}
