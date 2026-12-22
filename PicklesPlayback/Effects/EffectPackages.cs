using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>
/// Fetches a package from Pickles' site: its manifest (the sibling .json, or the zip's own copy for the tiny game-effect
/// zips) and its zip, whose sha256 and size must match the catalogue. Only the files the manifest lists are read from the
/// zip, each checked against its sha256, into the updater's object store.
/// </summary>
public static class EffectPackages
{
    public const long TinyZip = 64 * 1024;

    public static async Task<EffectManifest> Manifest(IUpdateSource source, CatalogueEffect e, CancellationToken ct)
    {
        UpdateException? sibling;
        try { return EffectManifestFormat.Parse(await source.Get(e.ManifestPath, EffectManifestFormat.MaxBytes, ct).ConfigureAwait(false), e); }
        catch (UpdateException x) { sibling = x; }
        catch (System.Net.Http.HttpRequestException x) when (UpdateProblems.From(x) == UpdateProblem.NotFound) { sibling = new UpdateException(UpdateProblem.NotFound); }
        // only a missing sibling falls back to the zip (a game effect's); a bad one is refused before any zip is fetched
        if (e.PackageSize > TinyZip || sibling.Problem != UpdateProblem.NotFound) throw sibling;
        // a game effect's zip is a few hundred bytes and carries its manifest
        var zip = await source.Get(e.Package, e.PackageSize, ct).ConfigureAwait(false);
        if (zip.LongLength != e.PackageSize || UpdateFormats.Sha256(zip) != e.PackageSha256) throw new UpdateException(UpdateProblem.ShaMismatch);
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var entry = archive.GetEntry(e.OptionId + ".json") ?? throw sibling;
        if (entry.Length > EffectManifestFormat.MaxBytes) throw new UpdateException(UpdateProblem.BadManifest);
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return EffectManifestFormat.Parse(ms.ToArray(), e);
    }

    /// <summary>Downloads the zip (checked against the catalogue) and puts each listed file not yet stored into <paramref name="objects"/>.</summary>
    public static async Task Fetch(IUpdateSource source, CatalogueEffect e, EffectManifest m, IEnumerable<PackageFile> needed, ObjectStore objects,
                                   CancellationToken ct)
    {
        var want = needed.Where(f => !objects.Has(f.Sha256, f.Size)).ToList();
        if (want.Count == 0) return;
        Directory.CreateDirectory(objects.Directory);
        string zipPath = Path.Combine(objects.Directory, e.PackageSha256 + ".zip.part");
        try
        {
            await source.Download(e.Package, zipPath, e.PackageSize, ct).ConfigureAwait(false);
            if (new FileInfo(zipPath).Length != e.PackageSize || Fingerprinter.HashFile(zipPath) != e.PackageSha256)
                throw new UpdateException(UpdateProblem.ShaMismatch);
            using var archive = ZipFile.OpenRead(zipPath);
            var byKey = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
                if (ModPaths.SafeRelative(entry.FullName, upstream: true)) byKey.TryAdd(ModPaths.Norm(entry.FullName), entry);
            foreach (var f in want)
            {
                ct.ThrowIfCancellationRequested();
                if (!byKey.TryGetValue(f.Key, out var entry) || entry.Length != f.Size) throw new UpdateException(UpdateProblem.BadManifest, "a file is missing from the zip");
                string part = objects.PathOf(f.Sha256) + ".part";
                try
                {
                    using (var from = entry.Open())
                    using (var to = File.Create(part))
                        await CopyCapped(from, to, f.Size, ct).ConfigureAwait(false);
                    if (Fingerprinter.HashFile(part) != f.Sha256) throw new UpdateException(UpdateProblem.ShaMismatch);
                    File.Move(part, objects.PathOf(f.Sha256), overwrite: true);
                }
                finally
                {
                    if (File.Exists(part)) File.Delete(part);
                }
            }
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    private static async Task CopyCapped(Stream from, Stream to, long size, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += n;
            if (total > size) throw new UpdateException(UpdateProblem.ShaMismatch);
            await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
        }
    }
}
