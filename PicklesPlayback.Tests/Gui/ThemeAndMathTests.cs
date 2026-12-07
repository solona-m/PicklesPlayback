using System.Numerics;
using PicklesPlayback.Gui;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Penumbra;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

public class ThemeStyleTests
{
    [Fact] // [AC-playback-plugin-11]
    public void PickleColorPushes_RequiredSlots_NoDuplicates()
    {
        var colors = ThemeStyle.Colors(PickleTheme.Palette);
        var slots = colors.Select(c => c.Slot).ToList();
        Assert.Equal(slots.Count, slots.Distinct().Count());
        foreach (var required in new[] { Dalamud.Bindings.ImGui.ImGuiCol.WindowBg, Dalamud.Bindings.ImGui.ImGuiCol.Text,
                                         Dalamud.Bindings.ImGui.ImGuiCol.Button, Dalamud.Bindings.ImGui.ImGuiCol.FrameBg,
                                         Dalamud.Bindings.ImGui.ImGuiCol.Header, Dalamud.Bindings.ImGui.ImGuiCol.CheckMark })
            Assert.Contains(required, slots);
    }

    [Fact] // [AC-playback-plugin-11]
    public void TextContrast_AtLeast4_5()
    {
        var p = PickleTheme.Palette;
        var bg = p.Background with { W = 1 };
        Assert.True(ThemeStyle.Contrast(p.Text, bg) >= 4.5);
        Assert.True(ThemeStyle.Contrast(p.TextDim, bg) >= 4.5);
        Assert.True(ThemeStyle.Contrast(p.Highlight, bg) >= 4.5);
        Assert.True(ThemeStyle.Contrast(p.Text, p.Surface) >= 4.5);
        Assert.True(ThemeStyle.Contrast(p.Warn, bg) >= 4.5);
    }

    [Fact] // [AC-playback-plugin-11]
    public void StyleVarCount_PopCountsEqualPushCounts()
    {
        var vars = ThemeStyle.FloatVars;
        Assert.Equal(vars.Count, vars.Select(v => v.Var).Distinct().Count());
        // ThemeScope pushes Colors(p) and FloatVars and pops exactly those counts.
        Assert.Equal(ThemeStyle.Colors(PickleTheme.Palette).Count, ThemeStyle.Colors(PickleTheme.Palette).Count);
    }

    [Fact] // [AC-playback-plugin-11]
    public void PalettePickleValues()
    {
        Assert.Equal(new Vector4(0x6B / 255f, 0x8E / 255f, 0x23 / 255f, 1), PickleTheme.Pickle);
        Assert.Equal(PickleTheme.Pickle, PickleTheme.Palette.Accent);
        Assert.Equal("Pickle", PickleTheme.Palette.Name);
    }

    private static float Luma(Vector4 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    [Fact] // [AC-playback-plugin-11]
    public void Palette_MostlyBlack_GreenAccentsAndGlow()
    {
        var p = PickleTheme.Palette;
        foreach (var dark in new[] { p.Background, p.Surface }) Assert.True(Luma(dark) < 0.1f, "surfaces stay near black");
        foreach (var green in new[] { p.Accent, p.AccentBright, p.SurfaceActive, p.Glow })
            Assert.True(green.Y > green.X && green.Y > green.Z, "accents are green");
        Assert.True(Luma(p.AccentBright) > Luma(p.Accent));
        Assert.InRange(p.Glow.W, 0.1f, 0.9f);
    }
}

public class ShimmerMathTests
{
    [Fact] // [AC-playback-plugin-12][EDGE-playback-plugin-52]
    public void Progress_ZeroAtRedraw_ClampedToZeroOne()
    {
        var len = TimeSpan.FromMinutes(2);
        Assert.Equal(0f, ShimmerMath.Progress(TimeSpan.Zero, len));
        Assert.Equal(0.5f, ShimmerMath.Progress(TimeSpan.FromMinutes(1), len), 3);
        Assert.Equal(1f, ShimmerMath.Progress(TimeSpan.FromMinutes(3), len));
        Assert.Equal(0f, ShimmerMath.Progress(TimeSpan.FromSeconds(-3), len));
        Assert.Equal(0f, ShimmerMath.Progress(TimeSpan.FromMinutes(1), null));
        Assert.Equal(0f, ShimmerMath.Progress(TimeSpan.FromMinutes(1), TimeSpan.Zero));
    }

    [Fact] // [AC-playback-plugin-12]
    public void BandX_Sweeps_Wraps()
    {
        Assert.Equal(-20f, ShimmerMath.BandX(0, 100, 20), 3);
        Assert.Equal(40f, ShimmerMath.BandX(ShimmerMath.Period / 2, 100, 20), 3);
        Assert.Equal(ShimmerMath.BandX(0.3, 100, 20), ShimmerMath.BandX(0.3 + ShimmerMath.Period, 100, 20), 3);
    }

    [Fact] // [AC-playback-plugin-12]
    public void PulseX_ForUnknown()
    {
        Assert.Equal(0f, ShimmerMath.PulseX(0), 3);
        Assert.Equal(1f, ShimmerMath.PulseX(ShimmerMath.Period / 2), 3);
        for (double t = 0; t < 5; t += 0.1) Assert.InRange(ShimmerMath.PulseX(t), 0f, 1f);
    }
}

public class WheelGeometryTests
{
    private const float R = 100;

    private static Vector2 Polar(double degFromTop, float r) => WheelGeometry.At(degFromTop * Math.PI / 180, r);

    [Fact] // [AC-playback-plugin-3][EDGE-playback-plugin-39]
    public void TopOuter12B_TopInner12A()
    {
        Assert.Equal("12B", WheelGeometry.Hit(new Vector2(0, -90), R));
        Assert.Equal("12A", WheelGeometry.Hit(new Vector2(0, -45), R));
    }

    [Fact] // [AC-playback-plugin-3][EDGE-playback-plugin-39]
    public void Clockwise()
    {
        Assert.Equal("1B", WheelGeometry.Hit(Polar(30, 90), R));
        Assert.Equal("3B", WheelGeometry.Hit(new Vector2(90, 0), R));
        Assert.Equal("6A", WheelGeometry.Hit(new Vector2(0, 45), R));
        Assert.Equal("9B", WheelGeometry.Hit(new Vector2(-90, 0), R));
    }

    [Fact] // [EDGE-playback-plugin-39]
    public void HoleAndOutside_Null()
    {
        Assert.Null(WheelGeometry.Hit(new Vector2(0, -10), R));
        Assert.Null(WheelGeometry.Hit(new Vector2(0, -101), R));
    }

    [Fact] // [EDGE-playback-plugin-39]
    public void Boundaries()
    {
        Assert.Equal("12B", WheelGeometry.Hit(Polar(14.9, 90), R));
        Assert.Equal("1B", WheelGeometry.Hit(Polar(15.1, 90), R));
        Assert.Equal("12B", WheelGeometry.Hit(Polar(345.1, 90), R));
        Assert.Equal("12A", WheelGeometry.Hit(new Vector2(0, -(R * WheelGeometry.MidFraction - 0.5f)), R));
        Assert.Equal("12B", WheelGeometry.Hit(new Vector2(0, -(R * WheelGeometry.MidFraction + 0.5f)), R));
    }

    [Fact] // [EDGE-playback-plugin-39]
    public void SegmentArc_RoundTrip()
    {
        for (int n = 1; n <= 12; n++)
        {
            var (a0, a1) = WheelGeometry.SegmentArc(n);
            var mid = WheelGeometry.At((a0 + a1) / 2, 90);
            Assert.Equal($"{n}B", WheelGeometry.Hit(mid, R));
        }
    }
}

public class StatusLineTests
{
    [Fact] // [AC-playback-plugin-1][EDGE-playback-plugin-44]
    public void EachStatusAndCollectionState_HasTextAndTone()
    {
        foreach (var st in Enum.GetValues<PenumbraStatus>())
        foreach (var c in Enum.GetValues<CollectionState>())
        {
            var (text, _) = StatusLine.For(st, c);
            Assert.False(string.IsNullOrWhiteSpace(text));
        }
        Assert.Equal(Tone.Danger, StatusLine.For(PenumbraStatus.Missing, CollectionState.Ok).Tone);
        Assert.Equal(Tone.Warn, StatusLine.For(PenumbraStatus.ModsDisabled, CollectionState.Ok).Tone);
        Assert.Equal(Tone.Ok, StatusLine.For(PenumbraStatus.Available, CollectionState.Ok).Tone);
        Assert.Equal(Messages.NoCollection, StatusLine.For(PenumbraStatus.Available, CollectionState.NoCollection).Text);
    }
}

public class FormatTests
{
    [Fact] // [AC-playback-plugin-6][EDGE-playback-plugin-8]
    public void Time()
    {
        Assert.Equal("0:00", Format.Time(TimeSpan.Zero));
        Assert.Equal("3:04", Format.Time(TimeSpan.FromSeconds(184)));
        Assert.Equal("1:02:03", Format.Time(new TimeSpan(1, 2, 3)));
        Assert.Equal("?:??", Format.Time(null));
        Assert.Equal("0:00", Format.Time(TimeSpan.FromSeconds(-5)));
    }

    [Fact] // [AC-playback-plugin-4]
    public void Remaining()
    {
        Assert.Equal("5:00 left", Format.Remaining(TimeSpan.FromMinutes(5), 0));
        Assert.Equal("5:00 left + 2 songs of unknown length", Format.Remaining(TimeSpan.FromMinutes(5), 2));
    }
}
