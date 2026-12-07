using System;

namespace PicklesPlayback.Logging;

/// <summary>Lets at most one message through per interval, whatever its text, counting what it held back.</summary>
/// <remarks>One shared budget, not one per message: a failure whose text changes every frame stays bounded too.</remarks>
internal sealed class RepeatLimiter(TimeSpan interval, Func<TimeSpan> now)
{
    private TimeSpan? last;
    private int held;

    public bool Allow(out int suppressed)
    {
        var t = now();
        if (last is { } l && t - l < interval)
        {
            held++;
            suppressed = 0;
            return false;
        }
        suppressed = held;
        held = 0;
        last = t;
        return true;
    }
}
