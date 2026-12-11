using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Playback;

/// <summary>Why a seek's cut wasn't made.</summary>
public enum SeekFailure { None, Unsupported, ReadFailed, PastEnd }

/// <summary>
/// A cut: each of the song's .scd game paths → the absolute path of the file written for it, and where in the song it
/// really starts. <see cref="Files"/> is empty when the cut failed.
/// </summary>
internal sealed record SeekCut(bool Ok, IReadOnlyDictionary<string, string> Files, TimeSpan Start, SeekFailure Failure)
{
    public static SeekCut Fail(SeekFailure failure) => new(false, new Dictionary<string, string>(), TimeSpan.Zero, failure);
}

/// <summary>The files a seek plays: written on a cut, deleted once Penumbra and the game are off them. Never throws.</summary>
internal interface ISeekFiles
{
    /// <summary>Cuts the rest of the song from the point. The mod folder and sources both come from <paramref name="resolved"/>.</summary>
    SeekCut Cut(Song resolved, TimeSpan position);

    /// <summary>Deletes a cut that was never used.</summary>
    void Discard(SeekCut cut);

    /// <summary>Deletes every cut file but <paramref name="current"/>'s (null: all of them); retries any it couldn't before.</summary>
    void KeepOnly(SeekCut? current);

    /// <summary>Deletes every cut file (unload).</summary>
    void DeleteAll();
}

/// <summary>
/// Cut files under the plugin's config folder (<c>seek\seek-&lt;guid&gt;.scd</c>). The source comes from the mod's own
/// Files map, so it's untrusted: it must resolve strictly inside the mod folder, which must sit inside the mod root, and
/// it's capped in size. A delete that fails (the game may still hold the file) is retried at the next cleanup, and
/// leftovers from a crash are swept when the plugin starts. Log lines never carry a path.
/// </summary>
internal sealed class SeekFileStore : ISeekFiles
{
    public const long MaxSourceBytes = 64L * 1024 * 1024;
    private const string Prefix = "seek-";

    private readonly Func<string?> modRoot;
    private readonly string cutDir;
    private readonly ILogSink log;
    private readonly long maxSourceBytes;
    private readonly HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);   // written, not yet deleted

    public SeekFileStore(Func<string?> modRoot, string cutDir, ILogSink log, long maxSourceBytes = MaxSourceBytes)
    {
        this.modRoot = modRoot;
        this.cutDir = Path.GetFullPath(cutDir);
        this.log = log;
        this.maxSourceBytes = maxSourceBytes;
        Sweep();
    }

    private void Sweep()
    {
        try
        {
            if (!Directory.Exists(cutDir)) return;
            foreach (var f in Directory.GetFiles(cutDir, Prefix + "*.scd"))
                if (!TryDelete(f)) files.Add(f);   // still held: the next cleanup tries again
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Warning("[Pickles] Couldn't clear old seek files: " + LogText.Describe(e));
        }
    }

    public SeekCut Cut(Song resolved, TimeSpan position)
    {
        var written = new List<string>();
        var result = CutCore(resolved, position, written);
        if (!result.Ok)
            foreach (var w in written)
                if (!TryDelete(w)) files.Add(w);
        return result;
    }

    private SeekCut CutCore(Song song, TimeSpan position, List<string> written)
    {
        if (song.SongFiles is not { Count: > 0 } sources) return SeekCut.Fail(SeekFailure.ReadFailed);
        string? root = modRoot();
        if (root == null || !ModReader.TryResolve(root, song.Key.ModDirectory, out string modPath))
        {
            log.Warning("[Pickles] Seek: the song's mod folder isn't inside the Penumbra mod folder.");
            return SeekCut.Fail(SeekFailure.ReadFailed);
        }

        var bySource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // resolved source → cut file
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        TimeSpan? start = null;
        foreach (var (gamePath, source) in sources)
        {
            if (!TryResolveSource(modPath, source, out string full))
            {
                log.Warning("[Pickles] Seek: the song's file path leaves its mod folder.");
                return SeekCut.Fail(SeekFailure.ReadFailed);
            }
            if (!bySource.TryGetValue(full, out string? cutFile))
            {
                if (!TryRead(full, out byte[]? data)) return SeekCut.Fail(SeekFailure.ReadFailed);
                var r = ScdCutter.Cut(data, position);
                if (r.Error != ScdCutError.None)
                {
                    log.Info($"[Pickles] Seek: the song's file can't be cut ({r.Error}).");
                    return SeekCut.Fail(r.Error == ScdCutError.PastEnd ? SeekFailure.PastEnd : SeekFailure.Unsupported);
                }
                cutFile = Path.Combine(cutDir, Prefix + Guid.NewGuid().ToString("N") + ".scd");
                try
                {
                    Directory.CreateDirectory(cutDir);
                    File.WriteAllBytes(cutFile, r.Data!);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    log.Warning("[Pickles] Seek: couldn't write the cut: " + LogText.Describe(e));
                    written.Add(cutFile);
                    return SeekCut.Fail(SeekFailure.ReadFailed);
                }
                written.Add(cutFile);
                files.Add(cutFile);
                bySource[full] = cutFile;
                start ??= r.Start;
            }
            map[gamePath] = cutFile;
        }
        return new SeekCut(true, map, start ?? TimeSpan.Zero, SeekFailure.None);
    }

    // A Files value is relative to the mod folder; anything rooted, with a drive or a UNC prefix, or climbing out is refused.
    private static bool TryResolveSource(string modPath, string source, out string full)
    {
        full = "";
        string s = source.Replace('/', '\\');
        if (s.Length == 0 || s.StartsWith('\\') || s.Contains(':') || Path.IsPathRooted(s)) return false;
        return ModReader.TryResolve(modPath, s, out full) && !ThroughLink(modPath, full);
    }

    // A junction or symlink inside the mod folder could point anywhere: the source and every folder up to the mod
    // folder must be plain. A component that can't be checked counts as a link.
    private static bool ThroughLink(string modPath, string full)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modPath));
        for (string? p = full; p != null && p.Length > root.Length; p = Path.GetDirectoryName(p))
        {
            try
            {
                if (!File.Exists(p) && !Directory.Exists(p)) continue;
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return true;
            }
        }
        return false;
    }

    private bool TryRead(string path, out byte[]? data)
    {
        data = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > maxSourceBytes)
            {
                log.Info($"[Pickles] Seek: the song's file is over {maxSourceBytes / (1024 * 1024)} MB.");
                return false;
            }
            data = new byte[fs.Length];
            fs.ReadExactly(data);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            log.Warning("[Pickles] Seek: couldn't read the song's file: " + LogText.Describe(e));
            return false;
        }
    }

    public void Discard(SeekCut cut)
    {
        foreach (var f in cut.Files.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            if (TryDelete(f)) files.Remove(f);
    }

    public void KeepOnly(SeekCut? current)
    {
        var keep = new HashSet<string>(current?.Files.Values ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.ToList())
        {
            if (keep.Contains(f)) continue;
            if (TryDelete(f)) files.Remove(f);
        }
    }

    public void DeleteAll() => KeepOnly(null);

    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);   // a missing file is no error
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;   // its folder is gone (or never was: a write that failed), so the file is too
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Seek: a cut file is still in use: " + e.GetType().Name);
            return false;
        }
    }
}
