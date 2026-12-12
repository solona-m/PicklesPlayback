using System.Security.Cryptography;
using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The bundled Fredoka font: pinned bytes, its licence beside it, the recorded command and the README credit.</summary>
public class TitleVfxFontAssetTests
{
    private const string FontSha = "2663f28819e41dab4dc7c62dd7526982a024ba443dd3fc87535d955cf44e4cce";
    private const string LicenceSha = "5c9e7eee5c6b25f4b05b8d53b2e470ea4962f9ced742d044a98f7d95d1375bab";

    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    private static string RepoFile(params string[] parts) => Path.Combine([PlayEmoteTests.SourceRoot(), "..", .. parts]);

    [Fact] // [AC-title-scroller-10]
    public void Font_EmbeddedBytesPinned_LicenceBesideIt()
    {
        var font = TitleVfxTuning.ReadResource("PicklesPlayback.TitleVfx.Fonts.Fredoka-SemiBold.ttf");
        Assert.Equal(50_104, font.Length);
        Assert.Equal(FontSha, Sha(font));
        Assert.Equal(LicenceSha, Sha(File.ReadAllBytes(RepoFile("PicklesPlayback", "TitleVfx", "Fonts", "OFL.txt"))));
        Assert.Contains("<None Include=\"TitleVfx\\Fonts\\OFL.txt\" Link=\"Fredoka-OFL.txt\" CopyToOutputDirectory=\"PreserveNewest\" />",
                        File.ReadAllText(RepoFile("PicklesPlayback", "PicklesPlayback.csproj")));
    }

    [Fact] // [AC-title-scroller-10]
    public void MakeFont_RunsRecordedCliAsSubprocess()
    {
        string script = File.ReadAllText(RepoFile("tools", "title-vfx", "make_font.py"));
        Assert.Contains("INSTANCER_ARGS = [\"-I\", \"-m\", \"fontTools.varLib.instancer\", \"{src}\", \"wght=600\", \"wdth=100\",", script);
        Assert.Contains("\"--update-name-table\", \"--no-recalc-timestamp\", \"-o\", \"{out}\"]", script);
        Assert.Contains("subprocess.run([sys.executable, *args], check=True, cwd=here)", script);
        Assert.Contains("[sys.executable, \"-I\", \"-c\", \"import fontTools; print(fontTools.version)\"]", script);
        Assert.DoesNotContain("import fontTools", script.Replace("\"import fontTools; print(fontTools.version)\"", ""));
        Assert.Contains($"OUTPUT_SHA = \"{FontSha}\"", script);
        Assert.Contains("FONTTOOLS_VERSION = \"4.66.1\"", script);
        Assert.Contains("fonttools==4.66.1", File.ReadAllText(RepoFile("tools", "title-vfx", "requirements-dev.txt")));
        string readme = File.ReadAllText(RepoFile("tools", "title-vfx", "README.md"));
        Assert.Contains("`python -I -m fontTools.varLib.instancer <src> wght=600 wdth=100 --update-name-table --no-recalc-timestamp -o <out>`", readme);
        Assert.Contains(FontSha, readme);
    }

    [Fact] // [AC-title-scroller-10]
    public void Readme_CreditsFredokaUnderOfl()
    {
        string readme = File.ReadAllText(RepoFile("README.md"));
        Assert.Contains("The bundled font (PicklesPlayback/TitleVfx/Fonts/Fredoka-SemiBold.ttf) is not covered by the MIT licence; it is under the SIL OFL 1.1 (Fredoka-OFL.txt).", readme);
        Assert.Contains("Copyright 2016 The Fredoka Project Authors", readme);
    }
}
