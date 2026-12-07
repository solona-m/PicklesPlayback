using PicklesPlayback.Gui;
using PicklesPlayback.Playback;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

public class VisualsTests
{
    [Fact] // [AC-playback-plugin-30]
    public void Hash_StableAndInRange()
    {
        for (int i = -50; i < 500; i++)
        {
            float h = ShimmerMath.Hash(i);
            Assert.InRange(h, 0f, 1f);
            Assert.Equal(h, ShimmerMath.Hash(i));
        }
    }

    [Fact] // [AC-playback-plugin-30]
    public void BarLevel_StillAndLowWhenNotPlaying()
    {
        for (int bar = 0; bar < 40; bar++)
        {
            float a = ShimmerMath.BarLevel(bar, 1.0, 128, playing: false);
            Assert.Equal(a, ShimmerMath.BarLevel(bar, 9.7, 128, playing: false));
            Assert.InRange(a, 0f, 0.1f);
        }
    }

    [Fact] // [AC-playback-plugin-30]
    public void BarLevel_PlayingMovesWithinBounds_PulsesOnTheBeat()
    {
        float min = 1, max = 0;
        for (double t = 0; t < 4; t += 0.01)
        for (int bar = 0; bar < 30; bar++)
        {
            float l = ShimmerMath.BarLevel(bar, t, 120, playing: true);
            Assert.InRange(l, 0f, 1f);
            min = Math.Min(min, l);
            max = Math.Max(max, l);
        }
        Assert.True(max - min > 0.4f);
        // At 120 BPM a beat lands every 0.5 s: across many bars and beats, just after a beat is louder than just before the next.
        double after = 0, before = 0;
        for (int k = 1; k <= 16; k++)
        for (int b = 0; b < 200; b++)
        {
            after += ShimmerMath.BarLevel(b, k * 0.5 + 0.001, 120, true);
            before += ShimmerMath.BarLevel(b, k * 0.5 + 0.45, 120, true);
        }
        Assert.True(after > before * 1.1, $"{after} vs {before}");
        Assert.NotEqual(ShimmerMath.BarLevel(3, 1.0, 60, true), ShimmerMath.BarLevel(3, 1.0, 180, true));   // tempo matters
        Assert.Equal(ShimmerMath.BarLevel(3, 1.0, null, true), ShimmerMath.BarLevel(3, 1.0, 120, true));   // no BPM: 120
    }

    [Fact] // [AC-playback-plugin-31]
    public void DropBelow_DownBelow_UpAbove_SelfNone()
    {
        var rows = Enumerable.Range(0, 4).Select(_ =>
            new QueueRow(Guid.NewGuid(), new Library.SongKey("M", "P", "x"), "x", "", "x", null, null, EntryStatus.Ok, null, false, false)).ToArray();
        var s = ControllerSnapshot.Initial with { Queue = rows };
        Assert.True(QueueViewModel.DropBelow(s, rows[1].EntryId, 3));
        Assert.False(QueueViewModel.DropBelow(s, rows[2].EntryId, 0));
        Assert.Null(QueueViewModel.DropBelow(s, rows[2].EntryId, 2));
        Assert.Null(QueueViewModel.DropBelow(s, Guid.NewGuid(), 2));
    }

    [Fact] // [AC-playback-plugin-30][AC-playback-plugin-31][AC-playback-plugin-32]
    public void MainWindow_DrawsSkinEqualizerAndDragVisuals_InOrder()
    {
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "MainWindow.cs"));
        Assert.True(src.IndexOf("Shiny.PickleSkin(p);") < src.IndexOf("Shiny.WindowGlow(p);"));
        int now = src.IndexOf("private void DrawNowPlaying");
        int eq = src.IndexOf("Shiny.Equalizer(p, ImGui.GetTime(), vm.Bpm, s.Playback.State == PlaybackState.Playing);", now);
        Assert.True(eq > now && eq < src.IndexOf("Shiny.PanelGlow(p);", now) && eq < src.IndexOf("vm.Title", now));   // behind everything
        Assert.Contains("Shiny.DragCard(p,", src);
        Assert.Contains("Shiny.DropLine(p,", src);
        Assert.Contains("ImGui.PushClipRect(", src);
        var shiny = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "Shiny.cs"));
        Assert.Contains("ImGui.GetForegroundDrawList()", shiny);   // the card floats above the table
    }
}
