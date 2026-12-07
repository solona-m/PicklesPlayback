using System;
using System.Collections.Generic;
using System.Numerics;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

internal enum TourTarget { NowPlaying, Filters, Songs, Queue, SavedQueues, Settings }

internal sealed record TourStep(TourTarget Target, string Title, string Body);

internal readonly record struct TourRect(Vector2 Min, Vector2 Max);

/// <summary>The first-run feature tour: which step shows, where its area is this frame, and when it ends.</summary>
internal sealed class TourViewModel(Action<EditCommand> post)
{
    public static readonly IReadOnlyList<TourStep> Steps = new TourStep[]
    {
        new(TourTarget.NowPlaying, Messages.TourNowPlayingTitle, Messages.TourNowPlayingBody),
        new(TourTarget.Filters, Messages.TourFiltersTitle, Messages.TourFiltersBody),
        new(TourTarget.Songs, Messages.TourSongsTitle, Messages.TourSongsBody),
        new(TourTarget.Queue, Messages.TourQueueTitle, Messages.TourQueueBody),
        new(TourTarget.SavedQueues, Messages.TourSavedTitle, Messages.TourSavedBody),
        new(TourTarget.Settings, Messages.TourSettingsTitle, Messages.TourSettingsBody),
    };

    // Built once, so drawing the counter allocates nothing.
    private static readonly string[] Counters = BuildCounters();

    private static string[] BuildCounters()
    {
        var c = new string[Steps.Count];
        for (int i = 0; i < c.Length; i++) c[i] = $"Step {i + 1} of {Steps.Count}";
        return c;
    }

    private readonly TourRect?[] marks = new TourRect?[Steps.Count];
    private bool ended;   // finished, skipped or closed this session: never auto-starts again

    public bool Active { get; private set; }
    public int Step { get; private set; }
    public TourStep Current => Steps[Step];
    public string Counter => Counters[Step];
    public bool CanGoBack => Step > 0;
    public bool IsLast => Step == Steps.Count - 1;
    public string NextLabel => IsLast ? Messages.TourDone : Messages.TourNext;

    /// <summary>Starts the tour the first time it's ready and not yet seen. Never ends one.</summary>
    public void Sync(bool ready, bool tourSeen)
    {
        if (Active || ended || tourSeen || !ready) return;
        Active = true;
        Step = 0;
    }

    /// <summary>Replay from step 1; changes nothing saved.</summary>
    public void Start()
    {
        Active = true;
        Step = 0;
    }

    public void Next()
    {
        if (!Active) return;
        if (IsLast) End();
        else Step++;
    }

    public void Back()
    {
        if (Active && Step > 0) Step--;
    }

    public void Skip()
    {
        if (Active) End();
    }

    /// <summary>Closing the window mid-tour counts as a skip.</summary>
    public void WindowClosed() => Skip();

    private void End()
    {
        Active = false;
        ended = true;
        post(new EditCommand.MarkTourSeen());
    }

    public void BeginFrame() => Array.Clear(marks);

    public void Mark(TourTarget t, Vector2 min, Vector2 max) => marks[(int)t] = new TourRect(min, max);

    /// <summary>The current step's area as drawn this frame, or null when it wasn't drawn.</summary>
    public TourRect? Spotlight => marks[(int)Current.Target];
}

/// <summary>Where the tour card goes; pure, so it can be tested without ImGui.</summary>
internal static class TourLayout
{
    /// <summary>The part of <paramref name="r"/> inside the window, or null when none of it is.</summary>
    public static TourRect? Clamp(TourRect r, Vector2 winMin, Vector2 winMax)
    {
        var min = Vector2.Max(r.Min, winMin);
        var max = Vector2.Min(r.Max, winMax);
        return max.X > min.X && max.Y > min.Y ? new TourRect(min, max) : null;
    }

    public static float CardWidth(float preferred, Vector2 winMin, Vector2 winMax) => MathF.Min(preferred, winMax.X - winMin.X);

    /// <summary>Never taller than the window (large font scales), so the card can't add a scrollbar.</summary>
    public static float CardHeight(float measured, Vector2 winMin, Vector2 winMax) => MathF.Min(measured, winMax.Y - winMin.Y);

    /// <summary>Below the target, else above, else right, else left; centred with no target. Always inside the window.</summary>
    public static Vector2 PlaceCard(Vector2 cardSize, TourRect? target, Vector2 winMin, Vector2 winMax, float gap)
    {
        Vector2 pos;
        if (target is not { } t) pos = (winMin + winMax) / 2 - cardSize / 2;
        else if (t.Max.Y + gap + cardSize.Y <= winMax.Y) pos = new Vector2(t.Min.X, t.Max.Y + gap);
        else if (t.Min.Y - gap - cardSize.Y >= winMin.Y) pos = new Vector2(t.Min.X, t.Min.Y - gap - cardSize.Y);
        else if (t.Max.X + gap + cardSize.X <= winMax.X) pos = new Vector2(t.Max.X + gap, t.Min.Y);
        else if (t.Min.X - gap - cardSize.X >= winMin.X) pos = new Vector2(t.Min.X - gap - cardSize.X, t.Min.Y);
        else
        {
            // No side fits (large font, small window): the clamped side that hides least of the target.
            pos = Inside(new Vector2(t.Min.X, t.Max.Y + gap), cardSize, winMin, winMax);
            float best = Overlap(pos, cardSize, t);
            foreach (var c in (ReadOnlySpan<Vector2>)[new(t.Min.X, t.Min.Y - gap - cardSize.Y), new(t.Max.X + gap, t.Min.Y), new(t.Min.X - gap - cardSize.X, t.Min.Y)])
            {
                var p = Inside(c, cardSize, winMin, winMax);
                float o = Overlap(p, cardSize, t);
                if (o < best) (pos, best) = (p, o);
            }
        }
        return Inside(pos, cardSize, winMin, winMax);
    }

    // Pinned at min when the card is bigger than the window.
    private static Vector2 Inside(Vector2 pos, Vector2 size, Vector2 winMin, Vector2 winMax) =>
        new(MathF.Max(winMin.X, MathF.Min(pos.X, winMax.X - size.X)), MathF.Max(winMin.Y, MathF.Min(pos.Y, winMax.Y - size.Y)));

    private static float Overlap(Vector2 pos, Vector2 size, TourRect t)
    {
        var d = Vector2.Min(pos + size, t.Max) - Vector2.Max(pos, t.Min);
        return d.X > 0 && d.Y > 0 ? d.X * d.Y : 0;
    }
}
