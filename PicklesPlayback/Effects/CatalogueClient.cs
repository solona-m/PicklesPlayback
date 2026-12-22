using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>The catalogue as last fetched: fresh, the cached copy when offline, or nothing with the reason.</summary>
public sealed record CatalogueResult(Catalogue? Catalogue, bool Offline, UpdateProblem Problem);

/// <summary>
/// Fetches <c>catalogue/catalogue.json</c> from Pickles' site and keeps the last good copy, so the browser opens offline.
/// A copy that doesn't parse never replaces the cache.
/// </summary>
public sealed class CatalogueClient(string cacheDirectory)
{
    public const string Path = "catalogue/catalogue.json";

    private string CacheFile => System.IO.Path.Combine(cacheDirectory, "catalogue.json");

    public async Task<CatalogueResult> Load(IUpdateSource source, CancellationToken ct)
    {
        UpdateProblem problem;
        try
        {
            var data = await source.Get(Path, CatalogueFormat.MaxBytes, ct).ConfigureAwait(false);
            var catalogue = CatalogueFormat.Parse(data);
            Directory.CreateDirectory(cacheDirectory);
            UpdateStateStore.WriteAtomic(CacheFile, data);
            return new CatalogueResult(catalogue, false, UpdateProblem.None);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { problem = UpdateProblems.From(e); }
        var cached = Cached();
        return new CatalogueResult(cached, cached != null, problem);
    }

    public Catalogue? Cached()
    {
        try { return File.Exists(CacheFile) ? CatalogueFormat.Parse(File.ReadAllBytes(CacheFile)) : null; }
        catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// Preview stills and clips, cached on disk by their published path. A file must match its sha256 when the catalogue gives
/// one, and always the 16-hex prefix in its name; one that doesn't, or is over its cap, is deleted and not asked for again
/// this session. The cache is cleared when the catalogue's previews change version and trimmed to <see cref="MaxBytes"/>,
/// oldest first.
/// </summary>
public sealed class PreviewCache(string directory)
{
    public const long MaxBytes = 512L * 1024 * 1024;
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
            lock (sync) failed.Add(published);
            return null;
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

public enum EffectState { NotInstalled, Installed, FilesMissing, PartOfMod, PartOfModFilesMissing }

/// <summary>One catalogue entry against the player's copy: is it there, can it be added or taken out, and if not, why.</summary>
public sealed record EffectInfo(EffectState State, bool CanAdd, bool CanUninstall, EffectRefusal AddBlocked);

/// <summary>
/// The installed state of every catalogue entry, by presence only (AC-2): the option in meta.json and every file its
/// Files names on disk. Uninstall is offered only for what Cue-cumber recorded adding to this copy.
/// </summary>
public static class InstalledEffects
{
    public static Dictionary<string, EffectInfo> Classify(Catalogue catalogue, JsonObject meta, Func<string, bool> fileExists,
                                                         IReadOnlyDictionary<string, EffectRecord> records, string? installedVersion,
                                                         EventCopyState events)
    {
        var options = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in MetaIndex.Groups(meta))
            foreach (var o in MetaIndex.Options(g))
                if (MetaIndex.Id(o) is { Length: > 0 } id) options.TryAdd(id, o);
        EffectRefusal addBlocked = events.Manual ? EffectRefusal.ManualEventCopy
                                 : !string.Equals(installedVersion, catalogue.Version, StringComparison.Ordinal) ? EffectRefusal.VersionMismatch
                                 : EffectRefusal.None;
        var result = new Dictionary<string, EffectInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in catalogue.Effects)
        {
            bool recorded = records.TryGetValue(e.OptionId, out var r) && r.State == EffectRecord.Done && r.Action == EffectRecord.Add;
            if (!options.TryGetValue(e.OptionId, out var option))
            {
                result[e.OptionId] = new EffectInfo(EffectState.NotInstalled, addBlocked == EffectRefusal.None, false, addBlocked);
                continue;
            }
            bool files = MetaIndex.FilesValues(option).All(v => ModPaths.SafeRelative(v) && fileExists(v));
            var state = recorded ? files ? EffectState.Installed : EffectState.FilesMissing
                                 : files ? EffectState.PartOfMod : EffectState.PartOfModFilesMissing;
            result[e.OptionId] = new EffectInfo(state, false, recorded && !events.Manual, events.Manual ? EffectRefusal.ManualEventCopy : EffectRefusal.PartOfMod);
        }
        return result;
    }
}
