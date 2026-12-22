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
/// <param name="FromCache">The fresh cached copy was used, without asking the site.</param>
public sealed record CatalogueResult(Catalogue? Catalogue, bool Offline, UpdateProblem Problem, bool FromCache = false);

/// <summary>
/// Fetches <c>catalogue/catalogue.json</c> from Pickles' site and keeps the last good copy, so the browser opens offline.
/// A copy that doesn't parse never replaces the cache.
/// </summary>
public sealed class CatalogueClient(string cacheDirectory)
{
    public const string Path = "catalogue/catalogue.json";

    private string CacheFile => System.IO.Path.Combine(cacheDirectory, "catalogue.json");

    /// <summary>How long a downloaded catalogue is used before the window asks the site again.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);

    /// <param name="force">Download even when the cached copy is fresh (Refresh).</param>
    public async Task<CatalogueResult> Load(IUpdateSource source, CancellationToken ct, bool force = false, DateTime? nowUtc = null)
    {
        if (!force && File.Exists(CacheFile) && (nowUtc ?? DateTime.UtcNow) - File.GetLastWriteTimeUtc(CacheFile) < MaxAge && Cached() is { } fresh)
            return new CatalogueResult(fresh, false, UpdateProblem.None, FromCache: true);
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
