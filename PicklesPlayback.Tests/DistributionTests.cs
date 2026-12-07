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

// [AC-playback-plugin-11]
public class WorkflowTests
{
    private static readonly string[] Releases = { ".github/workflows/testing-release.yml", ".github/workflows/release.yml" };

    [Fact]
    public void TestWorkflow_ReadOnly_NoSecrets_NoRelease()
    {
        string y = Repo.Read(".github/workflows/test.yml").Replace("
", "
");
        Assert.Contains("permissions:
  contents: read", y);
        Assert.DoesNotContain("secrets.", y);
        Assert.DoesNotContain("action-gh-release", y);
        Assert.DoesNotContain("tags:", y);
        Assert.Contains("branches: [ test, main ]", y);
        Assert.Contains("--filter \"Speed!=Slow\"", y);
    }

    [Theory]
    [InlineData(".github/workflows/testing-release.yml", "'testing-*'", "true", "false")]
    [InlineData(".github/workflows/release.yml", "'v*'", "false", "true")]
    public void ReleaseWorkflows_Tags_Latest_PackageCheck(string file, string tag, string prerelease, string latest)
    {
        string y = Repo.Read(file).Replace("
", "
");
        Assert.Contains($"tags:
      - {tag}", y);
        Assert.Contains("permissions:
  contents: write", y);
        Assert.Contains("GITHUB_TOKEN: ${{ secrets.GITHUB_TOKEN }}", y);
        Assert.Contains($"make_latest: {latest}", y);
        Assert.Contains("generate_release_notes: false", y);
        Assert.Contains("body: ${{ env.Changelog }}", y);
        Assert.Contains("check-package.ps1", y);
        Assert.Contains("persist-credentials: false", y);
        Assert.Contains("plugin  = \"PicklesPlayback\"", y);
        if (prerelease == "true") Assert.DoesNotContain("prerelease: false", y);
        else Assert.DoesNotContain("prerelease: true", y);
        Assert.Contains($"prerelease: {prerelease}", y);
    }

    [Fact]
    public void TestingTag_ShapeChecked()
    {
        Assert.Contains("^testing-[0-9]{1,10}$", Repo.Read(".github/workflows/testing-release.yml"));
    }

    [Fact]
    public void StableRelease_AnnotatedTagOnMain_MatchingVersion()
    {
        string y = Repo.Read(".github/workflows/release.yml");
        Assert.Contains("git merge-base --is-ancestor", y);
        Assert.Contains("lightweight tag", y);
        Assert.Contains("-ne \"v$version\"", y);
    }

    [Fact]
    public void AllActions_PinnedToShas()
    {
        foreach (var f in Releases.Append(".github/workflows/test.yml"))
        foreach (Match m in Regex.Matches(Repo.Read(f), @"uses:\s*(\S+)"))
            Assert.Matches(@"@[0-9a-f]{40}$", m.Groups[1].Value);
    }

    [Fact] // the version comes from the commit count: a shallow clone would undercount
    public void Workflows_FullHistory()
    {
        foreach (var f in Releases.Append(".github/workflows/test.yml"))
            Assert.Contains("fetch-depth: 0", Repo.Read(f));
    }
}

public class PluginManifestTests
{
    [Fact] // [AC-playback-plugin-11]
    public void Csproj_ManifestFields()
    {
        string c = Repo.Read("PicklesPlayback/PicklesPlayback.csproj");
        Assert.Contains("<DalamudApiLevel>15</DalamudApiLevel>", c);
        Assert.Contains("<AssemblyName>PicklesPlayback</AssemblyName>", c);
        Assert.Contains("Pickles Playback", c);
        Assert.Contains("<RepoUrl>https://github.com/solona-m/PicklesPlayback</RepoUrl>", c);
        Assert.Contains("https://raw.githubusercontent.com/solona-m/PicklesPlayback/test/PicklesPlayback/images/icon.png", c);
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
        string slnx = Repo.Read("PicklesPlayback.slnx").Replace('\', '/');
        Assert.Contains("PicklesPlayback/PicklesPlayback.csproj", slnx);
        Assert.Contains("PicklesPlayback.Tests/PicklesPlayback.Tests.csproj", slnx);
    }
}

public class ReadmeTests
{
    [Fact]
    public void Readme_CoversUsageLimitsAndReleases()
    {
        string r = Repo.Read("README.md");
        foreach (var s in new[] { "/pickles", "Penumbra", "No pause or seek", "testing-<n>", "v<version>", "PLUGINS_REPO_TOKEN", "(00:03:04)", "MIT" })
            Assert.Contains(s, r);
        Assert.True(File.Exists(Path.Combine(Repo.Root, "LICENSE")));
    }
}

[Trait("Speed", "Slow")]
public class PackageCheckScriptTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("pp-pkg-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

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

    private static (int Code, string Err) Run(string zip, string version, string changelog = "", string max = "4MB")
    {
        string script = Path.Combine(Repo.Root, "tools", "check-package.ps1");
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                                  $"& '{script}' -Zip '{zip}' -Version '{version}' -Changelog '{changelog}' -MaxBytes {max}; exit $LASTEXITCODE" })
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

    [Fact]
    public void Oversize_Fails() => Assert.Contains("size", Run(Zip(padBytes: 3000), "2612.1.0.0", max: "1000").Err);
}
