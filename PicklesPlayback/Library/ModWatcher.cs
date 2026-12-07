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
    private string watchedKey = "";
    private int changed;

    public void Watch(string modRoot, IReadOnlyCollection<string> modDirectories)
    {
        string key = modRoot + "|" + string.Join("|", modDirectories.OrderBy(d => d, StringComparer.Ordinal));
        if (key == watchedKey) return;
        StopAll();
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
                w.Error += (_, _) => Interlocked.Exchange(ref changed, 1);   // overflow: assume something changed
                w.EnableRaisingEvents = true;
                watchers.Add(w);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                log.Debug("[Pickles] Can't watch a song mod folder: " + LogText.Describe(e));
            }
        }
    }

    private void OnChange(object sender, FileSystemEventArgs e) => Interlocked.Exchange(ref changed, 1);

    public bool TakeChanged() => Interlocked.Exchange(ref changed, 0) == 1;

    private void StopAll()
    {
        foreach (var w in watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); }
            catch (Exception) { /* already gone */ }
        }
        watchers.Clear();
        watchedKey = "";
    }

    public void Dispose() => StopAll();
}
