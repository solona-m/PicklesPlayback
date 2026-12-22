using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Qa;

/// <summary>Keeps Cue-cumber's latest log lines for the harness: dalamud.log stops at its size cap, and its level may hide Debug lines.</summary>
internal sealed class QaLogTee(ILogSink inner, Func<DateTimeOffset> now, IReadOnlyList<string>? redact = null) : ILogSink
{
    public const int Capacity = 2000;

    private readonly Queue<(long Id, string Line)> lines = new();
    private long last;

    /// <summary>Called for every line, on whatever thread logged it.</summary>
    public Action<string>? OnLine { get; set; }

    public void Debug(string message) { Keep("DBG", message); inner.Debug(message); }
    public void Info(string message) { Keep("INF", message); inner.Info(message); }
    public void Warning(string message) { Keep("WRN", message); inner.Warning(message); }
    public void Error(string message) { Keep("ERR", message); inner.Error(message); }

    /// <summary>The lines after <paramref name="since"/> (0: all kept), with paths and the Windows user name taken out, and the id to ask from next.</summary>
    public (long Last, IReadOnlyList<string> Lines) Since(long since)
    {
        List<string> raw;
        long id;
        lock (lines)
        {
            raw = lines.Where(l => l.Id > since).Select(l => l.Line).ToList();
            id = last;
        }
        return (id, LogCapture.Select(raw, DateTimeOffset.MinValue, redact: redact).Lines);
    }

    private void Keep(string level, string message)
    {
        string line = now().ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture) + $" [{level}] [PicklesPlayback] {message}";
        lock (lines)
        {
            lines.Enqueue((++last, line));
            if (lines.Count > Capacity) lines.Dequeue();
        }
        try { OnLine?.Invoke(message); }
        catch { /* watching the log must never break logging */ }
    }
}
