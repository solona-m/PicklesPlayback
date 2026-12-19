using System.Diagnostics;
using PicklesPlayback.ModUpdate;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate;

public class ModPathsTests
{
    [Theory] // [EDGE-dj-mod-autoupdate-48]
    [InlineData("PROGRA~1/x.avfx")]
    [InlineData("a/EQ55~1.ATE")]
    [InlineData("META~1.JSO")]
    public void ShortNameSegmentsRejected(string path) => Assert.False(ModPaths.SafeRelative(path));

    [Theory]
    [InlineData("common/4/eq55.atex", true)]
    [InlineData("a\\b.scd", true)]
    [InlineData("a/../b", false)]
    [InlineData("a/b.cu-new", false)]
    [InlineData("ppe-x/a.atex", true)]
    public void SafeRelativeBasics(string path, bool ok) => Assert.Equal(ok, ModPaths.SafeRelative(path));

    [Fact]
    public void PpeRefusedOnlyUpstream() => Assert.False(ModPaths.SafeRelative("ppe-x/a.atex", upstream: true));

    [Fact]
    [Trait("Speed", "Slow")] // [EDGE-dj-mod-autoupdate-48]
    public void ReparsePointComponentRefused()
    {
        string root = Path.Combine(Path.GetTempPath(), "cu-junction-" + Guid.NewGuid().ToString("N"));
        string outside = root + "-outside";
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        try
        {
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(root, "link")}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false })!)
                p.WaitForExit();
            Assert.True(Directory.Exists(Path.Combine(root, "link")));
            var e = Assert.Throws<UpdateException>(() => ModPaths.ResolveInside(root, "link/x.avfx"));
            Assert.Equal(UpdateProblem.UnsafePath, e.Problem);
            Assert.EndsWith("\\real\\x.avfx", ModPaths.ResolveInside(root, "real/x.avfx"));
        }
        finally
        {
            Directory.Delete(Path.Combine(root, "link"));
            Directory.Delete(root, true);
            Directory.Delete(outside, true);
        }
    }
}
