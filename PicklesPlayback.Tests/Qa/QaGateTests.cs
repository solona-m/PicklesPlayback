using System.Diagnostics;
using System.Text.RegularExpressions;
using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

/// <summary>The harness stays out of every normal build, and a build that has it saves nothing.</summary>
public class QaGateTests
{
    [Fact] // [AC-qa-harness-1]
    public void DefaultBuild_HasNoHarness_AndTheProjectOnlyAddsItOnRequest()
    {
        var plugin = typeof(Plugin).Assembly;
        Assert.DoesNotContain(plugin.GetTypes(), t => t.Namespace?.StartsWith("PicklesPlayback.Qa", StringComparison.Ordinal) == true);
        Assert.False(QaInstall.IsHarness(plugin.Location));

        string project = Repo.Read("PicklesPlayback/PicklesPlayback.csproj").Replace("\r\n", "\n");
        var gated = Regex.Matches(project, @"<(PropertyGroup|ItemGroup) Condition=""'\$\(QaHarness\)' == 'true'"">.*?</\1>", RegexOptions.Singleline);
        string rest = gated.Aggregate(project, (t, m) => t.Replace(m.Value, ""));
        string inside = string.Concat(gated.Select(m => m.Value));
        foreach (var part in new[] { "QA_HARNESS", @"tools\qa", @"bin\qa\", @"obj\qa\" }) Assert.Contains(part, inside);
        Assert.DoesNotContain("QA_HARNESS", rest);
        Assert.DoesNotContain(@"tools\qa", rest);
        Assert.DoesNotContain("<QaHarness>", project);   // never turned on by the project itself
        foreach (var f in Directory.GetFiles(Path.Combine(Repo.Root, ".github", "workflows"))) Assert.DoesNotContain("QaHarness", File.ReadAllText(f));
    }

    [Fact] // [AC-qa-harness-4]
    public void HarnessBuild_NeverSaves_AndNeverUpdatesTheDjMod()
    {
        string src = Repo.Read("PicklesPlayback/Plugin.cs").Replace("\r\n", "\n");
        Assert.Single(Regex.Matches(src, @"SavePluginConfig\("));
        string without = Regex.Replace(src, @"#if !QA_HARNESS\n.*?#endif\n", "", RegexOptions.Singleline);   // what a harness build compiles
        foreach (var gone in new[] { "SavePluginConfig(", "modUpdater.Start()", "modUpdater.Tick()" }) Assert.DoesNotContain(gone, without);
        string only = string.Concat(Regex.Matches(src, @"#if QA_HARNESS\n(.*?)#endif\n", RegexOptions.Singleline).Select(m => m.Groups[1].Value));
        foreach (var off in new[] { "config.ModUpdateAuto = false;", "config.RenewPlayerSyncToken = false;", "new Qa.QaHarness(", "qa?.Dispose();" }) Assert.Contains(off, only);
        foreach (var f in Directory.GetFiles(Path.Combine(Repo.Root, "PicklesPlayback"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && Path.GetFileName(f) != "Plugin.cs"))
            Assert.DoesNotContain("SavePluginConfig(", File.ReadAllText(f));
    }

    [Fact] // [AC-qa-harness-9][AC-qa-harness-screenshot-6]
    public void Doc_HasTheCommandsAndTheSharingRules()
    {
        string doc = Repo.Read("docs/qa-harness.md");
        string cli = Repo.Read("tools/qa/Cli/Program.cs");
        var commands = Regex.Matches(cli, @"case ""([a-z-]+)""|or ""([a-z-]+)""").Select(m => m.Groups[1].Value + m.Groups[2].Value).Where(c => cli.Contains("case \"" + c) || c is "state" or "sound" or "queue-clear" or "next" or "prev" or "stop" or "restore").Distinct().ToList();
        Assert.True(commands.Count >= 20, string.Join(",", commands));
        foreach (var c in commands) Assert.Contains(c, doc);
        foreach (var rule in new[] { "Always `release`", "--user-said-ok", "user-playing", "Don't build or run tests in the checkout the game loads from", "saved", "Never commit or post reports or screenshots", "moreBelow", "Not in the picture" })
            Assert.Contains(rule, doc);
        foreach (var f in Directory.GetFiles(Path.Combine(Repo.Root, "tools", "qa"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\")).Append(Path.Combine(Repo.Root, "docs", "qa-harness.md")))
            Assert.DoesNotMatch(@"[A-Za-z]:\\(Users|repos|orca)", File.ReadAllText(f));
    }

    [Fact] // [AC-qa-harness-1][AC-qa-harness-3]
    [Trait("Speed", "Slow")]
    public void HarnessBuild_LandsInItsOwnFolder_WithTheHarnessIn()
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Repo.Root, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "build", "PicklesPlayback/PicklesPlayback.csproj", "-c", "Release", "-p:QaHarness=true", "-nologo", "-v", "q" }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, output);
        string folder = Path.Combine(Repo.Root, "PicklesPlayback", "bin", "qa", "Release", "win-x64");
        Assert.True(QaInstall.IsHarness(Path.Combine(folder, QaInstall.MainDll)));
        Assert.False(QaInstall.IsHarness(typeof(Plugin).Assembly.Location));
    }
}
