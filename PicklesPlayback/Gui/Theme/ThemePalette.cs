using System.Numerics;

namespace PicklesPlayback.Gui.Theme;

/// <summary>Every colour the UI uses. Later releases add palettes; nothing outside Gui/Theme hard-codes a colour.</summary>
internal sealed record ThemePalette(
    string Name,
    Vector4 Background,
    Vector4 Surface,
    Vector4 SurfaceHover,
    Vector4 SurfaceActive,
    Vector4 Accent,
    Vector4 AccentBright,
    Vector4 Highlight,
    Vector4 Text,
    Vector4 TextDim,
    Vector4 Border,
    Vector4 Warn,
    Vector4 Danger,
    Vector4 HeaderFrom,
    Vector4 HeaderTo,
    Vector4 BarFrom,
    Vector4 BarTo,
    Vector4 Shimmer,
    Vector4 Glow);
