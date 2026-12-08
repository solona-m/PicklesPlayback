using System;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The mini player: its state, the restore clamp, and pins on the draw code ImGui can't run here.</summary>
public class MiniModeTests
{
    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");
    private static string Window() => Src(Path.Combine("Gui", "MainWindow.cs"));

    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int open = src.IndexOf('{', start), depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        throw new InvalidOperationException(signature);
    }

    [Fact] // [AC-shift-select-mini-mode-7][EDGE-shift-select-mini-mode-21]
    public void Minimize_Maximize_RestoresSizeOnce()
    {
        var m = new MiniMode();
        m.Maximize();
        Assert.Null(m.TakeRestoreSize());        // not mini: nothing to restore
        m.Minimize(new Vector2(1100, 680));
        Assert.True(m.IsMini);
        Assert.Null(m.TakeRestoreSize());        // nothing until Maximize
        m.Minimize(new Vector2(300, 120));       // already mini: keeps the first size
        m.Maximize();
        Assert.False(m.IsMini);
        Assert.Equal(new Vector2(1100, 680), m.TakeRestoreSize());
        Assert.Null(m.TakeRestoreSize());        // once
        m.Maximize();
        Assert.Null(m.TakeRestoreSize());
    }

    [Fact] // [AC-shift-select-mini-mode-7][EDGE-shift-select-mini-mode-23]
    public void FitInside_ClampsRestoredWindowIntoWorkArea()
    {
        var work = (Pos: Vector2.Zero, Size: new Vector2(1920, 1040));
        Assert.Equal(new Vector2(100, 50), MiniMode.FitInside(new Vector2(100, 50), new Vector2(1100, 680), work.Pos, work.Size));
        Assert.Equal(new Vector2(820, 360), MiniMode.FitInside(new Vector2(1700, 950), new Vector2(1100, 680), work.Pos, work.Size));
        Assert.Equal(Vector2.Zero, MiniMode.FitInside(new Vector2(-40, -10), new Vector2(1100, 680), work.Pos, work.Size));
        Assert.Equal(Vector2.Zero, MiniMode.FitInside(new Vector2(500, 500), new Vector2(2500, 1500), work.Pos, work.Size));
        // a taskbar on the left/top moves the work area
        Assert.Equal(new Vector2(48, 30), MiniMode.FitInside(new Vector2(0, 0), new Vector2(1100, 680), new Vector2(48, 30), new Vector2(1872, 1010)));
        Assert.Equal(new Vector2(820, 360), MiniMode.FitInside(new Vector2(1700, 950), new Vector2(1100, 680), new Vector2(48, 30), new Vector2(1872, 1010)));
    }

    [Fact] // [AC-shift-select-mini-mode-7][EDGE-shift-select-mini-mode-23]
    public void Restore_SetsSizeThenClampsPosition()
    {
        var draw = Method(Window(), "public override void Draw()");
        int take = Needle.At(draw, "mini.TakeRestoreSize() is { } size");
        int set = Needle.At(draw, "ImGui.SetWindowSize(size);", take);
        int vp = Needle.At(draw, "var vp = ImGui.GetWindowViewport();", set);
        int pos = Needle.At(draw, "ImGui.SetWindowPos(MiniMode.FitInside(ImGui.GetWindowPos(), size, vp.WorkPos, vp.WorkSize));", vp);
        Assert.True(pos < Needle.At(draw, "DrawNowPlaying(s);"));
    }

    [Fact] // [EDGE-shift-select-mini-mode-17]
    public void MiniState_NotPersisted_NotResetOnClose()
    {
        Assert.DoesNotContain("Mini", Src("Configuration.cs"));
        Assert.DoesNotContain("mini", Method(Window(), "public override void OnClose()"));
        Assert.Contains("mainWindow.Toggle", Src("Plugin.cs"));
    }

    [Fact] // [AC-shift-select-mini-mode-5]
    public void NowPlaying_HasMiniButton_WiredToEnterMini()
    {
        var src = Window();
        var now = Method(src, "private void DrawNowPlaying");
        int mark = Needle.At(now, "MarkItem(TourTarget.Settings);");
        int width = Needle.At(now, "settingsWidth = ImGui.GetItemRectSize().X;", mark);
        int push = Needle.At(now, "ImGui.PushID(\"mini-button\");", width);
        int button = Needle.At(now, "if (ImGuiComponents.IconButton(FontAwesomeIcon.WindowMinimize)) EnterMini();", push);
        int pop = Needle.At(now, "ImGui.PopID();", button);
        Assert.True(Needle.At(now, "ImGui.SetTooltip(Strings.Main.MiniTip);", pop) < Needle.Last(now, "ImGui.EndChild();"));
        Assert.Contains("private float miniButtonWidth = 24;", src);
        Assert.Contains("miniButtonWidth = ImGui.GetItemRectSize().X;", now);
    }

    [Fact] // [AC-shift-select-mini-mode-7]
    public void EnterMini_UsesTopLevelWindowSize()
    {
        var src = Window();
        var draw = Method(src, "public override void Draw()");
        int size = Needle.At(draw, "windowSize = ImGui.GetWindowSize();");
        Assert.True(size < Needle.At(draw, "if (mini.IsMini) { DrawMini(s); return; }"));
        Assert.True(size < Needle.At(draw, "DrawNowPlaying(s);"));
        var enter = Method(src, "private void EnterMini()");
        Assert.Contains("mini.Minimize(windowSize);", enter);
        Assert.DoesNotContain("GetWindowSize", enter);
    }

    [Fact] // [AC-shift-select-mini-mode-5][AC-shift-select-mini-mode-6][EDGE-shift-select-mini-mode-22]
    public void DrawMini_ShowsTrackBarTransportMaximizeTime()
    {
        var mini = Method(Window(), "private void DrawMini(");
        Assert.Contains("new NowPlayingViewModel(s.Playback)", mini);
        int title = Needle.At(mini, "ImGui.TextColored(p.Highlight, vm.Title);");
        int bar = Needle.At(mini, "if (vm.ShowBar) Shiny.ProgressBar(p, vm.Progress, vm.Indeterminate,", title);
        int dummy = Needle.At(mini, "else ImGui.Dummy(new Vector2(0, 10));", bar);
        int transport = Needle.At(mini, "DrawTransport(s, orb);", dummy);
        int push = Needle.At(mini, "ImGui.PushID(\"maximize-button\");", transport);
        int max = Needle.At(mini, "if (ImGuiComponents.IconButton(FontAwesomeIcon.WindowMaximize)) mini.Maximize();", push);
        int tip = Needle.At(mini, "ImGui.SetTooltip(Strings.Main.MaximizeTip);", max);
        Needle.At(mini, "ImGui.TextColored(p.TextDim, timeText);", tip);
        foreach (var part in new[] { "vm.ElapsedText", "vm.TotalText", "vm.StateText" }) Assert.Contains(part, mini);
        foreach (var none in new[] { "DrawLibrary", "DrawQueue", "openSettings", "BeginTable" }) Assert.DoesNotContain(none, mini);
    }

    [Fact] // [AC-shift-select-mini-mode-6][EDGE-shift-select-mini-mode-19]
    public void DrawTransport_SharedByBothViews()
    {
        var src = Window();
        var transport = Method(src, "private void DrawTransport(ControllerSnapshot s, float orb)");
        foreach (var call in new[] { "QueueViewModel.Center(s)", "QueueViewModel.TransportEnabled(s)", "queue.Previous(s)", "queue.Next(s)", "queue.PressCenter(s)" })
            Assert.Contains(call, transport);
        Assert.Contains("DrawTransport(s, orb);", Method(src, "private void DrawNowPlaying"));
        var mini = Method(src, "private void DrawMini(");
        Assert.Contains("DrawTransport(s, orb);", mini);
        Assert.Single(Regex.Matches(src, @"Shiny\.Transport\("));
        Assert.Contains("var (status, tone) = StatusLine.For(s.Status, s.Collection);", mini);
        Assert.Contains("if (tone != Tone.Ok) ImGui.TextColored(ToneColor(tone), status);", mini);
    }

    [Fact] // [AC-shift-select-mini-mode-8]
    public void PreDraw_MiniAutoResizesUnsaved_FullKeepsMinimum()
    {
        var src = Window();
        var pre = Method(src, "public override void PreDraw()");
        Assert.Contains("Flags = mini.IsMini ? ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings : ImGuiWindowFlags.None;", pre);
        Assert.Contains("SizeConstraints = mini.IsMini ? null : FullConstraints;", pre);
        Assert.Contains("FullConstraints = new() { MinimumSize = new Vector2(760, 480), MaximumSize = new Vector2(3000, 3000) };", src);
        Assert.Contains("SizeConstraints = FullConstraints;", Method(src, "public MainWindow("));
    }

    [Fact] // [AC-shift-select-mini-mode-8][EDGE-shift-select-mini-mode-18][EDGE-shift-select-mini-mode-20]
    public void DrawMini_FixedWidthMeasuredHeight_WrapsText()
    {
        var src = Window();
        var mini = Method(src, "private void DrawMini(");
        Assert.Contains("float w = ImGui.GetFontSize() * 22;", mini);
        Assert.Contains("ImGui.BeginChild(\"##mini\", new Vector2(w, MathF.Max(miniHeight, miniEstimate)), true, ImGuiWindowFlags.NoScrollbar)) { ImGui.EndChild(); return; }", mini);
        Assert.DoesNotContain("GetContentRegionAvail().X * ", mini);
        int key = Needle.At(mini, "if (miniEstimateKey != (vm.Title, status, Strings.Generation))");
        Needle.At(mini, "ImGui.CalcTextSize(vm.Title, false, wrap)", key);
        int time = Needle.At(mini, "ImGui.TextColored(p.TextDim, timeText);");
        int measure = Needle.At(mini, "miniHeight = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;", time);
        Assert.True(measure < Needle.Last(mini, "ImGui.EndChild();"));
        Assert.Equal(2, Regex.Matches(mini, @"PushTextWrapPos\(0\)").Count);
        Assert.Equal(2, Regex.Matches(mini, @"PopTextWrapPos\(\)").Count);
        Assert.Contains("private float maximizeButtonWidth = 24;", src);
    }

    [Fact] // [AC-shift-select-mini-mode-9][EDGE-shift-select-mini-mode-15]
    public void Draw_MiniReturnsBeforeTourAndPanes()
    {
        var src = Window();
        var draw = Method(src, "public override void Draw()");
        int ret = Needle.At(draw, "if (mini.IsMini) { DrawMini(s); return; }");
        foreach (var later in new[] { "tour.Sync(", "tour.BeginFrame()", "BeginTable(\"##panes\"", "DrawTour()" })
            Assert.True(ret < Needle.At(draw, later), later);
        Assert.DoesNotContain("tour.", Method(src, "private void DrawMini("));
    }

    [Fact] // [AC-shift-select-mini-mode-9][EDGE-shift-select-mini-mode-16]
    public void StartTour_Maximizes()
    {
        var start = Method(Window(), "public void StartTour()");
        Assert.True(Needle.At(start, "mini.Maximize();") < Needle.At(start, "tour.Start();"));
        var m = new MiniMode();
        m.Minimize(new Vector2(800, 600));
        m.Maximize();
        Assert.False(m.IsMini);
    }

    [Fact] // [EDGE-shift-select-mini-mode-14]
    public void EnterMini_CancelsDrags_FrameGapOnReturn()
    {
        var src = Window();
        var enter = Method(src, "private void EnterMini()");
        Assert.Contains("library.CancelDrag();", enter);
        Assert.Contains("queue.CancelDrag();", enter);
        var draw = Method(src, "public override void Draw()");
        Assert.True(Needle.At(draw, "if (mini.IsMini) { DrawMini(s); return; }") < Needle.At(draw, "lastDrawFrame = ImGui.GetFrameCount();"));
    }

    [Fact] // [EDGE-shift-select-mini-mode-20]
    public void MiniTooltips_ReadAtPointOfUse()
    {
        var src = Window();
        Assert.Contains("ImGui.SetTooltip(Strings.Main.MiniTip);", src);
        Assert.Contains("ImGui.SetTooltip(Strings.Main.MaximizeTip);", src);
        Assert.DoesNotContain("MainStrings", src);
    }
}

/// <summary>The mini player's tooltips follow a language switch at once.</summary>
[Collection("Localization switch")]
public class MiniModeLanguageTests
{
    [Fact] // [EDGE-shift-select-mini-mode-20]
    public void MiniTips_SwitchWithLanguage()
    {
        try
        {
            PicklesLanguage.Use("de");
            Assert.Equal(LocalizationTests.Load("de")["Main.MiniTip"].Message, Strings.Main.MiniTip);
            Assert.Equal(LocalizationTests.Load("de")["Main.MaximizeTip"].Message, Strings.Main.MaximizeTip);
        }
        finally { PicklesLanguage.Use("en"); }
        Assert.Equal("Mini player: only the song, its progress and the play buttons.", Strings.Main.MiniTip);
    }
}
