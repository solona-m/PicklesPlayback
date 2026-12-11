using System;
using System.Diagnostics;

namespace PicklesPlayback.Playback;

/// <summary>Monotonic time, so hitches and alt-tab don't skew song ends.</summary>
public interface IClock
{
    TimeSpan Now { get; }
}

internal sealed class StopwatchClock : IClock
{
    private readonly Stopwatch watch = Stopwatch.StartNew();

    public TimeSpan Now => watch.Elapsed;
}

public interface IGameState
{
    bool PlayerPresent { get; }

    /// <summary>Logged in (false at the title screen and character select); stays true through a zone change.</summary>
    bool LoggedIn { get; }
}
