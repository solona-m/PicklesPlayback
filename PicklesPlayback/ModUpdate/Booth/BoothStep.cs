using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback.ModUpdate.Booth;

/// <summary>What the booth step leaves the check with. Files: as <see cref="BoothResult.Files"/>.</summary>
public sealed record BoothMove(IReadOnlyDictionary<string, (string Sha, long Size)> Files, IReadOnlyList<BoothRepair> Repairs,
                               UpdateProblem Problem = UpdateProblem.None, long NeedBytes = 0);

/// <summary>
/// The booth part of one check (docs/adr/0004): <see cref="Look"/> sorts the changed files without the network or the object
/// store, <see cref="Move"/> repairs what it found. Whatever goes wrong in either is logged and reported, never thrown: the
/// release's own update doesn't wait for it. Only a cancelled check throws.
/// </summary>
public sealed class BoothStep(ModUpdaterHost host, string modFolder, string identifier, ObjectStore objects, EditorBoothState editor)
{
    /// <summary>Kept free on every volume.</summary>
    public const long SpareBytes = 64 << 20;

    /// <summary>For the staged meta.json, next to the mod's files.</summary>
    public const long MetaReserve = 1 << 20;

    private readonly BoothStore store = BoothStore.Load(host.StateDirectory, identifier);
    private BoothSelection selection = BoothSelection.Nothing;

    public int Review { get; private set; }

    /// <summary>There is something to repair, so <see cref="Move"/> has work.</summary>
    public bool HasWork => selection.Candidates.Count > 0;

    /// <summary>Finds the files that are right already (returned) and those to repair.</summary>
    /// <param name="tidy">No journal and no editor running: strays may be deleted.</param>
    /// <param name="skipRepairs">Only find what is right already: the last apply with repairs failed.</param>
    /// <param name="previousReview">The count to keep when the records can't be read.</param>
    public BoothMove Look(IReadOnlyList<ModifiedFile> modified, IReadOnlyCollection<Manifest> releases, JsonObject merged,
                          IReadOnlyDictionary<string, (string Path, string Sha)> disk, bool tidy, bool skipRepairs, int previousReview, CancellationToken ct)
    {
        Review = previousReview;
        try
        {
            if (tidy) store.SetCopies(editor.Tidy(store.Copies));
            var state = editor.Read();
            if (state.Blocked)
            {
                host.Log.Info("[Pickles] Booth pictures: the Playlist Editor's records can't be used right now; none are moved.");
                return new BoothMove(BoothSelection.Nothing.Settled, []);
            }
            selection = Rebaser().Select(modified, releases, state, merged, disk, ct);
            Review = selection.Review;
            if (skipRepairs) selection = selection with { Candidates = [] };
            return new BoothMove(selection.Settled, []);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return Stopped(e); }
        finally { Save(); }
    }

    /// <summary>Repairs. The caller holds the object store's lock until what this returns is staged.</summary>
    public async Task<BoothMove> Move(UpdatePlan plan, IUpdateSource source, CancellationToken ct)
    {
        try
        {
            if (Short(plan) is > 0 and var need)
            {
                host.Log.Info($"[Pickles] Booth pictures: not enough disk space to move {selection.Candidates.Count} file(s).");
                return new BoothMove(selection.Settled, [], UpdateProblem.DiskFull, need);
            }
            var keep = plan.Downloads.Select(d => d.Sha256).ToHashSet(StringComparer.Ordinal);
            var result = await Rebaser().Run(selection, source, keep, ct).ConfigureAwait(false);
            Review = result.Review;
            return new BoothMove(result.Files, result.Repairs);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return Stopped(e); }
        finally { Save(); }
    }

    private BoothRebaser Rebaser() => new(modFolder, objects, store, editor, host.Now, host.Log.Info);

    private BoothMove Stopped(Exception e)
    {
        var problem = UpdateProblems.From(e);
        host.Log.Info($"[Pickles] Booth pictures: moving them stopped ({problem}{(problem == UpdateProblem.Failed ? ", " + e.GetType().Name : "")}).");
        return new BoothMove(selection.Settled, [], problem);
    }

    /// <summary>
    /// The space the repairs need when a volume hasn't got it, else 0: the targets and what is made of them, one older
    /// version at a time, a clean copy of each target for the editor, and the staged copies next to the mod's files.
    /// </summary>
    private long Short(UpdatePlan plan)
    {
        long here = 2 * selection.TargetBytes + selection.LargestOlder;
        long there = selection.Candidates.Where(c => c.Record != null).Sum(c => c.File.Target.Size);
        if (host.EditorTexturesRoot is { } root && Volume(root) == Volume(host.StateDirectory)) here = there = here + there;
        long staged = plan.Writes.Sum(w => w.Size) + selection.TargetBytes + MetaReserve;
        bool enough = Room(host.StateDirectory, here) && Room(modFolder, staged) && (there == 0 || host.EditorTexturesRoot == null || Room(host.EditorTexturesRoot, there));
        return enough ? 0 : Math.Max(Math.Max(here, there), staged) + SpareBytes;
    }

    private bool Room(string folder, long bytes) => host.FreeBytes(folder) is not long free || free >= bytes + SpareBytes;

    private static string Volume(string path) => (Path.GetPathRoot(Path.GetFullPath(path)) ?? "").ToUpperInvariant();

    private void Save()
    {
        try { store.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* looked at again next time */ }
    }
}
