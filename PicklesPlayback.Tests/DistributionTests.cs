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

    public static string Workflows() => Path.Combine(Root, ".github", "workflows");
}

public class PluginManifestTests
{
    [Fact] // [AC-playback-plugin-16][EDGE-playback-plugin-68][AC-playback-plugin-11][EDGE-playback-plugin-116][AC-cue-cumber-main-channel-1][AC-cue-cumber-main-channel-3]
    public void Csproj_ManifestFields()
    {
        string c = Repo.Read("PicklesPlayback/PicklesPlayback.csproj");
        Assert.Contains("<DalamudApiLevel>15</DalamudApiLevel>", c);
        Assert.Contains("<AssemblyName>PicklesPlayback</AssemblyName>", c);
        Assert.Contains("Cue-cumber", c);
        Assert.Contains("<RepoUrl>https://github.com/solona-m/PicklesPlayback</RepoUrl>", c);   // [AC-cue-cumber-main-channel-3]
        Assert.Contains("<IconUrl>https://dl.solona.info/cue-cumber/icon.png</IconUrl>", c);    // [AC-cue-cumber-main-channel-1]
        Assert.DoesNotContain("unlisted-plugins", c);
        Assert.DoesNotContain("raw.githubusercontent.com", c);   // the listing's icon goes through the mirror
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

    [Fact] // [AC-cue-cumber-main-channel-8]
    public void BuildNumber_Is25() => Assert.Equal(25, Plugin.BuildNumber);

    [Fact]
    public void Solution_ListsBothProjects()
    {
        string slnx = Repo.Read("PicklesPlayback.slnx").Replace('\\', '/');
        Assert.Contains("PicklesPlayback/PicklesPlayback.csproj", slnx);
        Assert.Contains("PicklesPlayback.Tests/PicklesPlayback.Tests.csproj", slnx);
    }
}

public class VersionTests
{
    [Fact] // [AC-cue-cumber-main-channel-8][EDGE-cue-cumber-main-channel-21]
    public void Built_version_is_above_the_last_unlisted_build() =>
        Assert.True(typeof(Plugin).Assembly.GetName().Version > new Version(2612, 118, 0, 0), typeof(Plugin).Assembly.GetName().Version?.ToString());
}

public class GitignoreTests
{
    [Fact] // [EDGE-cue-cumber-main-channel-6]
    public void Ci_scratch_files_are_ignored()
    {
        foreach (var path in new[] { "dalamud.zip", "dalamud_dist/x", "latest.zip", "PicklesPlayback.Tests/TestResults/x" })
            Assert.True(CheckIgnore(path), path + " should be ignored");
        Assert.False(CheckIgnore("PicklesPlayback/images/icon.png"));
    }

    private static bool CheckIgnore(string path)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = Repo.Root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "check-ignore", "-q", "--no-index", path }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode is 0 or 1, $"git check-ignore failed ({p.ExitCode}) for {path}");
        return p.ExitCode == 0;
    }
}

public class ReadmeTests
{
    [Fact] // [AC-playback-plugin-16][AC-playback-plugin-3][AC-playback-plugin-20][EDGE-playback-plugin-46][EDGE-playback-plugin-82][EDGE-playback-plugin-88]
    public void Readme_CoversUsageLimitsAndPublishing()
    {
        string r = Repo.Read("README.md");
        foreach (var s in new[] { "/pickles", "Penumbra", "No pause.", "check-package.ps1", "(00:03:04)", "MIT", "temporary setting",
                                  "git status --porcelain", "full test suite", "--filter",
                                  "Pickles Playlist Editor", "Look for song mods again", "re-read along with it",
                                  "folder", "Drag", "header", "Right-click", "Queue next", "Filter compatible", "emote", "Autoplay delay",
                                  "it replaces any emote you're doing", "cut short" })
            Assert.Contains(s, r);
        Assert.DoesNotContain("-AllowDirty", r); // the escape hatch is for the script's own tests
        Assert.DoesNotContain("publish-plugin.sh", r);
        Assert.Contains("Filter by\n  name, artist, BPM range or Camelot key", r.Replace("\r\n", "\n"));   // no playlist filter
        Assert.True(File.Exists(Path.Combine(Repo.Root, "LICENSE")));
    }

    [Fact] // [AC-song-seek-8]
    public void Readme_DescribesSeekAndHiddenTemporaryMod()
    {
        string r = System.Text.RegularExpressions.Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        Assert.DoesNotContain("No pause or seek", r);
        Assert.DoesNotContain("it can't be dragged", r);
        foreach (var s in new[] { "Seeking (click or drag the progress bar in the full window", "the mini player's bar only shows where the song is",
                                  "lands a little before the point: usually under a second, a few seconds in some songs", "A jump under a second in restarts the song",
                                  "adds a hidden Cue-cumber temporary mod", "never in the mod",
                                  "It ends at the next song, at Stop (or `/pickles stop`, or Play, after the queue stopped with the window closed), or when Cue-cumber unloads." })
            Assert.Contains(s, r);
    }

    [Fact] // [AC-dances-vfx-notice-10]
    public void Readme_MentionsCueNotice()
    {
        string r = System.Text.RegularExpressions.Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        Assert.Contains("a strip at the top of the window points to the Dances & VFX panel", r);
        Assert.Contains("open Settings, and it doesn't come back", r);
    }

    [Fact] // [AC-dances-vfx-16][EDGE-dances-vfx-78]
    public void Readme_DocumentsDancesAndVfx()
    {
        string r = System.Text.RegularExpressions.Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        foreach (var s in new[] { "**Dances & VFX**", "never ticks one for you", "Dance, VFX or Leave alone", "No change · Red (from #1)",
                                  "Esc closes the panel first", "Drag a dance or VFX row by its grip", "Show changes", "Copy cue", "Paste cue",
                                  "as temporary settings", "Apply now", "the song starts again", "take dances and VFX back to your saved settings", "That includes the dances and VFX Cue-cumber set",
                                  "Saved queues keep their songs' changes",
                                  "never turn a song mod on or off", "without an Off option", "stay in the queue but do nothing",
                                  "Older Cue-cumber builds drop the changes", "only checked among the mods ticked",
                                  "replaces a temporary setting you or another plugin had on that mod", "isn't restored when you press Stop or Cue-cumber unloads", "once your character is back, Stop puts dances and VFX back as they were before Play, without a redraw", "Stop while the window waits for your character, dances and VFX stay as the last song set them", "whether dances and VFX go back at Stop's redraw", "Apply now does nothing",
                                  "Not yet checked in game", "people synced to you" })
            Assert.Contains(s, r);
        foreach (var s in new[] { "both can be turned off", "When the set stops, dances and VFX go back to how they were before Play" })
            Assert.DoesNotContain(s, r);   // the retired restore-on-Stop setting
    }

    [Fact] // [AC-cue-cumber-main-channel-5]
    public void Readme_TellsPlayersHowToInstallAndSwitch()
    {
        string r = Repo.Read("README.md").Replace("\r\n", "\n");
        foreach (var s in new[] { "https://dl.solona.info/repo.json", "### Moving from Solona's private repository", "uninstall Cue-cumber",
                                  "Don't pick Dalamud's option to delete its data", "settings and saved queues are kept", "no further updates",
                                  "git tag -a v<AssemblyVersion>", "`main`", "PLUGINS_REPO_TOKEN", "testing-<n>" })
            Assert.Contains(s, r);
    }

    [Fact] // [EDGE-cue-cumber-main-channel-31]
    public void Readme_HasNoUnlistedPath()
    {
        string r = Repo.Read("README.md");
        Assert.DoesNotContain("/u/", r);
        Assert.DoesNotContain("unlisted-plugins", r);
        Assert.DoesNotMatch("[0-9a-f]{32}", r);
    }

    [Fact] // [EDGE-cue-cumber-main-channel-12]
    public void Readme_LinksAreAbsolute()
    {
        // The mirror renders the README at /cue-cumber, where a relative link would resolve against the wrong repo.
        // Inline links (with or without a title or angle brackets), reference definitions, and HTML href/src.
        string r = Repo.Read("README.md");
        var targets = Regex.Matches(r, @"\]\(\s*<?([^)\s>]+)").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(r, @"(?m)^\s*\[[^\]]+\]:\s*<?([^\s>]+)").Select(m => m.Groups[1].Value))
            .Concat(Regex.Matches(r, @"(?:href|src)\s*=\s*[""']([^""']+)").Select(m => m.Groups[1].Value))
            .ToList();
        Assert.NotEmpty(targets);
        foreach (var t in targets)
            Assert.True(t.StartsWith("http") || t.StartsWith('#'), t);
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

    private string Zip(string? internalName = "PicklesPlayback", string version = "2612.1.0.0", string? changelog = null, bool dll = true, int padBytes = 0, bool licence = true,
                       bool notices = true, string? extra = null, string? inDll = null)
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
        if (dll) using (var s = z.CreateEntry("PicklesPlayback.dll", CompressionLevel.NoCompression).Open()) s.Write([.. new byte[16 + padBytes], .. System.Text.Encoding.UTF8.GetBytes(inDll ?? "")]);
        if (licence) using (var w = new StreamWriter(z.CreateEntry("Fredoka-OFL.txt").Open())) w.Write("SIL OPEN FONT LICENSE Version 1.1");
        if (notices) using (var w = new StreamWriter(z.CreateEntry("THIRD-PARTY-NOTICES.txt").Open())) w.Write("NVorbis MIT License; NAudio MIT License");
        foreach (var name in new[] { "NVorbis.dll", "NAudio.Core.dll", "NAudio.WinMM.dll" })
            using (var s = z.CreateEntry(name).Open()) s.Write(new byte[8]);
        if (extra != null) using (var s = z.CreateEntry(extra).Open()) s.Write(new byte[8]);
        return path;
    }

    /// <summary>Runs the script the way a person or Windows PowerShell 5.1 would, with <c>-File</c> and no <c>-RepoRoot</c>.</summary>
    private static (int Code, string Err) RunFile(string script, string zip, string version)
    {
        var psi = new ProcessStartInfo("powershell.exe") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Zip", zip, "-Version", version, "-MaxBytes", "4194304" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, err);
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

    [Fact] // [AC-qa-harness-1]
    public void HarnessDll_Fails_NamingTheHarness()
    {
        var (code, err) = Run(Zip(inDll: "\0QaHarness\0"), "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains("qa harness", err);
    }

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

    [Fact] // [AC-title-scroller-10]
    public void MissingFontLicence_Fails_NamingLicence()
    {
        var (code, err) = Run(Zip(licence: false), "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains("licence", err);
    }

    [Fact] // [AC-headphone-mode-10]
    public void MissingThirdPartyNotices_Fails_NamingLicence()
    {
        var (code, err) = Run(Zip(notices: false), "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains("licence", err);
        Assert.Contains("THIRD-PARTY-NOTICES.txt", err);
    }

    [Theory] // [AC-headphone-mode-10][EDGE-headphone-mode-32]
    [InlineData("System.Memory.dll")]
    [InlineData("Microsoft.Win32.Registry.dll")]
    [InlineData("NVorbis.xml")]
    [InlineData("NAudio.Core.xml")]
    public void StrayFile_Fails_NamingStrayFiles(string name)
    {
        var (code, err) = Run(Zip(extra: name), "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains("stray files", err);
        Assert.Contains(name, err);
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

    [Fact] // [EDGE-cue-cumber-main-channel-7]
    public void CleanTree_Passes_WithoutRepoRoot_UnderWindowsPowerShell()
    {
        string repo = Path.Combine(dir, "clean");
        Directory.CreateDirectory(Path.Combine(repo, "tools"));
        string script = Path.Combine(repo, "tools", "check-package.ps1");
        File.Copy(Path.Combine(Repo.Root, "tools", "check-package.ps1"), script);
        Git(repo, "init", "-q");
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        string zip = Zip();   // outside the repo, so the tree stays clean
        var (code, err) = RunFile(script, zip, "2612.1.0.0");
        Assert.True(code == 0, err);
        File.WriteAllText(Path.Combine(repo, "new.txt"), "x");
        var (dirtyCode, dirtyErr) = RunFile(script, zip, "2612.1.0.0");
        Assert.Equal(1, dirtyCode);
        Assert.Contains("clean", dirtyErr);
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
