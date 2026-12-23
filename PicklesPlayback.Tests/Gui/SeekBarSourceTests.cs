using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>ImGui can't run headless: the seek bar's wiring is pinned in the source (the MainWindowSourceTests style).</summary>
public class SeekBarSourceTests
{
    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    private static string Between(string src, string from, string to)
    {
        int a = src.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, from);
        int b = src.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b >= 0, to);
        return src[a..b];
    }

    private static string NowPlaying => Between(Src("MainWindow.cs"), "private void DrawNowPlaying(", "// transport under the song info");
    private static string SeekBar => Between(Src("Shiny.cs"), "public static (Guid EntryId, TimeSpan Position)? SeekBar(", "private static void DrawBar(");

    [Fact] // [AC-song-seek-1][AC-waveform-4]
    public void SeekBar_Source_DrawNowPlayingPostsCapturedSeekOnCommit()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("new NowPlayingViewModel(s.Playback, QueueViewModel.TransportEnabled(s))", src);
        Assert.Contains("if (Shiny.SeekBar(p, vm.Progress, time, 10, playing, length, ref seekDrag, strip,\n                              strip > 0 ? wave.Columns(ImGui.GetContentRegionAvail().X) : null) is { } jump)\n                queue.Seek(s, jump.EntryId, jump.Position);", NowPlaying);
        Assert.Contains("postPlayback(new PlaybackCommand.Seek(entryId, position))", Src("QueueViewModel.cs"));
    }

    [Fact] // [AC-song-seek-2]
    public void SeekBar_Source_InvisibleButtonPreviewWhileActiveCommitOnDeactivated()
    {
        var bar = SeekBar;
        Assert.Contains("ImGui.InvisibleButton(\"##seek\"", bar);
        Assert.Contains("else if (active && drag.Active) drag.Fraction = mouse;", bar);
        Assert.Contains("if (ImGui.IsItemDeactivated() && drag.Active)", bar);
        Assert.Contains("else DrawBar(p, drag.Active ? drag.Fraction : progress, false, time, height);", bar);
        Assert.Contains("string elapsed = seekDrag.Active ? NowPlayingViewModel.PreviewText(seekDrag.Fraction, seekDrag.Length) : vm.ElapsedText;", NowPlaying);
    }

    [Fact] // [AC-song-seek-2][EDGE-song-seek-39]
    public void SeekBar_Source_CapturesEntryAndLengthOnActivation()
    {
        var bar = SeekBar;
        Assert.Contains("if (ImGui.IsItemActivated()) drag = new SeekDrag { Active = true, EntryId = entryId, Length = length, Fraction = mouse };", bar);
        Assert.Contains("commit = (drag.EntryId, NowPlayingViewModel.PositionAt(drag.Fraction, drag.Length));", bar);
    }

    [Fact] // [AC-song-seek-3]
    public void SeekBar_Source_MiniUsesDisplayOnlyBar()
    {
        var mini = Between(Src("MainWindow.cs"), "private void DrawMini(", "\n    private ");
        Assert.Contains("new NowPlayingViewModel(s.Playback);", mini);
        Assert.Contains("Shiny.ProgressBar(", mini);
        Assert.DoesNotContain("SeekBar", mini);
    }

    [Fact] // [AC-song-seek-3]
    public void SeekBar_Source_HandCursorAndTipOnlyInSeekBar()
    {
        var shiny = Src("Shiny.cs");
        Assert.Contains("ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);", SeekBar);
        Assert.Contains("Strings.NowPlaying.SeekTipFmt", SeekBar);
        var display = Between(shiny, "public static void ProgressBar(", "public struct SeekDrag");
        Assert.DoesNotContain("SetMouseCursor", display);
        Assert.DoesNotContain("SeekTipFmt", Src("MainWindow.cs"));
    }

    [Fact] // [EDGE-song-seek-31]
    public void SeekBar_Source_DragResetWhenSeekBarNotDrawn()
    {
        Assert.Contains("seekDrag = default;   // a drag doesn't outlive the seek bar", NowPlaying);
        var src = Src("MainWindow.cs");
        Assert.Contains("seekDrag = default;", Between(src, "private void EnterMini()", "\n    }"));
        Assert.Contains("seekDrag = default;", Between(src, "public override void OnClose()", "\n    }"));
        Assert.Contains("if (ImGui.GetFrameCount() != lastDrawFrame + 1) seekDrag = default;", src);
        Assert.True(src.IndexOf("lastDrawFrame + 1) seekDrag = default;", StringComparison.Ordinal) < src.IndexOf("DrawNowPlaying(s);", StringComparison.Ordinal));
        Assert.Contains("if (!cardShown) seekDrag = default;", NowPlaying);   // the card's child not drawn
    }

    [Fact] // [EDGE-song-seek-42][AC-waveform-4][EDGE-waveform-27]
    public void SeekBar_Source_HitAreaBarPlusItemSpacing_OnlyGaps_TooltipsIntact()
    {
        var bar = SeekBar;
        Assert.Contains("float pad = ImGui.GetStyle().ItemSpacing.Y;", bar);
        Assert.Contains("ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y - pad));", bar);
        Assert.Contains("new Vector2(Math.Max(width, 1), WaveformShape.HitHeight(height, pad, stripHeight))", bar);   // bar + 2·pad without a strip (WaveformShapeTests)
        Assert.Contains("ImGui.SetCursorScreenPos(start);", bar);
        var src = Src("MainWindow.cs");
        Assert.Contains("float height = lines * (2 + warnLines) + 10 + 2 * orb + 8 + ImGui.GetStyle().WindowPadding.Y * 2 + 8\n                       + ImGui.GetStyle().FramePadding.Y * 2   // the title line is a frame tall: the minimize button sits on it\n                       + WaveformViewModel.CardExtra(strip, 10);", src);   // unchanged but for the strip (0 without one)
        Assert.Contains("RightText(dance, p.Highlight, reserve);", NowPlaying);   // beside the minimize button at the top right
        Assert.Contains("RightText(upNext, p.TextDim);", Between(src, "private void DrawNowPlaying(", "DrawTransport(s, orb);"));
    }
}
