using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate;

public class UrlRedactionTests
{
    [Fact] // [AC-dj-mod-autoupdate-12] [EDGE-dj-mod-autoupdate-40]
    public void LogsHostOnly()
    {
        Assert.Equal("https://dl.example.test", UrlRedaction.Host("https://dl.example.test/u/abc123/channel.json"));
        Assert.Equal("https://dl.example.test/…", UrlRedaction.Masked("https://dl.example.test/u/abc123/channel.json"));
        Assert.DoesNotContain("abc123", UrlRedaction.Masked("https://dl.example.test/u/abc123/channel.json?k=abc123"));
    }
}

public class UpdateProblemTests
{
    [Fact] // [AC-dj-mod-autoupdate-12] [EDGE-dj-mod-autoupdate-59]
    public void ExceptionsMapToCodes_NoRawText()
    {
        Assert.Equal(UpdateProblem.Network, UpdateProblems.From(new HttpRequestException("GET https://x.test/u/secret/channel.json")));
        Assert.Equal(UpdateProblem.NotFound,
            UpdateProblems.From(new HttpRequestException("https://x.test/u/secret/a", null, System.Net.HttpStatusCode.NotFound)));
        Assert.Equal(UpdateProblem.Network, UpdateProblems.From(new UriFormatException("https://x.test/u/secret")));
        Assert.Equal(UpdateProblem.Timeout, UpdateProblems.From(new TaskCanceledException()));
        // status text is chosen by code, never from the exception
        Assert.DoesNotContain("secret", UpdateProblems.From(new IOException("E:/x/u/secret")).ToString());
    }
}

public sealed class FingerprinterTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "cu-fp-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [Fact] // [EDGE-dj-mod-autoupdate-69]
    public void SkipsCuFiles()
    {
        Directory.CreateDirectory(Path.Combine(dir, "a"));
        File.WriteAllText(Path.Combine(dir, "a", "x.avfx"), "x");
        File.WriteAllText(Path.Combine(dir, "a", "x.avfx.cu-new"), "y");
        File.WriteAllText(Path.Combine(dir, "a", "x.avfx.cu-old"), "z");
        File.WriteAllText(Path.Combine(dir, "meta.json"), "{}");
        var scan = new Fingerprinter().Scan(dir, CancellationToken.None);
        Assert.Equal(["a/x.avfx"], scan.Keys.ToList());
    }
}

/// <summary>Cue-cumber's repo is public: no update link, key-like path or private host may be committed.</summary>
public class PublicRepoHygieneTests
{
    private static readonly string[] AllowedHosts =
    [
        "github.com", "raw.githubusercontent.com", "dl.example.test", "other.example.test", "elsewhere.example.test",
        "pickledj.download",   // the built-in public update channel; never a /u/ key path
        "x.test", "a.test", "evil.test",
        "learn.microsoft.com", "goatcorp.github.io", "kamori.goats.dev", "www.nuget.org", "api.nuget.org", "aka.ms", "json.schemastore.org",
        "dalamud.dev", "xivmodarchive.com", "www.xivmodarchive.com", "penumbra.dev", "discord.gg", "ko-fi.com", "keepachangelog.com", "semver.org",
    ];

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, ".git")) && !File.Exists(Path.Combine(d.FullName, ".git"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact] // [AC-dj-mod-autoupdate-12]
    public void NoUpdateUrlsInRepo()
    {
        var root = RepoRoot();
        var keyPath = new System.Text.RegularExpressions.Regex(@"/u/[A-Za-z0-9_-]{8,}/");
        var host = new System.Text.RegularExpressions.Regex(@"https://(?:[^/@\s""]+@)?([A-Za-z0-9.-]+)");
        var bad = new List<string>();
        foreach (var f in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (rel.StartsWith(".git/", StringComparison.Ordinal) || rel.Contains("/bin/", StringComparison.Ordinal) || rel.Contains("/obj/", StringComparison.Ordinal)
                || rel == "AGENTS.md" || !(rel.EndsWith(".cs") || rel.EndsWith(".md") || rel.EndsWith(".json") || rel.EndsWith(".yml"))) continue;
            var text = File.ReadAllText(f);
            if (keyPath.IsMatch(text) && !rel.EndsWith("Tests.cs", StringComparison.Ordinal)) bad.Add(rel + ": key-like /u/ path");
            if (rel.Contains("ModUpdate", StringComparison.Ordinal) || rel.Contains("mod-update", StringComparison.Ordinal) || rel.Contains("0002-dj-mod", StringComparison.Ordinal))
                foreach (System.Text.RegularExpressions.Match m in host.Matches(text))
                    if (!AllowedHosts.Contains(m.Groups[1].Value.TrimEnd('.'))) bad.Add(rel + ": " + m.Groups[1].Value);
        }
        Assert.Empty(bad);
    }
}
