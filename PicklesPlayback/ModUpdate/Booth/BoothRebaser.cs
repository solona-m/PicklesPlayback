using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace PicklesPlayback.ModUpdate.Booth;

/// <summary>A changed file that may be an editor picture on a published booth. Versions: the published files to try, in order.</summary>
public sealed record BoothCandidate(ModifiedFile File, IReadOnlyList<ManifestFile> Versions, EditorRecord? Record, string Published);

/// <summary>What <see cref="BoothRebaser.Select"/> found without the network. Settled: files that are right already, by path key.</summary>
public sealed record BoothSelection(IReadOnlyList<BoothCandidate> Candidates, IReadOnlyDictionary<string, (string Sha, long Size)> Settled, int Review)
{
    public static readonly BoothSelection Nothing = new([], new Dictionary<string, (string, long)>(), 0);

    public long TargetBytes => Candidates.Sum(c => c.File.Target.Size);

    public long LargestOlder => Candidates.SelectMany(c => c.Versions.Where(v => v.Sha256 != c.File.Target.Sha256)).Select(f => f.Size).DefaultIfEmpty(0).Max();
}

/// <summary>One repaired file: what the editor's record must still say when it is applied, and what it then becomes.</summary>
public sealed record BoothRepair(EditorEdit Edit, string? RecordOriginal);

/// <summary>Files: per path key, the content the update should leave there (its own hash: already right, leave it alone).</summary>
public sealed record BoothResult(IReadOnlyDictionary<string, (string Sha, long Size)> Files, IReadOnlyList<BoothRepair> Repairs, int Review);

/// <summary>
/// Moves the Playlist Editor's booth pictures onto the target release (docs/adr/0004): finds the changed files that are an
/// editor edit of a published one, and makes the same edit on the target release's file. Everything else stays as it is.
/// </summary>
public sealed class BoothRebaser(string modFolder, ObjectStore objects, BoothStore store, EditorBoothState editor, Func<DateTimeOffset> now, Action<string> log)
{
    public const int MaxUnknown = 3;
    public static readonly TimeSpan RetryAfter = TimeSpan.FromDays(7);
    private const string NoRecord = "none";

    /// <summary>Sorts the changed effect files with what is on this machine. Only a file never seen before is read.</summary>
    public BoothSelection Select(IReadOnlyList<ModifiedFile> modified, IReadOnlyCollection<Manifest> releases, EditorBoothState.Snapshot state,
                                 JsonObject merged, IReadOnlyDictionary<string, (string Path, string Sha)> disk, CancellationToken ct)
    {
        var candidates = new List<BoothCandidate>();
        var settled = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
        int review = 0;
        Dictionary<string, List<string>>? mapped = null;
        foreach (var file in modified.Where(m => m.Key.EndsWith(".avfx", StringComparison.Ordinal)).OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var versions = releases.OrderByDescending(r => r.Seq).Select(r => r.ByKey.GetValueOrDefault(file.Key)).OfType<ManifestFile>()
                                   .DistinctBy(f => f.Sha256).ToList();
            string published = UpdateFormats.Sha256(System.Text.Encoding.ASCII.GetBytes(string.Join(",", versions.Select(v => v.Sha256).Order(StringComparer.Ordinal))));
            var record = state.Of(file.Key, file.DiskSha);
            BoothFinding Finding(BoothVerdict v) => new(v, file.DiskSha, file.Target.Sha256, published, record?.OriginalSha ?? NoRecord);

            if (store.Find(file.Key, file.DiskSha, file.Target.Sha256, published, record?.OriginalSha ?? NoRecord, now()) is { } known)
            {
                if (known.Review) review++;
                else if (known.Verdict == BoothVerdict.Current) settled[file.Key] = (file.DiskSha, file.Target.Size);
                continue;
            }
            // Only the hash the editor applied says what the file was built on. One it was about to replace may be older than
            // the record: after a crash the old booth can be back under a record that names the new one (ADR 0004).
            bool builtOnOriginal = record != null && record.AppliedSha == file.DiskSha;
            if (builtOnOriginal && record!.OriginalSha == file.Target.Sha256)
            {
                store.Put(file.Key, Finding(BoothVerdict.Current));
                settled[file.Key] = (file.DiskSha, file.Target.Size);
                continue;
            }
            var older = versions.Where(v => v.Sha256 != file.Target.Sha256).ToList();
            if (older.Count == 0 && record == null) continue;   // the same in every release: nothing moved
            if (ReadDisk(file) is not { } bytes) continue;      // gone or changed since: the next check sees it
            var atlases = BoothEdits.Atlases(bytes);
            if (atlases == null || atlases.Count == 0 && record == null) { store.Put(file.Key, Finding(BoothVerdict.NotOurs)); continue; }
            mapped ??= Mapped(merged);
            bool pictures = atlases.All(a => mapped.TryGetValue(a.ToLowerInvariant(), out var to) && to.Any(t => t.StartsWith("ppe-", StringComparison.Ordinal) && disk.ContainsKey(t)));
            if (!pictures) { review++; continue; }
            // made on a file no release has: nothing proves it is Pickles' (this plugin only ever records published ones)
            if (record != null && versions.All(v => v.Sha256 != record.OriginalSha)) { review++; continue; }
            if (builtOnOriginal) older = older.Where(v => v.Sha256 == record!.OriginalSha).ToList();
            candidates.Add(new BoothCandidate(file, builtOnOriginal ? older : [file.Target, .. older], record, published));
        }
        return new BoothSelection(candidates, settled, review);
    }

    /// <summary>
    /// Recognises and moves each candidate. The caller holds the object store's lock. A stock file that is missing or wrong
    /// on the server only affects its own file; any other failure throws, and nothing is repaired this time.
    /// </summary>
    /// <param name="keep">Objects the update itself needs: never dropped here.</param>
    public async Task<BoothResult> Run(BoothSelection selection, IUpdateSource source, IReadOnlySet<string> keep, CancellationToken ct)
    {
        var files = new Dictionary<string, (string, long)>(selection.Settled, StringComparer.Ordinal);
        var repairs = new List<BoothRepair>();
        int review = selection.Review, unknown = 0;
        // asked before the first download: a folder that stays closed would otherwise cost one at every check
        bool recognised = false, copiesFail = selection.Candidates.Any(c => c.Record != null) && !editor.CanKeepCopies();
        if (copiesFail) log("[Pickles] Booth pictures: the Playlist Editor's folder can't be written; its files are left for the next check.");
        foreach (var c in selection.Candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (c.Record != null && copiesFail) { review++; continue; }
            var target = c.File.Target;
            void Put(BoothVerdict v, string? disk = null, string? record = null)
            {
                var finding = new BoothFinding(v, disk ?? c.File.DiskSha, target.Sha256, c.Published, record ?? c.Record?.OriginalSha ?? NoRecord,
                                               v is BoothVerdict.StockUnavailable or BoothVerdict.NotTried ? now() + RetryAfter : null);
                store.Put(c.File.Key, finding);
                if (finding.Review) review++;
            }
            if (c.Record == null && !recognised && unknown >= MaxUnknown) { Put(BoothVerdict.NotTried); continue; }
            if (ReadDisk(c.File) is not { } edited) continue;

            var fetched = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
            bool repaired = false;
            try
            {
                BoothEdit? edit = null;
                bool missing = false, current = false;
                foreach (var version in c.Versions)
                {
                    if (await Stock(version, source, fetched, ct).ConfigureAwait(false) is not { } stock) { missing = true; continue; }
                    edit = BoothEdits.Read(stock, edited);
                    if (edit == null) continue;
                    current = version.Sha256 == target.Sha256;
                    break;
                }
                if (edit == null)
                {
                    Put(missing ? BoothVerdict.StockUnavailable : BoothVerdict.Unknown);
                    if (!missing && c.Record == null) unknown++;
                    continue;
                }
                recognised = true;
                if (current)
                {
                    Put(BoothVerdict.Current);
                    files[c.File.Key] = (c.File.DiskSha, edited.Length);
                    continue;
                }
                if (await Stock(target, source, fetched, ct).ConfigureAwait(false) is not { } clean) { Put(BoothVerdict.StockUnavailable); continue; }
                if (BoothEdits.Apply(clean, edit) is not { } made) { Put(BoothVerdict.Refused); continue; }
                if (c.Record != null)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        store.AddCopy(target.Sha256);
                        store.AddCopy(c.Record.OriginalSha);   // no longer named once the repair is in
                        store.Save();                          // listed before it exists, so it is never forgotten
                        editor.KeepCleanCopy(target.Sha256, clean);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException)
                    {
                        copiesFail = true;
                        review++;
                        log("[Pickles] Booth pictures: the Playlist Editor's folder can't be written (" + UpdateProblems.From(e) + "); left for the next check.");
                        continue;
                    }
                }
                string sha = objects.Put(made);
                files[c.File.Key] = (sha, made.Length);
                repairs.Add(new BoothRepair(new EditorEdit(c.File.Key, target.Sha256, sha, c.File.DiskSha, edit.LaptopMode, edit.Laptop?.Generation,
                                                           edit.Screen?.Generation), c.Record?.OriginalSha));
                Put(BoothVerdict.Current, sha, c.Record == null ? NoRecord : target.Sha256);
                repaired = true;
            }
            finally
            {
                foreach (var sha in fetched.Keys)
                    if (keep.Contains(sha) || repaired && sha == target.Sha256) objects.Show(sha);
                    else objects.Drop(sha);
            }
        }
        return new BoothResult(files, repairs, review);
    }

    /// <summary>A published file's bytes: from the store, the editor's clean copies or the server. Null: not to be had, or not as published.</summary>
    private async Task<byte[]?> Stock(ManifestFile file, IUpdateSource source, Dictionary<string, byte[]?> fetched, CancellationToken ct)
    {
        if (file.Size > AvfxTree.MaxBytes) return [];   // no booth effect is that big: it explains nothing
        if (fetched.TryGetValue(file.Sha256, out var before)) return before;
        if (objects.Has(file.Sha256, file.Size)) return File.ReadAllBytes(objects.PathOf(file.Sha256));
        if (editor.CleanCopy(file.Sha256) is { } copy) return copy;
        fetched[file.Sha256] = null;
        objects.Hide(file.Sha256);   // it may be dropped again: nobody else is to count on it
        try { await objects.Fetch(source, file.Sha256, file.Size, ct).ConfigureAwait(false); }
        catch (Exception e) when (!ct.IsCancellationRequested && UpdateProblems.From(e) is UpdateProblem.NotFound or UpdateProblem.ShaMismatch) { return null; }
        return fetched[file.Sha256] = File.ReadAllBytes(objects.PathOf(file.Sha256));
    }

    private byte[]? ReadDisk(ModifiedFile file)
    {
        try
        {
            string path = ModPaths.ResolveInside(modFolder, file.Path);
            if (new FileInfo(path).Length > AvfxTree.MaxBytes) return [];
            var bytes = File.ReadAllBytes(path);
            return UpdateFormats.Sha256(bytes) == file.DiskSha ? bytes : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { return null; }
    }

    /// <summary>Game path (lower case) → the files (path keys) the menus put there.</summary>
    private static Dictionary<string, List<string>> Mapped(JsonObject meta)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (game, file) in MetaMerge.FilesEntries(meta))
        {
            if (!ModPaths.SafeRelative(file)) continue;
            var key = game.ToLowerInvariant();
            (result.TryGetValue(key, out var list) ? list : result[key] = []).Add(ModPaths.Norm(file));
        }
        return result;
    }
}
