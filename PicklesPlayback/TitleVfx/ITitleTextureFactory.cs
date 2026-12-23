using System;
using System.Threading.Tasks;

namespace PicklesPlayback.TitleVfx;

public enum TitleTextureStatus
{
    /// <summary>The ATEX is built.</summary>
    Ready,
    /// <summary>The font is still loading: try again at the next song.</summary>
    NotReady,
    /// <summary>Being drawn, away from the game's thread: ask again on a later frame.</summary>
    Drawing,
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
    /// <summary>The title's texture, or <see cref="TitleTextureStatus.Drawing"/> after starting it. Throws what the drawing threw, once.</summary>
    TitleTexture Build(string text);

    /// <summary>Draws the up-next title ahead of its <see cref="Build"/>, once the font is loaded. Cheap to repeat.</summary>
    void Prepare(string text);

    /// <summary>Drops the drawings not started; the task to wait for at unload, or null.</summary>
    Task? CancelAll();

    /// <summary>Starts loading the font in the background (the setting turned on), so the first song can be drawn.</summary>
    void Preload();

    /// <summary>Lets go of the font (the setting turned off); a later <see cref="Build"/> loads it again.</summary>
    void Release();
}
