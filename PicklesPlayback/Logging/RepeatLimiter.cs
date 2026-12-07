using System;
using System.Collections.Generic;

namespace PicklesPlayback.Logging;

/// <summary>Lets the same message through at most once per interval, counting what it held back.</summary>
internal sealed class RepeatLimiter(TimeSpan interval, Func<TimeSpan> now)
{
    private readonly Dictionary<string, (TimeSpan Last, int Suppressed)> seen = new(StringComparer.Ordinal);

    public bool Allow(string key, out int suppressed)
    {
        var t = now();
        if (seen.TryGetValue(key, out var s) && t - s.Last < interval)
        {
            seen[key] = (s.Last, s.Suppressed + 1);
            suppressed = 0;
            return false;
        }
        suppressed = s.Suppressed;
        if (seen.Count > 64) seen.Clear();   // distinct failures are few; keep it bounded anyway
        seen[key] = (t, 0);
        return true;
    }
}
