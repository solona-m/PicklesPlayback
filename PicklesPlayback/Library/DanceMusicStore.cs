using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;
using PicklesPlayback.ModUpdate.Wings;

namespace PicklesPlayback.Library;

/// <summary>
/// Reads which music the queue's dances bring (<see cref="DanceMusic"/>), in the background: only a dance file's timeline, and a
/// file whose size and last write are unchanged isn't read again. <see cref="Request"/>, <see cref="Poll"/>, <see cref="Of"/>
/// and <see cref="Cancel"/> run on the framework thread and do no IO. The last results stay in use while a pass runs. Log
/// lines carry counts only.
/// </summary>
internal sealed class DanceMusicStore
{
    private sealed class Keys : IEqualityComparer<(string Mod, string Source)>
    {
        public bool Equals((string Mod, string Source) a, (string Mod, string Source) b) =>
            string.Equals(a.Mod, b.Mod, StringComparison.Ordinal) && string.Equals(a.Source, b.Source, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Mod, string Source) k) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(k.Mod), StringComparer.OrdinalIgnoreCase.GetHashCode(k.Source));
    }

    public static readonly IEqualityComparer<(string Mod, string Source)> KeyComparer = new Keys();

    private readonly ILogSink log;
    private readonly Func<Func<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>, Task<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>> run;
    private readonly Func<string, byte[]> read;

    // Background only, one pass at a time: full path -> its music at that size and last write.
    private Dictionary<string, (long Length, DateTime LastWriteUtc, IReadOnlyList<string> Music)> cache = new(StringComparer.OrdinalIgnoreCase);

    // Framework thread.
    private Dictionary<(string Mod, string Source), IReadOnlyList<string>> current = new(KeyComparer);
    private Task<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>? running;
    private (string ModRoot, IReadOnlyList<(string Mod, string Source)> Files)? queued;
    private readonly CancellationTokenSource stop = new();

    /// <param name="run">Runs a pass (default: a worker); tests pass a synchronous or deferred one.</param>
    /// <param name="read">A dance file's timeline (default <see cref="PapFile.ReadTimeline"/>).</param>
    public DanceMusicStore(ILogSink log,
                           Func<Func<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>, Task<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>>? run = null,
                           Func<string, byte[]>? read = null)
    {
        this.log = log;
        this.run = run ?? Task.Run;
        this.read = read ?? PapFile.ReadTimeline;
    }

    /// <summary>A dance file's music paths (none for one that can't be read), or null: not read yet.</summary>
    public IReadOnlyList<string>? Of(string mod, string source) => current.GetValueOrDefault((mod, source));

    /// <summary>The files to know about from now on. A running pass finishes first; its results count.</summary>
    public void Request(string modRoot, IReadOnlyList<(string Mod, string Source)> files)
    {
        if (!stop.IsCancellationRequested) queued = (modRoot, files);
    }

    /// <summary>Publishes a finished pass and starts a queued one.</summary>
    public void Poll()
    {
        Drain();
        if (running != null || queued is not { } q || stop.IsCancellationRequested) return;
        queued = null;
        var token = stop.Token;
        running = run(() => Pass(q.ModRoot, q.Files, token));
        Drain();
    }

    /// <summary>For unload, and final. Returns the running task.</summary>
    public Task? Cancel()
    {
        queued = null;
        stop.Cancel();
        return running;
    }

    private void Drain()
    {
        if (running is not { IsCompleted: true } done) return;
        running = null;
        if (done.IsFaulted) log.Debug("[Pickles] Dance music: the pass failed (" + done.Exception!.GetBaseException().GetType().Name + ").");
        if (!stop.IsCancellationRequested && done.IsCompletedSuccessfully && done.Result is { } found) current = found;
    }

    // Background. Every file access of the store happens here.
    private Dictionary<(string Mod, string Source), IReadOnlyList<string>>? Pass(string modRoot, IReadOnlyList<(string Mod, string Source)> files, CancellationToken token)
    {
        var found = new Dictionary<(string Mod, string Source), IReadOnlyList<string>>(KeyComparer);
        var next = new Dictionary<string, (long, DateTime, IReadOnlyList<string>)>(StringComparer.OrdinalIgnoreCase);
        int reads = 0, unusable = 0;
        foreach (var (mod, source) in files)
        {
            if (token.IsCancellationRequested) return null;
            IReadOnlyList<string> music = Array.Empty<string>();
            try
            {
                if (!SongSource.TryResolve(modRoot, mod, source, out string full) || new FileInfo(full) is not { Exists: true } info) unusable++;
                else
                {
                    var (length, written) = (info.Length, info.LastWriteTimeUtc);
                    if (cache.TryGetValue(full, out var hit) && hit.Length == length && hit.LastWriteUtc == written) music = hit.Music;
                    else
                    {
                        reads++;
                        try { music = DanceMusic.Of(read(full)); }
                        catch (WingFormatException) { unusable++; }   // kept as "none" until the file changes
                    }
                    next[full] = (length, written, music);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unusable++; }   // read again next pass
            found[(mod, source)] = music;
        }
        cache = next;
        log.Debug($"[Pickles] Dance music: {files.Count} dance files, {reads} read, {found.Values.Count(m => m.Count > 0)} with music of their own, {unusable} unusable.");
        return found;
    }
}
