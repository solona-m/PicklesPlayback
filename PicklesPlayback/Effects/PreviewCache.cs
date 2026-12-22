using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>
/// Preview stills and clips, cached on disk by their published path. A file must match its sha256 when the catalogue gives
/// one, and always the 16-hex prefix in its name; one that doesn't, or is over its cap, is deleted and not asked for again
/// this session. The cache is cleared when the catalogue's previews change version and trimmed to <see cref="MaxBytes"/>,
/// oldest first.
/// </summary>
public sealed class PreviewCache(string directory)
{
    public const long MaxBytes = 256L * 1024 * 1024;
    private readonly HashSet<string> failed = new(StringComparer.Ordinal);
    private readonly object sync = new();

    private string VersionFile => System.IO.Path.Combine(directory, "version.txt");

    /// <summary>Clears the cache when the catalogue's version differs from the one it was filled for.</summary>
    public void UseVersion(string version)
    {
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(VersionFile) && File.ReadAllText(VersionFile) == version) return;
            foreach (var f in Directory.EnumerateFiles(directory, "*.jpg")) TryDelete(f);
            File.WriteAllText(VersionFile, version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public string LocalPath(string published) => System.IO.Path.Combine(directory, published.Split('/')[^2] + "-" + published.Split('/')[^1]);

    /// <summary>The cached file for the published path, fetching it if needed; null when it can't be had.</summary>
    public async Task<string?> Get(IUpdateSource source, string published, string? sha256, long maxBytes, CancellationToken ct)
    {
        lock (sync) if (failed.Contains(published)) return null;
        string local = LocalPath(published);
        if (File.Exists(local))
        {
            try { File.SetLastWriteTimeUtc(local, DateTime.UtcNow); } catch (IOException) { }
            return local;
        }
        try
        {
            var data = await source.Get(published, maxBytes, ct).ConfigureAwait(false);
            var sha = UpdateFormats.Sha256(data);
            string prefix = published.Split('/')[^1][..16];
            if (data.LongLength > maxBytes || !sha.StartsWith(prefix, StringComparison.Ordinal) || sha256 != null && sha != sha256)
            {
                lock (sync) failed.Add(published);
                return null;
            }
            Directory.CreateDirectory(directory);
            UpdateStateStore.WriteAtomic(local, data);
            Trim();
            return local;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return null;   // offline or a timeout: asked again later (only a file that fails its check is given up on)
        }
    }

    private void Trim()
    {
        var files = new DirectoryInfo(directory).GetFiles("*.jpg").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        long total = 0;
        foreach (var f in files)
        {
            total += f.Length;
            if (total > MaxBytes) TryDelete(f.FullName);
        }
    }

    private static void TryDelete(string f)
    {
        try { File.Delete(f); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
