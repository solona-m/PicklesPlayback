using System;

namespace PicklesPlayback.TitleVfx;

public enum TitleTextureStatus
{
    /// <summary>The ATEX is built.</summary>
    Ready,
    /// <summary>The font is still loading: try again at the next song.</summary>
    NotReady,
    /// <summary>The font couldn't be loaded: no texture this session.</summary>
    NoFont,
    /// <summary>Nothing to draw (an empty title).</summary>
    Empty,
}

/// <summary>A built title texture, or why there is none.</summary>
internal readonly record struct TitleTexture(TitleTextureStatus Status, byte[]? Atex)
{
    public static TitleTexture Of(byte[] atex) => new(TitleTextureStatus.Ready, atex);
}

/// <summary>Draws a song's title into the scroller's strip as an ATEX. Framework thread; it must never block it.</summary>
internal interface ITitleTextureFactory : IDisposable
{
    TitleTexture Build(string text);

    /// <summary>Lets go of the font (the setting turned off); a later <see cref="Build"/> loads it again.</summary>
    void Release();
}

/// <summary>
/// Phase A's texture: the fixed test strip (tools/title-vfx/test_strip.atex) for every song, to check the effect in game
/// before any text is drawn.
/// </summary>
internal sealed class FixedTestTexture : ITitleTextureFactory
{
    public const string ResourceName = "PicklesPlayback.TitleVfx.test_strip.atex";

    private readonly Lazy<byte[]> atex = new(() => TitleVfxTuning.ReadResource(ResourceName));

    public TitleTexture Build(string text) => text.Length == 0 ? new(TitleTextureStatus.Empty, null) : TitleTexture.Of(atex.Value);

    public void Release() { }

    public void Dispose() { }
}
