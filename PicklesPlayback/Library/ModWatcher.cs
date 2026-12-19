using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Library;

/// <summary>Notices edits to the chosen song mods' JSON files (the editor writes them without telling Penumbra).</summary>
internal interface IModWatcher : IDisposable
{
    /// <summary>Watches exactly these mod folders under the root (top level, *.json only).</summary>
    void Watch(string modRoot, IReadOnlyCollection<string> modDirectories);

    /// <summary>True once per burst of changes since the last call. Safe from any thread.</summary>
    bool TakeChanged();
}

internal sealed class ModWatcher(ILogSink log) : IModWatcher
{
    private readonly List<FileSystemWatcher> watchers = new();
    private readonly Dictionary<string, DateTime> armed = new(StringComparer.Ordinal);   // folder -> creation time when armed
    private string watchedKey = "";
    private int changed;
    private int broken;

    public void Watch(string modRoot, IReadOnlyCollection<string> modDirectories)
    {
        string key = modRoot + "|" + string.Join("|", modDirectories.OrderBy(d => d, StringComparer.Ordinal));
        // Re-arm when the set changed, a watcher reported an error, or a folder appeared or was recreated.
        bool same = key == watchedKey && Volatile.Read(ref broken) == 0
                    && modDirectories.All(d => Unchanged(modRoot, d));
        if (same) return;
        StopAll();
        ArmRuns++;
        Interlocked.Exchange(ref broken, 0);
        watchedKey = key;
        foreach (var dir in modDirectories)
        {
            string path = Path.Combine(modRoot, dir);
            try
            {
                if (!Directory.Exists(path)) continue;
                var w = new FileSystemWatcher(path, "*.json")
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 16 * 1024,
                };
                w.Changed += OnChange;
                w.Created += OnChange;
                w.Deleted += OnChange;
                w.Renamed += OnChange;
                w.Error += (_, _) => OnWatcherError();
                w.EnableRaisingEvents = true;
                watchers.Add(w);
                armed[dir] = Directory.GetCreationTimeUtc(path);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                log.Debug("[Pickles] Can't watch a song mod folder: " + LogText.Describe(e));
            }
        }
    }

    private bool Unchanged(string root, string dir)
    {
        string path = Path.Combine(root, dir);
        bool exists = Directory.Exists(path);
        if (!armed.TryGetValue(dir, out var created)) return !exists;
        return exists && Directory.GetCreationTimeUtc(path) == created;
    }

    private void OnChange(object sender, FileSystemEventArgs e)
    {
        // A DJ mod update's staged files, and its folder while the swap runs, are not the player's changes.
        if (ModUpdate.ModPaths.IsStaged(e.FullPath) || e is RenamedEventArgs r && ModUpdate.ModPaths.IsStaged(r.OldFullPath)) return;
        foreach (var folder in suppressed.Keys)
            if (e.FullPath.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return;
        Interlocked.Exchange(ref changed, 1);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> suppressed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>While a DJ mod update swaps files in <paramref name="folder"/>, changes there are ignored (one rescan follows).</summary>
    public static void Suppress(string folder, bool on)
    {
        string key = System.IO.Path.GetFullPath(folder).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        if (on) suppressed[key] = 0;
        else suppressed.TryRemove(key, out _);
    }

    /// <summary>Overflow or a lost folder: assume something changed, and re-arm on the next Watch.</summary>
    internal void OnWatcherError()
    {
        Interlocked.Exchange(ref changed, 1);
        Interlocked.Exchange(ref broken, 1);
    }

    public bool TakeChanged() => Interlocked.Exchange(ref changed, 0) == 1;

    internal int ArmedCount => watchers.Count;

    internal int ArmRuns { get; private set; }

    private void StopAll()
    {
        foreach (var w in watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); }
            catch (Exception) { /* already gone */ }
        }
        watchers.Clear();
        armed.Clear();
        watchedKey = "";
    }

    public void Dispose() => StopAll();
}
