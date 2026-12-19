using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class ShutdownSequenceTests
{
    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-34][AC-penumbra-temp-settings-6][AC-honorific-title-3][EDGE-honorific-title-16][AC-song-swap-9][EDGE-song-swap-23]
    public void Order_TemporarySettingsBeforePenumbra_StepFailureContinues()
    {
        var order = new List<string>();
        var log = new FakeLog();
        var pen = new FakePenumbra();
        ShutdownSequence.Run(
            () => { order.Add("scan"); return Task.Delay(Timeout.Infinite); },
            () => order.Add("updates"),
            () => { order.Add("mod updates"); throw new InvalidOperationException("journal"); },
            () => { order.Add("preview"); throw new InvalidOperationException("device"); },
            () => { order.Add("swap"); throw new InvalidOperationException("hook"); },
            () => { order.Add("title"); throw new InvalidOperationException("honorific"); },
            () => { order.Add("temp"); throw new InvalidOperationException("gone"); },
            () => { order.Add("penumbra"); throw new InvalidOperationException("boom"); },
            () => order.Add("ui"),
            () => order.Add("command"),
            () => order.Add("windows"),
            () => order.Add("flush"),
            log, scanWait: TimeSpan.FromMilliseconds(10));
        Assert.Equal(new[] { "scan", "updates", "mod updates", "preview", "swap", "title", "temp", "penumbra", "ui", "command", "windows", "flush" }, order);
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("'DJ mod updates'"));
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("'headphone preview'"));   // [AC-headphone-mode-8][EDGE-headphone-mode-17]
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("'song swap'"));
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("'Honorific title'"));
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("'Penumbra temporary settings'"));
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("Penumbra"));
        Assert.Empty(pen.Calls);
    }
}
