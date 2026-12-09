using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PicklesPlayback.Logging;

internal enum LogSaveOutcome { Saved, LogNotFound, Failed }

internal sealed record LogSaveResult(LogSaveOutcome Outcome, string? FileName = null, int Lines = 0, string? Detail = null);

/// <summary>Writes Cue-cumber's dalamud.log entries for the last <see cref="LogCapture.Window"/> into a folder. File IO only; no Dalamud objects, so it runs off the UI thread.</summary>
/// <remarks>The file's header is English on purpose: it is diagnostic data for whoever reads the bug report.</remarks>
internal sealed class LogSaver(IReadOnlyList<string> logDirectories, int build, string version, Func<DateTimeOffset> now,
                               Func<string, Stream>? createNew = null, IReadOnlyList<string>? redact = null)
{
    public const string LogName = "dalamud.log";
    public const string OldLogName = "dalamud.old.log";
    private const int MaxNumber = 99;

    private readonly Func<string, Stream> createNew = createNew ?? (path => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));

    /// <summary>Where dalamud.log can be: the launcher's folder (the parent of pluginConfigs), then its logs folder (XL Core).</summary>
    public static IReadOnlyList<string> CandidateDirectories(string pluginConfigFile)
    {
        var configs = Path.GetDirectoryName(pluginConfigFile);
        var root = configs == null ? null : Path.GetDirectoryName(configs);
        return root == null ? [] : [root, Path.Combine(root, "logs")];
    }

    /// <summary>The names to take out of the file: the Windows user name and the profile folder's name (they can differ).</summary>
    public static IReadOnlyList<string> UserNames() =>
        [Environment.UserName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'))];

    public LogSaveResult Save(string folder, DateTimeOffset requestedAt)
    {
        try
        {
            // An empty or relative folder would land in the game's working folder, which the status line never names.
            if (!Path.IsPathFullyQualified(folder)) return new LogSaveResult(LogSaveOutcome.Failed, Detail: "the folder isn't a full path");
            var dir = logDirectories.FirstOrDefault(d => File.Exists(Path.Combine(d, LogName)));
            if (dir == null) return new LogSaveResult(LogSaveOutcome.LogNotFound);
            var since = requestedAt - LogCapture.Window;
            var captured = LogCapture.Select(Lines(dir, since), since, redact: redact);
            return Write(folder, requestedAt, since, captured);
        }
        catch (Exception e)
        {
            return new LogSaveResult(LogSaveOutcome.Failed, Detail: LogText.Describe(e));
        }
    }

    // The current log's tail, after the old log's tail when the current session began inside the window.
    private static IEnumerable<string> Lines(string dir, DateTimeOffset since)
    {
        string current = Path.Combine(dir, LogName), old = Path.Combine(dir, OldLogName);
        if (FirstEntry(current) is { } first && first > since && File.Exists(old))
            foreach (var line in Tail(old, since)) yield return line;
        foreach (var line in Tail(current, since)) yield return line;
    }

    private static Stream OpenShared(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static IEnumerable<string> Tail(string path, DateTimeOffset since)
    {
        using var s = OpenShared(path);
        foreach (var line in LogCapture.ReadLines(s, LogCapture.StartOffset(s, since))) yield return line;
    }

    private static DateTimeOffset? FirstEntry(string path)
    {
        using var s = OpenShared(path);
        foreach (var line in LogCapture.ReadLines(s, 0).Take(1000))
            if (LogCapture.TryParseTimestamp(line, out var at)) return at;
        return null;
    }

    private LogSaveResult Write(string folder, DateTimeOffset requestedAt, DateTimeOffset since, CapturedLines captured)
    {
        string name = LogCapture.FileName(requestedAt);
        string stem = name[..^".log".Length];
        for (int n = 1; n <= MaxNumber; n++)
        {
            string candidate = n == 1 ? name : $"{stem} ({n}).log";
            string path = Path.Combine(folder, candidate);
            Stream stream;
            try { stream = createNew(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && (File.Exists(path) || Directory.Exists(path))) { continue; }   // taken: never overwrite
            try
            {
                using (stream)
                using (var w = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    foreach (var line in Header(since, captured)) w.WriteLine(line);
                    foreach (var line in captured.Lines) w.WriteLine(line);
                }
            }
            catch
            {
                try { File.Delete(path); } catch (Exception) { /* best effort: the failure below is what matters */ }
                throw;
            }
            return new LogSaveResult(LogSaveOutcome.Saved, candidate, captured.Lines.Count);
        }
        return new LogSaveResult(LogSaveOutcome.Failed, Detail: $"{name} and its numbered copies up to ({MaxNumber}) already exist");
    }

    private IEnumerable<string> Header(DateTimeOffset since, CapturedLines captured)
    {
        const string format = "yyyy-MM-dd HH:mm:ss zzz";
        var c = CultureInfo.InvariantCulture;
        yield return $"Cue-cumber build {build} ({version}): {LogName} entries from {since.ToLocalTime().ToString(format, c)} to {now().ToLocalTime().ToString(format, c)}";
        yield return "Detailed (Debug) lines are only included when Dalamud's log level, in /xldev, is Debug or lower.";
        if (captured.DroppedEntries > 0) yield return $"{captured.DroppedEntries} earlier entries left out (over the size limit).";
        if (captured.Lines.Count == 0) yield return "No Cue-cumber entries in this window.";
        yield return "";
    }
}
