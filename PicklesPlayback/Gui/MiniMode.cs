using System;
using System.Globalization;
using System.Numerics;

namespace PicklesPlayback.Gui;

/// <summary>The mini player's metrics at one UI scale.</summary>
internal readonly record struct MiniLook(float Margin, float Rounding, Vector2 Padding, Vector2 ItemSpacing);

/// <summary>Where a window was, how big it was, and whether positions were OS screen coordinates (multi-monitor windows on).</summary>
internal readonly record struct WindowPlace(Vector2 Pos, Vector2 Size, bool OwnViewports);

/// <summary>
/// Whether the main window shows the mini player, the full size to bring back and where each window last was. Lasts for
/// the session only.
/// </summary>
internal sealed class MiniMode
{
    // The borderless panel, at UI scale 1 (see Look).
    public const float Margin = 3;        // window edge to panel edge; the shadow sits in it
    public const float Rounding = 12;
    public static readonly Vector2 Padding = new(10, 10);
    public static readonly Vector2 ItemSpacing = new(6, 4);

    /// <summary>The accent rim, outermost first: inset from the panel edge, alpha, thickness.</summary>
    public static readonly (float Inset, float Alpha, float Thickness)[] RimLayers = { (0, 0.9f, 1.5f), (2, 0.30f, 2f), (4, 0.12f, 2f) };

    /// <summary>The metrics scaled for Dalamud's global UI scale; a scale of 0 or less counts as 1.</summary>
    public static MiniLook Look(float scale)
    {
        if (scale <= 0) scale = 1;
        return new(Margin * scale, Rounding * scale, Padding * scale, ItemSpacing * scale);
    }

    /// <summary>The window rect deflated by <paramref name="margin"/> on every side.</summary>
    public static (Vector2 Min, Vector2 Max) PanelRect(Vector2 windowPos, Vector2 windowSize, float margin) =>
        (windowPos + new Vector2(margin), windowPos + windowSize - new Vector2(margin));

    /// <summary>Whether the content's corner, <c>padding - margin</c> in from the panel's, lies inside its rounded corner.</summary>
    public static bool ChildInsidePanel(float margin, float padding, float rounding) =>
        padding - margin >= rounding * (1 - 1 / MathF.Sqrt(2));

    private Vector2 fullSize;
    private Vector2? restore;
    private WindowPlace? fullPlace, miniPlace, pending;

    /// <summary>How much wider than its settled width a mini rect may be and still count as settled.</summary>
    public const float SettledSlack = 1.15f;

    public bool IsMini { get; private set; }

    /// <summary>
    /// Switches to the mini player, remembering where the full window was and its size, and arms the mini player's last
    /// place (none on the first minimize of a session). Already mini: keeps the first size and place.
    /// </summary>
    public void Minimize(WindowPlace full)
    {
        if (IsMini) return;
        fullPlace = full;
        fullSize = full.Size;
        restore = null;
        pending = miniPlace;
        IsMini = true;
    }

    /// <summary>
    /// Back to the full window; the saved size is handed out once by <see cref="TakeRestoreSize"/> and its place by
    /// <see cref="TakePlace"/>. Remembers the mini player's place, unless the rect is wider than
    /// <paramref name="miniWidthLimit"/> allows: auto-resize hadn't settled, so the previous place is kept.
    /// </summary>
    public void Maximize(WindowPlace mini, float miniWidthLimit)
    {
        if (!IsMini) return;
        IsMini = false;
        restore = fullSize;
        if (mini.Size.X <= miniWidthLimit * SettledSlack) miniPlace = mini;
        pending = fullPlace;
    }

    /// <summary>
    /// The place to put the window at on the first frame after a switch, once. A place stored under the other
    /// multi-monitor setting means other coordinates: a mini place is dropped (null), a full place becomes
    /// <paramref name="currentPos"/> with its size, so it is still kept on screen.
    /// </summary>
    public WindowPlace? TakePlace(bool ownViewports, Vector2 currentPos)
    {
        if (pending is not { } place) return null;
        pending = null;
        if (place.OwnViewports == ownViewports) return place;
        return IsMini ? null : new WindowPlace(currentPos, place.Size, ownViewports);
    }

    /// <summary>
    /// Where to put a window: moved into the work area when positions are inside the game window; as stored when they
    /// are OS screen coordinates (ImGui keeps such windows reachable on their monitor).
    /// </summary>
    public static Vector2 PlaceAt(WindowPlace place, Vector2 workPos, Vector2 workSize) =>
        place.OwnViewports ? place.Pos : FitInside(place.Pos, place.Size, workPos, workSize);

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

    /// <summary>
    /// Cuts <paramref name="text"/> to one line of <paramref name="maxWidth"/>, ending in "…", never splitting a
    /// character (surrogate pair or combining sequence). Just "…" when nothing else fits.
    /// </summary>
    public static (string Text, bool Cut) Ellipsize(string text, float maxWidth, Func<string, float> measure)
    {
        if (measure(text) <= maxWidth) return (text, false);
        var starts = StringInfo.ParseCombiningCharacters(text);
        int lo = 0, hi = starts.Length;   // the most whole elements that fit, with the ellipsis
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (measure(Prefix(text, starts, mid) + Ellipsis) <= maxWidth) lo = mid;
            else hi = mid - 1;
        }
        return (Prefix(text, starts, lo).TrimEnd() + Ellipsis, true);   // "Bee …" reads as a gap: "Bee…"
    }

    private const string Ellipsis = "…";

    private static string Prefix(string text, int[] starts, int elements) => elements >= starts.Length ? text : text[..starts[elements]];

    /// <summary>Whether the key chip and BPM fit on the title's line.</summary>
    public static bool ChipsBesideTitle(float titleWidth, float chipsWidth, float spacing, float avail) => titleWidth + spacing + chipsWidth <= avail;

    private static float Fit(float pos, float size, float workPos, float workSize) =>
        MathF.Max(workPos, MathF.Min(pos, workPos + workSize - size));
}
