using System;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace PicklesPlayback.TitleVfx;

/// <summary>
/// The title scroller's constants, read from the embedded <c>title-vfx.json</c>, the same file the offline build script
/// reads (tools/title-vfx), so the trigger slot, texture path and strip size can't drift between the effect and the plugin.
/// </summary>
internal static class TitleVfxTuning
{
    public const string ResourceName = "PicklesPlayback.TitleVfx.title-vfx.json";

    /// <summary>The DJ pack's PAP-referenced placeholder the scroller fills: <c>vfx/pickles20.avfx</c>.</summary>
    public static readonly string Trigger;

    /// <summary>The texture's game path before the id: <c>vfx/cuecumber/title-</c>.</summary>
    public static readonly string TexturePrefix;

    public static readonly string TextureSuffix;

    /// <summary>The id the embedded effect's texture path carries: 16 zeros, patched per song.</summary>
    public static readonly string PlaceholderId;

    public static readonly int StripWidth;
    public static readonly int StripHeight;

    /// <summary>The part of the strip the panel shows at once (pixels).</summary>
    public static readonly int VisibleWidth;

    public const int IdLength = 16;

    /// <summary>How the title is drawn: strip size, bands, glow and rainbow.</summary>
    public static readonly TitleStyle Style;

    static TitleVfxTuning()
    {
        using var stream = typeof(TitleVfxTuning).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException("title-vfx.json is not embedded");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        Trigger = root.GetProperty("trigger").GetString()!;
        TexturePrefix = root.GetProperty("texturePrefix").GetString()!;
        TextureSuffix = root.GetProperty("textureSuffix").GetString()!;
        PlaceholderId = root.GetProperty("placeholderId").GetString()!;
        StripWidth = root.GetProperty("stripWidth").GetInt32();
        StripHeight = root.GetProperty("stripHeight").GetInt32();
        VisibleWidth = root.GetProperty("visibleWidth").GetInt32();
        Style = new TitleStyle(StripWidth, StripHeight,
                               root.GetProperty("textBandPx").GetInt32(),
                               root.GetProperty("glowRadiusPx").GetInt32(),
                               root.GetProperty("glowAlpha").GetSingle(),
                               root.GetProperty("rainbowPeriodPx").GetInt32(),
                               root.GetProperty("rainbowSaturation").GetSingle(),
                               root.GetProperty("rainbowValue").GetSingle(),
                               root.GetProperty("rainbowPhase").GetSingle(),
                               root.GetProperty("straightRgbFill").GetBoolean());
    }

    /// <summary>The texture's game path for a song's id.</summary>
    public static string TexturePath(string id) => TexturePrefix + id + TextureSuffix;

    /// <summary>16 lowercase hex characters.</summary>
    public static bool IsId(string? id)
    {
        if (id is not { Length: IdLength }) return false;
        foreach (char c in id)
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        return true;
    }

    /// <summary>A new random id: 8 bytes from the system's cryptographic generator, as lowercase hex.</summary>
    public static string NewId() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    internal static byte[] ReadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException(name + " is not embedded");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
