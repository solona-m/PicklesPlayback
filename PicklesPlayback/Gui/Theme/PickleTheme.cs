using System.Numerics;

namespace PicklesPlayback.Gui.Theme;

internal static class PickleTheme
{
    private static Vector4 Hex(uint rgb, float a = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);

    public static readonly Vector4 Brine = Hex(0x1F2B16);
    public static readonly Vector4 DeepDill = Hex(0x2F4F1F);
    public static readonly Vector4 Pickle = Hex(0x6B8E23);
    public static readonly Vector4 Gherkin = Hex(0x9ACD32);
    public static readonly Vector4 DillFlower = Hex(0xE8D44D);
    public static readonly Vector4 Cream = Hex(0xF4F1DE);

    public static readonly ThemePalette Palette = new(
        Name: "Pickle",
        Background: Hex(0x1F2B16, 0.97f),
        Surface: Hex(0x2A3B1E),
        SurfaceHover: Hex(0x3A5426),
        SurfaceActive: Hex(0x4C6B2C),
        Accent: Pickle,
        AccentBright: Gherkin,
        Highlight: DillFlower,
        Text: Cream,
        TextDim: Hex(0xB8BFA0),
        Border: Hex(0x4C6B2C, 0.8f),
        Warn: Hex(0xF0A33A),
        Danger: Hex(0xE5534B),
        HeaderFrom: DeepDill,
        HeaderTo: Pickle,
        BarFrom: Pickle,
        BarTo: Gherkin,
        Shimmer: Hex(0xF4F1DE, 0.55f));
}
