using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class ShutdownSequenceTests
{
    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-34]
    public void Order_NoPenumbraWrites_StepFailureContinues()
    {
        var order = new List<string>();
        var log = new FakeLog();
        var pen = new FakePenumbra();
        ShutdownSequence.Run(
            () => { order.Add("scan"); return Task.Delay(Timeout.Infinite); },
            () => order.Add("updates"),
            () => { order.Add("penumbra"); throw new InvalidOperationException("boom"); },
            () => order.Add("ui"),
            () => order.Add("command"),
            () => order.Add("windows"),
            () => order.Add("flush"),
            log, scanWait: TimeSpan.FromMilliseconds(10));
        Assert.Equal(new[] { "scan", "updates", "penumbra", "ui", "command", "windows", "flush" }, order);
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("Penumbra"));
        Assert.Empty(pen.Calls);
    }
}
