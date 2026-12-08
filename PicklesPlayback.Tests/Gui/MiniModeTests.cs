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
        var close = Method(Window(), "public override void OnClose()");
        Assert.DoesNotContain("mini.Maximize", close);   // closing keeps the mode for the session
        Assert.DoesNotContain("mini.Minimize", close);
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
        int close = Needle.At(mini, "if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) IsOpen = false;", tip);
        int time = Needle.At(mini, "ImGui.TextColored(p.TextDim, timeText);", close);
        Assert.True(Needle.At(mini, "ImGui.TextColored(p.TextDim, shown);", time) < Needle.At(mini, "miniHeight ="));   // up next, last
        int chip = Needle.At(mini, "DrawMiniChips(vm, bpmText);", title);
        Assert.True(chip < bar);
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
        int guard = Needle.At(mini, "if (tone != Tone.Ok)");
        Assert.True(Needle.At(mini, "ImGui.TextColored(ToneColor(tone), status);", guard) < Needle.At(mini, "ImGui.TextColored(p.Highlight, vm.Title);"));
    }

    [Fact] // [AC-shift-select-mini-mode-8]
    public void PreDraw_MiniAutoResizesUnsaved_FullKeepsMinimum()
    {
        var src = Window();
        var pre = Method(src, "public override void PreDraw()");
        Assert.Contains("Flags = mini.IsMini ? ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBackground : ImGuiWindowFlags.None;", pre);   // [AC-shift-select-mini-mode-12][EDGE-shift-select-mini-mode-37]
        Assert.Contains("AllowBackgroundBlur = !mini.IsMini;", pre);   // [EDGE-shift-select-mini-mode-48]
        int scope = Needle.At(pre, "scope = new ThemeScope(p);");
        int look = Needle.At(pre, "var look = MiniMode.Look(ImGuiHelpers.GlobalScale);", scope);
        foreach (var push in new[] { "ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);", "ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, look.Padding);", "ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, look.ItemSpacing);", "miniStyleVars = 3;" })
            Needle.At(pre, push, look);
        var post = Method(src, "public override void PostDraw()");
        Assert.True(Needle.At(post, "if (miniStyleVars > 0) { ImGui.PopStyleVar(miniStyleVars); miniStyleVars = 0; }") < Needle.At(post, "scope?.Dispose();"));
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
        Assert.Contains("var childSize = new Vector2(w, MathF.Max(miniHeight, miniEstimate));", mini);
        // a borderless child loses its padding in ImGui unless asked: the content would touch the rim
        Assert.Contains("ImGui.BeginChild(\"##mini\", childSize, true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysUseWindowPadding)) { ImGui.EndChild(); ImGui.PopStyleVar(); ImGui.PopStyleColor(); return; }", mini);
        Assert.DoesNotContain("GetContentRegionAvail().X * ", mini);
        int key = Needle.At(mini, "if (miniEstimateKey != (vm.Title, status, vm.KeyCode, vm.Bpm, upNext, Strings.Generation))");
        Needle.At(mini, "miniEstimate = EstimateMiniHeight(vm, status, tone != Tone.Ok, timeText, upNext != null, chips, chipsWidth, w, orb);", key);
        var estimate = Method(src, "private static float EstimateMiniHeight(");
        Assert.Contains("float wrap = w - style.WindowPadding.X * 2;", estimate);
        Assert.Contains(": ImGui.CalcTextSize(vm.Title, false, wrap).Y + style.ItemSpacing.Y + Shiny.KeyChipHeight();", estimate);   // not beside
        int time = Needle.At(mini, "ImGui.TextColored(p.TextDim, timeText);");
        int measure = Needle.At(mini, "miniHeight = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;", time);
        Assert.True(measure < Needle.Last(mini, "ImGui.EndChild();"));
        // every Push has its Pop before the next Push
        var wraps = Regex.Matches(mini, @"PushTextWrapPos\(0\)|PopTextWrapPos\(\)");
        Assert.True(wraps.Count >= 4 && wraps.Count % 2 == 0);
        for (int i = 0; i < wraps.Count; i++) Assert.Equal(i % 2 == 0 ? "PushTextWrapPos(0)" : "PopTextWrapPos()", wraps[i].Value);
        int content = Needle.At(mini, "float contentWidth = ImGui.GetContentRegionAvail().X;");
        Assert.True(Needle.At(mini, "BeginChild(\"##mini\"") < content && content < Needle.At(mini, "ImGui.TextColored(p.Highlight, vm.Title);"));
        Assert.Contains("MiniMode.ChipsBesideTitle(ImGui.CalcTextSize(vm.Title).X, chipsWidth, style.ItemSpacing.X, contentWidth)", mini);
        Assert.Contains("MiniMode.Ellipsize(next, contentWidth, t => ImGui.CalcTextSize(t).X)", mini);
        Assert.Contains("private float maximizeButtonWidth = 24;", src);
    }

    [Fact] // [EDGE-shift-select-mini-mode-31]
    public void Ellipsize_OneLine_TextElementSafe()
    {
        static float Len(string t) => t.Length;
        Assert.Equal(("Up next: abc", false), MiniMode.Ellipsize("Up next: abc", 12, Len));
        var (text, cut) = MiniMode.Ellipsize("Up next: abcdef", 10, Len);
        Assert.True(cut);
        Assert.Equal("Up next:…", text);
        Assert.True(text.Length <= 10);
        // an emoji (surrogate pair) at the cut is kept whole or dropped whole
        (text, _) = MiniMode.Ellipsize("ab\U0001F3B5cd", 4, Len);
        Assert.Equal("ab…", text);
        (text, _) = MiniMode.Ellipsize("ab\U0001F3B5cd", 5, Len);
        Assert.Equal("ab\U0001F3B5…", text);
        // e + combining acute stays together
        (text, _) = MiniMode.Ellipsize("ae\u0301bcd", 3, Len);
        Assert.Equal("a…", text);
        (text, _) = MiniMode.Ellipsize("ae\u0301bcd", 4, Len);
        Assert.Equal("ae\u0301…", text);
        Assert.Equal(("…", true), MiniMode.Ellipsize("abcdef", 0.5f, Len));
        Assert.Equal(("Up next:…", true), MiniMode.Ellipsize("Up next: Bee Gees", 10, Len));   // no gap before the ellipsis
        Assert.Equal(("Up next: Bee…", true), MiniMode.Ellipsize("Up next: Bee Gees", 13, Len));
    }

    [Fact] // [AC-shift-select-mini-mode-11][EDGE-shift-select-mini-mode-34]
    public void ChipsBesideTitle_FitsOnlyWhenRoom()
    {
        Assert.True(MiniMode.ChipsBesideTitle(100, 40, 8, 200));
        Assert.True(MiniMode.ChipsBesideTitle(100, 40, 8, 148));
        Assert.False(MiniMode.ChipsBesideTitle(100, 40, 8, 147));
    }

    [Fact] // [AC-shift-select-mini-mode-11][EDGE-shift-select-mini-mode-33][EDGE-shift-select-mini-mode-34]
    public void DrawMini_KeyChipAndBpm_BesideOrBelowTitle()
    {
        var src = Window();
        var mini = Method(src, "private void DrawMini(");
        int bar = Needle.At(mini, "Shiny.ProgressBar(");
        foreach (var part in new[] { "bool chips = vm.KeyCode != null || vm.Bpm != null;", "Shiny.KeyChipWidth(vm.KeyCode)",
                                     "string? bpmText = vm.Bpm != null ? string.Format(Strings.Main.BpmValueFmt, vm.Bpm) : null;" })
            Assert.True(Needle.At(mini, part) < bar, part);
        int beside = Needle.At(mini, "if (chips && MiniMode.ChipsBesideTitle(");
        int title = Needle.At(mini, "ImGui.TextColored(p.Highlight, vm.Title);", beside);
        int same = Needle.At(mini, "ImGui.SameLine();", title);
        int chip1 = Needle.At(mini, "DrawMiniChips(vm, bpmText);", same);
        int below = Needle.At(mini, "else", chip1);
        int chip2 = Needle.At(mini, "if (chips) DrawMiniChips(vm, bpmText);", below);
        Assert.DoesNotContain("SameLine", mini[below..chip2]);
        Assert.True(chip2 < bar);
        var chips = Method(src, "private void DrawMiniChips(");
        Assert.Contains("Shiny.KeyChip(p, vm.KeyCode);", chips);
        Assert.Contains("if (bpmText != null) { ImGui.SameLine(); ImGui.TextColored(p.TextDim, bpmText); }", chips);
        Assert.Contains("public static float KeyChipWidth(string? code) => ImGui.CalcTextSize(code ?? \"–\").X + 10;", Src(Path.Combine("Gui", "Shiny.cs")));
        Assert.Contains("var size = new Vector2(ImGui.CalcTextSize(text).X + 10, KeyChipHeight());", Src(Path.Combine("Gui", "Shiny.cs")));   // the same width
    }

    [Fact] // [AC-shift-select-mini-mode-10][EDGE-shift-select-mini-mode-31][EDGE-shift-select-mini-mode-35]
    public void DrawMini_UpNextLine_DimEllipsizedWithTooltip_InEstimate()
    {
        var mini = Method(Window(), "private void DrawMini(");
        int text = Needle.At(mini, "string? upNext = queue.UpNextText(s);");
        Assert.True(text < Needle.At(mini, "if (miniEstimateKey !="));
        var estimate = Method(Window(), "private static float EstimateMiniHeight(");
        Assert.Contains("+ (hasUpNext ? line + style.ItemSpacing.Y : 0)", estimate);
        Assert.Contains("Shiny.KeyChipHeight()", estimate);
        int line = Needle.At(mini, "if (upNext is { } next)");
        Assert.True(Needle.Last(mini, "ImGui.PopTextWrapPos();") < line);
        int cache = Needle.At(mini, "if (upNextCut.For != (next, contentWidth))", line);
        int draw = Needle.At(mini, "ImGui.TextColored(p.TextDim, shown);", cache);
        Needle.At(mini, "if (cut && ImGui.IsItemHovered()) ImGui.SetTooltip(next);", draw);
        Assert.True(draw < Needle.At(mini, "miniHeight ="));
    }

    // ---------------------------------------------------------------- borderless panel (rev 5)

    [Theory] // [AC-shift-select-mini-mode-12][EDGE-shift-select-mini-mode-42][EDGE-shift-select-mini-mode-49]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void PanelGeometry_ChildInsideRoundedCorners(float scale)
    {
        Assert.Equal((new Vector2(103, 53), new Vector2(397, 247)), MiniMode.PanelRect(new Vector2(100, 50), new Vector2(300, 200), 3));
        var look = MiniMode.Look(scale);
        Assert.True(MiniMode.ChildInsidePanel(look.Margin, look.Padding.X, look.Rounding));
        Assert.True(MiniMode.ChildInsidePanel(look.Margin, look.Padding.Y, look.Rounding));
        Assert.Equal(MiniMode.Margin * scale, look.Margin);
        Assert.Equal(MiniMode.Rounding * scale, look.Rounding);
        Assert.Equal(MiniMode.Padding * scale, look.Padding);
        Assert.Equal(MiniMode.ItemSpacing * scale, look.ItemSpacing);
        Assert.Equal(MiniMode.Look(1), MiniMode.Look(0));
        Assert.False(MiniMode.ChildInsidePanel(3, 3, 12));   // flush with the panel edge: pokes into the corner
    }

    [Fact] // [AC-shift-select-mini-mode-12][EDGE-shift-select-mini-mode-44]
    public void BeatPulse_OnTheBeatWhilePlaying_SteadyOtherwise()
    {
        foreach (var t in new[] { 0.0, 0.3, 1.7 }) Assert.Equal(0f, ShimmerMath.BeatPulse(t, 120, false));
        Assert.Equal(1f, ShimmerMath.BeatPulse(0, 120, true), 3);
        Assert.Equal(1f, ShimmerMath.BeatPulse(0.5, 120, true), 3);
        Assert.True(ShimmerMath.BeatPulse(0.45, 120, true) < 0.2f);
        Assert.True(ShimmerMath.BeatPulse(0.1, 120, true) > ShimmerMath.BeatPulse(0.3, 120, true));
        Assert.Equal(ShimmerMath.BeatPulse(0.37, 120, true), ShimmerMath.BeatPulse(0.37, null, true));
        Assert.Equal(ShimmerMath.BeatPulse(0.37, 40, true), ShimmerMath.BeatPulse(0.37, 10, true));
        Assert.Equal(ShimmerMath.BeatPulse(0.37, 240, true), ShimmerMath.BeatPulse(0.37, 999, true));
        for (double t = 0; t < 3; t += 0.013) Assert.InRange(ShimmerMath.BeatPulse(t, 128, true), 0f, 1f);
    }

    [Fact] // [AC-shift-select-mini-mode-12]
    public void RimLayers_GlowInward()
    {
        var rim = MiniMode.RimLayers;
        Assert.Equal(3, rim.Length);
        Assert.Equal(0, rim[0].Inset);
        for (int i = 1; i < rim.Length; i++)
        {
            Assert.True(rim[i].Inset > rim[i - 1].Inset);
            Assert.True(rim[i].Alpha < rim[i - 1].Alpha);
        }
        Assert.All(rim, r => Assert.True(r.Inset < MiniMode.Rounding && r.Inset < MiniMode.Padding.X - MiniMode.Margin));
        Assert.True(rim[0].Thickness >= 1.5f);
    }

    [Fact] // [AC-shift-select-mini-mode-12][EDGE-shift-select-mini-mode-47]
    public void Shiny_MiniPanel_ShadowFillGlossRimGrip_DrawOnly()
    {
        var shiny = Src(Path.Combine("Gui", "Shiny.cs"));
        var panel = Method(shiny, "public static void MiniPanel(ThemePalette p, ImDrawListPtr dl, Vector2 min, Vector2 max, MiniLook look, float scale, float pulse)");
        int shadow = Needle.At(panel, "dl.AddRectFilled(min + drop, max + drop,");
        int fill = Needle.At(panel, "dl.AddRectFilled(min, max, U32(p.Background with { W = 0.96f }), look.Rounding);", shadow);
        int gloss = Needle.At(panel, "dl.AddLine(", fill);
        int rim = Needle.At(panel, "foreach (var (inset, alpha, thickness) in MiniMode.RimLayers)", gloss);
        int rect = Needle.At(panel, "dl.AddRect(", rim);
        Assert.Contains("p.AccentBright", panel[rim..]);
        Assert.Contains("pulse", panel[rim..rect]);
        Needle.At(panel, "dl.AddRectFilled(gripMin,", rect);
        foreach (var no in new[] { "InvisibleButton", "Button(", "IsItem", "PushClipRect", "MiniMode.Rounding" }) Assert.DoesNotContain(no, panel);
    }

    [Fact] // [AC-shift-select-mini-mode-12][EDGE-shift-select-mini-mode-42][EDGE-shift-select-mini-mode-43][EDGE-shift-select-mini-mode-45]
    public void DrawMini_PanelFirst_TransparentChild()
    {
        var src = Window();
        var mini = Method(src, "private void DrawMini(");
        int scale = Needle.At(mini, "float scale = ImGuiHelpers.GlobalScale;");
        int look = Needle.At(mini, "var look = MiniMode.Look(scale);", scale);
        int rect = Needle.At(mini, "MiniMode.PanelRect(ImGui.GetWindowPos(), childSize + look.Padding * 2, look.Margin);", look);   // not last frame's (full) window size
        Assert.DoesNotContain("GetWindowSize", mini);
        int panel = Needle.At(mini, "Shiny.MiniPanel(p, ImGui.GetWindowDrawList(), panelMin, panelMax, look, scale, ShimmerMath.BeatPulse(ImGui.GetTime(), vm.Bpm, s.Playback.State == PlaybackState.Playing));", rect);
        int child = Needle.At(mini, "ImGui.BeginChild(\"##mini\"");
        Assert.True(panel < child);
        Assert.Contains("ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);\n        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);\n        if (!ImGui.BeginChild(\"##mini\"", mini);
        Assert.Equal(2, Regex.Matches(mini, @"ImGui\.EndChild\(\); ?\n? *ImGui\.PopStyleVar\(\); ?\n? *ImGui\.PopStyleColor\(\);").Count);
        int eq = Needle.At(mini, "Shiny.Equalizer(");
        int glow = Needle.At(mini, "Shiny.PanelGlow(");
        int end = Needle.Last(mini, "ImGui.EndChild();");
        Assert.True(child < eq && eq < end && child < glow && glow < end);
        foreach (var raw in new[] { "MiniMode.Margin", "MiniMode.Padding", "MiniMode.Rounding" }) Assert.DoesNotContain(raw, src);
    }

    [Fact] // [EDGE-shift-select-mini-mode-42]
    public void Draw_SkinAndGlowOnlyInFullWindow()
    {
        var src = Window();
        var draw = Method(src, "public override void Draw()");
        int ret = Needle.At(draw, "if (mini.IsMini) { DrawMini(s); return; }");
        int skin = Needle.At(draw, "Shiny.PickleSkin(p);");
        Assert.True(ret < skin && skin < Needle.At(draw, "Shiny.WindowGlow(p);"));
        var mini = Method(src, "private void DrawMini(");
        Assert.DoesNotContain("PickleSkin", mini);
        Assert.DoesNotContain("WindowGlow", mini);
    }

    [Fact] // [AC-shift-select-mini-mode-13][EDGE-shift-select-mini-mode-38]
    public void DrawMini_BodyDragMoves_CursorHint()
    {
        var mini = Method(Window(), "private void DrawMini(");
        Assert.True(Needle.Last(mini, "ImGui.EndChild();") < Needle.At(mini, "if (ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && !ImGui.IsAnyItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);"));
        foreach (var f in Directory.EnumerateFiles(PlayEmoteTests.SourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(f);
            Assert.DoesNotContain("ConfigWindowsMoveFromTitleBarOnly", text);
            Assert.DoesNotContain("ImGuiWindowFlags.NoMove", text);
        }
        var shiny = Src(Path.Combine("Gui", "Shiny.cs"));
        foreach (var widget in new[] { "public static void ProgressBar(", "public static void KeyChip(" })
        {
            var body = Method(shiny, widget);
            Assert.DoesNotContain("InvisibleButton", body);
            Assert.Contains("ImGui.Dummy(", body);
        }
    }

    [Fact] // [AC-shift-select-mini-mode-14][EDGE-shift-select-mini-mode-45]
    public void DrawMini_CloseButton_RightOfMaximize()
    {
        var src = Window();
        var mini = Method(src, "private void DrawMini(");
        int push = Needle.At(mini, "ImGui.PushID(\"close-button\");");
        int button = Needle.At(mini, "if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) IsOpen = false;", push);
        int pop = Needle.At(mini, "ImGui.PopID();", button);
        int tip = Needle.At(mini, "ImGui.SetTooltip(Strings.Main.CloseTip);", pop);
        int width = Needle.At(mini, "closeButtonWidth = ImGui.GetItemRectSize().X;", tip);
        Assert.Contains("rowStart.X + rowWidth - closeButtonWidth, buttonY", mini);
        Assert.Contains("rowStart.X + rowWidth - closeButtonWidth - style.ItemSpacing.X - maximizeButtonWidth, buttonY", mini);
        Assert.Contains("private float closeButtonWidth = 24;", src);
        int clear = Needle.At(mini, "ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);");
        Assert.True(clear < Needle.At(mini, "ImGui.PushID(\"maximize-button\");"));
        Assert.True(width < Needle.At(mini, "ImGui.PopStyleColor();", width));
        var close = Method(src, "public override void OnClose()");
        foreach (var call in new[] { "if (!mini.IsMini) tour.WindowClosed();", "library.CancelDrag();", "queue.CancelDrag();" }) Assert.Contains(call, close);
    }

    [Fact] // [AC-shift-select-mini-mode-9][EDGE-shift-select-mini-mode-15][EDGE-shift-select-mini-mode-17][EDGE-shift-select-mini-mode-41]
    public void Close_WhileMini_LeavesPausedTour()
    {
        var close = Method(Window(), "public override void OnClose()");
        Assert.Contains("if (!mini.IsMini) tour.WindowClosed();", close);
        Assert.Contains("library.CancelDrag();", close);
        Assert.Contains("queue.CancelDrag();", close);
    }

    [Fact] // [AC-shift-select-mini-mode-14][EDGE-shift-select-mini-mode-39][EDGE-shift-select-mini-mode-40]
    public void MainWindow_LeavesDalamudTitleBarSettingsAlone()
    {
        var src = Window();
        foreach (var member in new[] { "IsPinned", "IsClickthrough", "AllowPinning", "AllowClickthrough", "ShowCloseButton", "TitleBarButtons", "RespectCloseHotkey" })
            Assert.DoesNotContain(member, src);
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
        Assert.Contains("ImGui.SetTooltip(Strings.Main.CloseTip);", src);   // [AC-shift-select-mini-mode-14][EDGE-shift-select-mini-mode-46]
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
            Assert.Equal(LocalizationTests.Load("de")["Main.CloseTip"].Message, Strings.Main.CloseTip);
        }
        finally { PicklesLanguage.Use("en"); }
        Assert.Equal("Mini player: the song, its progress, the play buttons and the next song.", Strings.Main.MiniTip);
    }
}
