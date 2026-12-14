using PicklesPlayback.Audio;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Gui;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Headphone mode's seek bar: the playing song's progress and a jump in it (docs/design/headphone-mode.md).</summary>
public class SongPreviewSeekTests
{
    private readonly PreviewViewModelTests t = new();

    private FakePreviewSound Playing()
    {
        t.PlayNow(PreviewViewModelTests.SongN(1));
        return Assert.Single(t.Audio.Sounds);
    }

    [Fact]
    public void Progress_NullUntilPlaying_ThenPositionAndLength()
    {
        Assert.Null(t.Preview.Progress);
        Assert.Null(t.Vm.Progress());
        t.Vm.Press(PreviewViewModelTests.SongN(1), "C:\\mods");
        Assert.Null(t.Preview.Progress);   // loading
        t.Runner.RunAll();
        t.Vm.Frame(PreviewViewModelTests.Snap(50));
        var s = Assert.Single(t.Audio.Sounds);
        s.Position = TimeSpan.FromSeconds(50);
        Assert.Equal((TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(200)), t.Preview.Progress);
        var (fraction, text) = t.Vm.Progress()!.Value;
        Assert.Equal(0.25f, fraction, 3);
        Assert.Equal("0:50 / 3:20", text);
    }

    [Fact]
    public void Progress_ClampsPosition_NullWithUnknownLength_OrAfterStop()
    {
        var s = Playing();
        s.Position = TimeSpan.FromSeconds(500);
        Assert.Equal(TimeSpan.FromSeconds(200), t.Preview.Progress!.Value.Position);
        s.Position = TimeSpan.FromSeconds(-3);
        Assert.Equal(TimeSpan.Zero, t.Preview.Progress!.Value.Position);
        s.Length = TimeSpan.Zero;
        Assert.Null(t.Preview.Progress);   // no length: no bar, no seek
        t.Vm.Seek(0.5f);
        Assert.Empty(s.Seeks);
        s.Length = TimeSpan.FromSeconds(200);
        t.Vm.Stop();
        Assert.Null(t.Preview.Progress);
        Assert.Null(t.Vm.Progress());
    }

    [Theory]
    [InlineData(0.5, 100)]
    [InlineData(0, 0)]
    [InlineData(1, 200)]
    [InlineData(-2, 0)]    // clamped
    [InlineData(3, 200)]
    public void Seek_JumpsToTheFractionOfTheLength(double fraction, double seconds)
    {
        var s = Playing();
        t.Preview.Seek(fraction);
        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.Single(s.Seeks));
        Assert.Equal(PreviewState.Playing, t.Preview.View.State);
    }

    [Fact]
    public void Seek_NotPlaying_OrNaN_DoesNothing()
    {
        t.Preview.Seek(0.5);   // idle
        var s = Playing();
        t.Preview.Seek(double.NaN);
        Assert.Empty(s.Seeks);
        t.Vm.Stop();
        t.Preview.Seek(0.5);
        Assert.Empty(s.Seeks);
    }

    [Fact]
    public void Seek_FailsOrThrows_KeepsPlaying()
    {
        var s = Playing();
        s.SeekFails = true;
        t.Preview.Seek(0.5);
        Assert.Equal(PreviewState.Playing, t.Preview.View.State);
        s.SeekFails = false;
        s.ThrowOnSeek = true;
        t.Preview.Seek(0.5);   // never out of the frame
        Assert.Equal(PreviewState.Playing, t.Preview.View.State);
    }

    [Fact]
    public void Vorbis_LengthPositionSeek_OnTheFixture()
    {
        using var p = new VorbisSampleProvider(VorbisFixture.Ogg());
        Assert.InRange(p.Length.TotalSeconds, 0.99, 1.01);
        Assert.Equal(TimeSpan.Zero, p.Position);
        Assert.True(p.Seek(TimeSpan.FromSeconds(0.5)));
        Assert.InRange(p.Position.TotalSeconds, 0.45, 0.55);
        var buffer = new float[4096];
        long samples = 0;
        int n;
        while ((n = p.Read(buffer, 0, buffer.Length)) > 0) samples += n;
        Assert.InRange(samples / 2, 44100 * 45 / 100, 44100 * 55 / 100);   // the rest of the song from the jump
        Assert.True(p.Seek(TimeSpan.FromSeconds(9)));   // past the end: clamped to its last moment
        Assert.InRange(p.Position.TotalSeconds, 0.95, 1.01);
        Assert.True(p.Seek(TimeSpan.FromSeconds(-1)));  // before the start: clamped
        Assert.InRange(p.Position.TotalSeconds, 0, 0.05);
        p.Dispose();
        Assert.False(p.Seek(TimeSpan.Zero));
        Assert.Equal(TimeSpan.Zero, p.Length);
        Assert.Equal(TimeSpan.Zero, p.Position);
    }

    [Fact]
    public void MainWindow_SeekBarUnderTheLine_LibraryReservesWhatWasDrawn()
    {
        string src = Repo.Read("PicklesPlayback/Gui/MainWindow.cs");
        int line = src.IndexOf("        DrawPreviewLine(s);\r\n        DrawPreviewSeek();", StringComparison.Ordinal);
        if (line < 0) line = src.IndexOf("        DrawPreviewLine(s);\n        DrawPreviewSeek();", StringComparison.Ordinal);
        Assert.True(line > 0, "the seek bar is drawn right under the headphone line");
        Assert.Contains("previewLineHeight = Math.Max(0, ImGui.GetCursorScreenPos().Y - tableBottom);", src);
        Assert.Contains("libraryReserve = bar + (previewLineHeight > 0 ? previewLineHeight : PreviewLineEstimate());", src);
        Assert.Contains("if (ImGui.IsItemDeactivated() && previewSeekDrag is { } to)", src);
    }
}
