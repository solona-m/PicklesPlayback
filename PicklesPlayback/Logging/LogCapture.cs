using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PicklesPlayback.Logging;

/// <summary>Cue-cumber's entries in a dalamud.log, for the Save logs button: header parsing, entry selection, the tail offset, the file name.</summary>
/// <remarks>
/// An entry is a header line ("yyyy-MM-dd HH:mm:ss.fff zzz [LVL] ...") plus the lines after it that don't start with one
/// (stack traces). Pure: no file system, no Dalamud.
/// </remarks>
internal static class LogCapture
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>Cap on what one capture keeps, in characters (not bytes); past it the oldest entries are dropped.</summary>
    public const int MaxChars = 16 * 1024 * 1024;

    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz";
    private const int TimestampLength = 30;
    private const int FirstStep = 1024 * 1024;
    private const int ChunkBytes = 64 * 1024;

    // Async sinks can write a line a little out of order: back off far enough to see one clearly before the window.
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    public static bool TryParseTimestamp(string line, out DateTimeOffset at)
    {
        at = default;
        return line.Length >= TimestampLength + 2 && line[TimestampLength] == ' ' && line[TimestampLength + 1] == '['
            && DateTimeOffset.TryParseExact(line.AsSpan(0, TimestampLength), TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    }

    public static bool Mentions(string line) =>
        line.Contains("PicklesPlayback", StringComparison.Ordinal) || line.Contains("Cue-cumber", StringComparison.Ordinal);

    public const string UserMark = "<user>";

    /// <summary>
    /// The entries from <paramref name="since"/> on that mention the plugin, with their continuation lines, paths stripped and
    /// every name in <paramref name="redact"/> (the Windows user name) replaced by <see cref="UserMark"/>. Path stripping
    /// alone misses a name in a path that ends at the user folder, or holds an apostrophe, or is a Unix path.
    /// </summary>
    public static CapturedLines Select(IEnumerable<string> lines, DateTimeOffset since, int maxChars = MaxChars, IEnumerable<string>? redact = null)
    {
        var names = Redactor(redact);
        var kept = new Queue<string[]>();
        long chars = 0;
        int dropped = 0;
        List<string>? entry = null;   // null: no entry yet, or the current one is before the window
        bool mentions = false;

        void Finish()
        {
            if (entry == null || !mentions) return;
            var stripped = entry.Select(l => Redact(LogText.StripPaths(l), names)).ToArray();
            kept.Enqueue(stripped);
            chars += Size(stripped);
            while (chars > maxChars && kept.Count > 0)
            {
                chars -= Size(kept.Dequeue());
                dropped++;
            }
        }

        foreach (var line in lines)
        {
            if (TryParseTimestamp(line, out var at))
            {
                Finish();
                entry = at >= since ? [line] : null;
                mentions = entry != null && Mentions(line);
            }
            else if (entry != null)
            {
                entry.Add(line);
                mentions |= Mentions(line);
            }
        }
        Finish();
        return new CapturedLines(kept.SelectMany(e => e).ToList(), dropped);
    }

    // Names under 3 characters are skipped: redacting "a" or "jo" would eat ordinary words.
    private static Regex? Redactor(IEnumerable<string>? names)
    {
        var usable = (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n) && n.Trim().Length >= 3)
                                  .Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length).ToList();
        if (usable.Count == 0) return null;
        return new Regex(@"(?<![\p{L}\p{N}])(?:" + string.Join("|", usable.Select(Regex.Escape)) + @")(?![\p{L}\p{N}])",
                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string Redact(string line, Regex? names) => names == null ? line : names.Replace(line, UserMark);

    private static long Size(string[] entry) => entry.Sum(l => (long)l.Length + 1);

    /// <summary>
    /// A byte offset to read forward from that is before every entry at or after <paramref name="since"/>: backs off from the
    /// end in doubling steps until it sees a header clearly before the window, or reaches the start. A stretch with no header
    /// never stops it.
    /// </summary>
    public static long StartOffset(Stream log, DateTimeOffset since)
    {
        long length = log.Length;
        var buffer = new byte[ChunkBytes];
        for (long step = FirstStep; ; step *= 2)
        {
            long offset = length - step;
            if (offset <= 0) return 0;
            log.Seek(offset, SeekOrigin.Begin);
            int read = ReadUpTo(log, buffer);
            if (FirstHeader(buffer, read) is { } at && at < since - Slack) return offset;
        }
    }

    private static int ReadUpTo(Stream s, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer, total, buffer.Length - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    // The first header after the first newline (the bytes before it are a partial line).
    private static DateTimeOffset? FirstHeader(byte[] buffer, int count)
    {
        int start = Array.IndexOf(buffer, (byte)'\n', 0, count) + 1;
        if (start <= 0) return null;
        var lines = Encoding.UTF8.GetString(buffer, start, count - start).Split('\n');
        for (int i = 0; i < lines.Length - 1; i++)   // the last piece may be cut off
            if (TryParseTimestamp(lines[i].TrimEnd('\r'), out var at)) return at;
        return null;
    }

    /// <summary>The lines from <paramref name="offset"/> to the end; a partial first line is skipped when the offset isn't 0.</summary>
    public static IEnumerable<string> ReadLines(Stream log, long offset)
    {
        log.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(log, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: offset == 0, leaveOpen: true);
        if (offset > 0) reader.ReadLine();
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>"Cue-cumber yyyy-MM-dd HH-mm-ss.log" in local time, Gregorian and Latin digits whatever the culture.</summary>
    public static string FileName(DateTimeOffset requestedAt) =>
        "Cue-cumber " + requestedAt.ToLocalTime().ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".log";
}

internal sealed record CapturedLines(IReadOnlyList<string> Lines, int DroppedEntries);
