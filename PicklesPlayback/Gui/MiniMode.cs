using System;
using System.Numerics;

namespace PicklesPlayback.Gui;

/// <summary>Whether the main window shows the mini player, and the full size to bring back. Lasts for the session only.</summary>
internal sealed class MiniMode
{
    private Vector2 fullSize;
    private Vector2? restore;

    public bool IsMini { get; private set; }

    /// <summary>Switches to the mini player, remembering the full window's size. Already mini: keeps the first size.</summary>
    public void Minimize(Vector2 fullSize)
    {
        if (IsMini) return;
        this.fullSize = fullSize;
        restore = null;
        IsMini = true;
    }

    /// <summary>Back to the full window; the saved size is handed out once by <see cref="TakeRestoreSize"/>.</summary>
    public void Maximize()
    {
        if (!IsMini) return;
        IsMini = false;
        restore = fullSize;
    }

    /// <summary>The size to restore on the first full frame after Maximize, then null.</summary>
    public Vector2? TakeRestoreSize()
    {
        var r = restore;
        restore = null;
        return r;
    }

    /// <summary>
    /// Moves a window up and left just enough that <paramref name="size"/> fits the work area; a window larger than
    /// the work area is pinned to its top-left.
    /// </summary>
    public static Vector2 FitInside(Vector2 pos, Vector2 size, Vector2 workPos, Vector2 workSize) =>
        new(Fit(pos.X, size.X, workPos.X, workSize.X), Fit(pos.Y, size.Y, workPos.Y, workSize.Y));

    private static float Fit(float pos, float size, float workPos, float workSize) =>
        MathF.Max(workPos, MathF.Min(pos, workPos + workSize - size));
}
