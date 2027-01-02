using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Effects;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.ModUpdate;

public enum EffectAction { Add, Remove }

public enum EffectPhase { Idle, Queued, Preparing, Ready, Waiting, Applied, Refused, Failed, Cancelled }

/// <summary>An effect to add from the catalogue, or one Cue-cumber added to take out again.</summary>
/// <param name="Entry">The catalogue entry: needed to add; to remove, only when a catalogue is at hand.</param>
public sealed record EffectRequest(EffectAction Action, string OptionId, string Name, CatalogueEffect? Entry, Catalogue? Catalogue);

/// <summary>What the effect browser shows about the change in progress. Immutable; replaced on every change.</summary>
public sealed record EffectStatus(EffectPhase Phase, EffectAction Action = EffectAction.Add, string OptionId = "", string Name = "",
                                  WaitReason Wait = WaitReason.None, string WaitSource = "", EffectRefusal Refusal = EffectRefusal.None,
                                  UpdateProblem Problem = UpdateProblem.None, bool OverrideAvailable = false, long NeedBytes = 0,
                                  IReadOnlyList<string>? Kept = null, IReadOnlyList<string>? KeptMenus = null, string? Detail = null)
{
    public bool Busy => Phase is EffectPhase.Queued or EffectPhase.Preparing or EffectPhase.Ready or EffectPhase.Waiting;
}

/// <summary>
/// The DJ mod copy effects go into, and what Cue-cumber added to it. No InstalledVersion: not matched to a release (yet).
/// </summary>
public sealed record EffectTarget(string Folder, string Directory, string Name, string Identifier, string? InstalledVersion,
                                  IReadOnlyDictionary<string, EffectRecord> Records);

/// <summary>
/// Effect changes go through the updater (docs/adr/0003-effect-installs-through-the-updater.md): one writer for the DJ
/// mod, the same apply gate, swap, reload check and rollback as an update. A change is prepared in the background slot
/// the update check uses (never both at once), applied on the framework thread, and recorded in effects.json.
/// </summary>
public sealed partial class ModUpdater
{
    private EffectOp? effect;
    private EffectStatus effectStatus = new(EffectPhase.Idle);
    private Task? effectVerifyTask;
    private EffectOp? effectVerifyFor;
    private bool effectVerifyOk;
    private Exception? effectVerifyError;

    private sealed class EffectOp(EffectRequest request)
    {
        public EffectRequest Request { get; } = request;
        public CancellationTokenSource Cts { get; init; } = new();
        public EffectPhase Phase;
        public bool Shown;   // the tiles were read again since it went in
        public bool DroppedUpdate;
        public bool OverrideAccepted;
        public DateTimeOffset? OtherTempSince;
        public int Retries;
        // staged
        public Candidate? Mod;
        public int ToSeq;
        public UpdatePlan? Plan;
        public byte[]? LocalMeta;
        public string? LocalMetaSha;
        public byte[]? Merged;
        public EffectRecord? Record;
        public EffectRecord? Previous;
        public IReadOnlyList<string> KeptMenus = [];
    }

    /// <summary>The change that went in last and is still on the status line; null when there is none. For <see cref="EffectShown"/>.</summary>
    public object? AppliedEffect { get { lock (sync) return effect is { Phase: EffectPhase.Applied } op ? op : null; } }

    /// <summary>The tiles were read again after this change: the same request is a new one from now on, not a repeated click.</summary>
    public void EffectShown(object? applied)
    {
        lock (sync) if (applied is EffectOp op && ReferenceEquals(effect, op)) op.Shown = true;
    }

    /// <summary>The recorded options, without what an uninstall left behind.</summary>
    internal static HashSet<string> Accounted(IReadOnlyDictionary<string, EffectRecord> records) =>
        records.Where(kv => !kv.Value.IsLeftover).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public EffectStatus Effect { get { lock (sync) return effectStatus; } }

    private void SetEffect(EffectStatus s) { lock (sync) effectStatus = s; }

    private EffectStatus Base(EffectOp op, EffectPhase phase) =>
        new(phase, op.Request.Action, op.Request.OptionId, op.Request.Name);

    /// <summary>Queues one effect change. False while another is in progress.</summary>
    public bool RequestEffect(EffectRequest request)
    {
        if (request.Action == EffectAction.Add && (request.Entry == null || request.Catalogue == null)) return false;
        lock (sync)
        {
            if (effect != null && effectStatus.Busy) return false;
            // the same change again, clicked before the tiles caught up with the one that just went in
            if (effect is { Phase: EffectPhase.Applied, Shown: false } done && done.Request.Action == request.Action
                && string.Equals(done.Request.OptionId, request.OptionId, StringComparison.OrdinalIgnoreCase)) return false;
            // linked to the updater's own token: unloading the plugin stops a download or stage in progress
            effect = new EffectOp(request) { Phase = EffectPhase.Queued, Cts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token) };
            effectStatus = Base(effect, EffectPhase.Queued);
            nextGate = DateTimeOffset.MinValue;
        }
        return true;
    }

    /// <summary>Gives the change up, if its files aren't being swapped in yet.</summary>
    public void CancelEffect()
    {
        EffectOp? op;
        lock (sync) op = effect;
        if (op == null) return;
        // Queued or Preparing: nothing is staged, and the previous change's background tidy may hold the apply lock
        // for a while (a jar is ~300 MB): don't make the game thread wait for it.
        bool staged = op.Phase is EffectPhase.Ready or EffectPhase.Waiting;
        if (staged) Monitor.Enter(applying);   // never in the middle of a swap
        try
        {
            bool clean;
            lock (sync)
            {
                if (!ReferenceEquals(effect, op) || !effectStatus.Busy) return;
                // the prepare may have finished staging since Phase was read: its files go too (no swap can start, the
                // op is cancelled here under the same lock the Ready path takes)
                clean = staged || op.Plan != null;
                op.Phase = EffectPhase.Cancelled;
                effectStatus = Base(op, EffectPhase.Cancelled);
            }
            op.Cts.Cancel();
            if (clean && op.Mod != null && op.Plan != null)
            {
                try { applier.CleanStrays(op.Mod.Folder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (op.DroppedUpdate) lock (sync) checkRequested = true;
        }
        finally
        {
            if (staged) Monitor.Exit(applying);
        }
    }

    /// <summary>Looks again now: counts towards offering Apply anyway when another plugin holds a setting.</summary>
    public void RetryEffect()
    {
        lock (sync)
        {
            if (effect == null) return;
            if (effectStatus.Wait == WaitReason.OtherTemp) effect.Retries++;
            nextGate = DateTimeOffset.MinValue;
        }
    }

    /// <summary>Applies even though another plugin holds a temporary setting (its setting is left alone).</summary>
    public void ApplyEffectAnyway()
    {
        lock (sync)
        {
            if (effect == null || !effectStatus.OverrideAvailable) return;
            effect.OverrideAccepted = true;
            nextGate = DateTimeOffset.MinValue;
        }
    }

    public void DismissEffect()
    {
        lock (sync)
        {
            if (effect != null && effectStatus.Busy) return;
            effect = null;
            effectStatus = new EffectStatus(EffectPhase.Idle);
        }
    }

    /// <summary>Framework thread only (Penumbra's IPC): its mod folder and mods, for <see cref="Target"/>.</summary>
    public (string? Root, IReadOnlyDictionary<string, string>? Mods) PenumbraMods() =>
        host.Penumbra.Status == PenumbraStatus.Available ? (host.Penumbra.ModDirectory(), host.Penumbra.ModList()) : (null, null);

    /// <summary>
    /// The copy effects go into, found the way the updater finds it, from a <see cref="PenumbraMods"/> snapshot. Any thread:
    /// it reads meta.json heads and the state folder, never Penumbra.
    /// </summary>
    public EffectTarget? Target(string? root, IReadOnlyDictionary<string, string>? mods, out EffectRefusal refusal)
    {
        refusal = EffectRefusal.None;
        if (string.IsNullOrEmpty(root) || mods == null) { refusal = EffectRefusal.NoMod; return null; }
        var mod = Pick(Candidates(root, mods, CancellationToken.None), out refusal);
        if (mod == null) return null;
        var installed = store.Installed(mod.Identifier);
        string? version = null;
        if (installed != null && SameFolder(installed.Folder, mod.Folder) && store.BaseMeta(mod.Identifier) is { } baseMeta)
        {
            var local = MetaFormat.Parse(File.ReadAllBytes(Path.Combine(mod.Folder, UpdateApplier.MetaFile)));
            if (Matched(mod.Identifier, mod.Folder, VersionOf(local), installed, baseMeta)) version = installed.Version;
        }
        return new EffectTarget(mod.Folder, mod.Directory, mod.Name, mod.Identifier, version, effects.For(mod.Identifier, mod.Folder));
    }

    /// <summary>The release the copy is matched to: its meta.json and files. Null while it isn't.</summary>
    public (JsonObject Meta, IReadOnlyDictionary<string, string> Files)? ReleaseFor(EffectTarget target)
    {
        var installed = target.InstalledVersion == null ? null : store.Installed(target.Identifier);
        if (installed == null || !SameFolder(installed.Folder, target.Folder) || store.BaseMeta(target.Identifier) is not { } meta) return null;
        return (MetaFormat.Parse(meta), installed.Files);
    }

    private Candidate? Pick(List<Candidate> found, out EffectRefusal refusal)
    {
        refusal = EffectRefusal.None;
        if (found.Count == 0) { refusal = EffectRefusal.NoMod; return null; }
        if (found.Count == 1) return found[0];
        var chosen = found.FirstOrDefault(c => string.Equals(c.Directory, host.Config.ModUpdateFolder, StringComparison.Ordinal));
        if (chosen == null) refusal = EffectRefusal.SeveralCopies;
        return chosen;
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Framework thread, while Penumbra is unavailable: a staged change says so instead of an older line.</summary>
    private void WaitForPenumbra()
    {
        EffectOp? op;
        lock (sync) op = effect;
        if (op is { Phase: EffectPhase.Ready or EffectPhase.Waiting })
        {
            op.Phase = EffectPhase.Waiting;
            SetEffect(Base(op, EffectPhase.Waiting) with { Wait = WaitReason.Penumbra });
        }
    }

    /// <summary>Framework thread. True while an effect change holds the updater.</summary>
    private bool TickEffect(DateTimeOffset now)
    {
        EffectOp? op;
        lock (sync) op = effect;
        if (op == null) return false;
        switch (op.Phase)
        {
            case EffectPhase.Queued:
            {
                lock (sync) if (running != null) return true;   // an update check is running: the change waits its turn
                Pending? p;
                lock (sync) p = pending;
                if (p != null)
                {
                    if (verifyTask is { IsCompleted: false }) return true;   // a staged update's file check: let it finish
                    lock (sync) { pending = null; updateNowRequested = false; }
                    verifyFor = null;
                    verifyTask = null;
                    op.DroppedUpdate = true;   // planned again once the effect is in
                    host.Log.Info("[Pickles] Effects: a staged DJ mod update was set aside for an effect change.");
                }
                if (!host.LoggedIn()) return true;
                var root = host.Penumbra.ModDirectory();
                var mods = host.Penumbra.ModList();
                if (string.IsNullOrEmpty(root) || mods == null) return true;
                op.Phase = EffectPhase.Preparing;
                SetEffect(Base(op, EffectPhase.Preparing));
                var task = host.Background(() => PrepareEffect(op, root, mods, op.Cts.Token));
                lock (sync) running = task.IsCompleted ? null : task;
                task.ContinueWith(_ => { lock (sync) if (running == task) running = null; }, TaskScheduler.Default);
                return true;
            }
            case EffectPhase.Preparing:
                return true;
            case EffectPhase.Ready:
            case EffectPhase.Waiting:
                lock (sync) if (running != null) return true;
                if (now < nextGate) return true;
                nextGate = now + GateEvery;
                TryApplyEffect(op, now);
                return true;
            default:
                return false;
        }
    }

    private void Finish(EffectOp op, EffectStatus status)
    {
        lock (sync)
        {
            if (op.Phase == EffectPhase.Cancelled) return;
            op.Phase = status.Phase;
            if (ReferenceEquals(effect, op)) effectStatus = status;
            if (op.DroppedUpdate) checkRequested = true;
        }
    }

    private void Refuse(EffectOp op, EffectRefusal refusal, string? detail = null)
    {
        host.Log.Info($"[Pickles] Effects: {op.Request.Action} refused: {refusal}" + (detail != null ? $" ({detail})" : "") + ".");
        Finish(op, Base(op, EffectPhase.Refused) with { Refusal = refusal, Detail = refusal == EffectRefusal.HelperKept ? detail : null });
    }

    private void Fail(EffectOp op, UpdateProblem problem, string? detail = null)
    {
        host.Log.Info($"[Pickles] Effects: {op.Request.Action} failed: {problem}" + (detail != null ? $" ({detail})" : "") + ".");
        Finish(op, Base(op, EffectPhase.Failed) with { Problem = problem });
    }

    /// <summary>Background: find the copy, merge, plan the files, download, stage. Public for tests.</summary>
    private async Task PrepareEffect(EffectOp op, string modRoot, IReadOnlyDictionary<string, string> mods, CancellationToken ct)
    {
        var r = op.Request;
        try
        {
            Ownership own;
            lock (applying) own = Own();
            if (own != Ownership.Ready)
            {
                Fail(op, UpdateProblem.Locked, own == Ownership.Busy ? "an undo waits for the song or the Playlist Editor" : ownership.Refusal);
                return;
            }
            var mod = Pick(Candidates(modRoot, mods, ct), out var noMod);
            if (mod == null) { Refuse(op, noMod); return; }
            applier.CleanStrays(mod.Folder);

            var installed = store.Installed(mod.Identifier);
            var baseMetaBytes = installed != null ? store.BaseMeta(mod.Identifier) : null;
            if (installed != null && !SameFolder(installed.Folder, mod.Folder)) installed = null;
            byte[] localMeta = File.ReadAllBytes(Path.Combine(mod.Folder, UpdateApplier.MetaFile));
            var local = MetaFormat.Parse(localMeta);
            bool matched = installed != null && baseMetaBytes != null
                           && Matched(mod.Identifier, mod.Folder, VersionOf(local), installed, baseMetaBytes);
            if (!matched) lock (sync) checkRequested = true;
            if (!matched && r.Action == EffectAction.Add)
            {   // the updater hasn't matched this copy to a release yet, or it was installed again from another one
                Refuse(op, EffectRefusal.NotMatched);
                return;
            }
            // taking an effect out never waits for that: its record says what was put in
            var releaseBase = installed != null && baseMetaBytes != null ? MetaFormat.Parse(baseMetaBytes) : new JsonObject();
            IReadOnlyDictionary<string, string> releaseFiles = installed?.Files ?? new Dictionary<string, string>();
            var records = effects.For(mod.Identifier, mod.Folder);
            JsonObject? merged;
            UpdatePlan plan;
            EffectRecord record;
            records.TryGetValue(r.OptionId, out var previous);
            op.Previous = previous;
            op.KeptMenus = [];
            string? diskSha(string path)
            {
                var full = ModPaths.ResolveInside(mod.Folder, path);
                return File.Exists(full) ? fingerprints.Hash(full, noCache: true) : null;
            }

            if (r.Action == EffectAction.Add)
            {
                var e = r.Entry!;
                var catalogue = r.Catalogue!;
                bool otherRelease = !string.Equals(catalogue.Version, installed!.Version, StringComparison.Ordinal);
                if (otherRelease && !e.AnyRelease) { Refuse(op, EffectRefusal.VersionMismatch, "catalogue"); return; }
                var source = host.EffectSource?.Invoke() ?? throw new UpdateException(UpdateProblem.NotFound, "no effect site");
                var m = await EffectPackages.Manifest(source, e, ct).ConfigureAwait(false);
                // a game effect from another release's list: only while it really is one option and nothing else
                if (otherRelease && (m.Files.Count > 0 || m.AllHelpers.Any())) { Refuse(op, EffectRefusal.VersionMismatch, "catalogue"); return; }
                if (!string.Equals(m.SourceIdentifier, mod.Identifier, StringComparison.OrdinalIgnoreCase)) throw new UpdateException(UpdateProblem.WrongMod);
                if (await ManualEventCopy(source, catalogue, local, releaseBase, releaseFiles, records, mod, ct).ConfigureAwait(false))
                { Refuse(op, EffectRefusal.ManualEventCopy); return; }
                var indexes = catalogue.Effects.GroupBy(x => x.OptionId).ToDictionary(g => g.Key, g => g.First().OptionIndex, StringComparer.OrdinalIgnoreCase);
                // placeholders are absent groups to the merge: an Add that brings one back replaces it
                var result = EffectMerge.Install(GroupPlaceholders.Strip(local), releaseBase, releaseFiles, m, e, indexes, previous?.KeptHelpers);
                if (result.Problem != UpdateProblem.None) { Fail(op, result.Problem, result.Detail); return; }
                if (!result.Ok) { Refuse(op, result.Refusal, result.Detail); return; }
                merged = result.Meta!;
                GroupPlaceholders.Keep(local, merged);
                var recordedShas = effects.All(mod.Identifier).SelectMany(x => x.Record.Files).ToLookup(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
                var (filePlan, recorded) = EffectFilePlanner.Install(m.Files, diskSha,
                    (key, sha) => releaseFiles.TryGetValue(key, out var b) && b == sha || recordedShas[key].Contains(sha));
                plan = filePlan;
                // files an earlier uninstall left (its kept helper used them), or an effect whose option was deleted: still ours
                foreach (var f in m.Files)
                    if (previous != null && previous.Files.TryGetValue(f.Key, out var was) && was == f.Sha256 && diskSha(f.Path) == was) recorded[f.Key] = was;
                bool release = MetaIndex.AllOptionIds(releaseBase).Contains(m.OptionId);
                record = new EffectRecord(EffectRecord.Pending, EffectRecord.Add,
                                          e.IsJar ? EffectRecord.KindEvent : e.Section == EffectSection.Untested ? EffectRecord.KindGame : EffectRecord.KindEffect,
                                          release, m.GroupId, catalogue.Version, release ? result.InsertedHelpers : m.AllHelpers.Select(h => h.Id).ToList(), recorded)
                {
                    Name = e.OptionName,
                    HelperHashes = result.HelperHashes,
                    KeptHelpers = previous?.KeptHelpers ?? [],   // until it is in: undone, the leftover is one again
                };

                long written = plan.Writes.Sum(w => w.Size);
                long replaced = plan.Writes.Where(w => w.DiskSha != null).Sum(w => SizeOf(mod.Folder, w.Path));
                if (!SpaceFor(op, mod.Folder, written + e.PackageSize + replaced, written)) return;
                var needed = m.Files.Where(f => plan.Writes.Any(w => ModPaths.Norm(w.Path) == f.Key)).ToList();
                using (await objects.Lock(ct).ConfigureAwait(false))
                    await EffectPackages.Fetch(source, e, m, needed, objects, ct).ConfigureAwait(false);
            }
            else
            {
                if (previous is not { IsAdded: true } rec)
                { Refuse(op, EffectRefusal.NotRecorded); return; }
                // An older build's record can't tell an edited helper, and there is no release to compare with: the check asked for above helps.
                if (rec.Release && rec.Helpers.Count > 0 && rec.HelperHashes.Count == 0 && (installed == null || baseMetaBytes == null))
                { Refuse(op, EffectRefusal.NotMatched); return; }
                if (matched && r.Catalogue != null && host.EffectSource?.Invoke() is { } source
                    && await ManualEventCopy(source, r.Catalogue, local, releaseBase, releaseFiles, records, mod, ct).ConfigureAwait(false))
                { Refuse(op, EffectRefusal.ManualEventCopy); return; }
                var result = EffectMerge.Uninstall(local, releaseBase, r.OptionId, rec);
                if (result.Refusal == EffectRefusal.PartOfMod)
                {   // a release took it in: it is the mod's now
                    effects.Remove(mod.Identifier, mod.Folder, r.OptionId);
                    Refuse(op, EffectRefusal.PartOfMod);
                    return;
                }
                if (!result.Ok) { Refuse(op, result.Refusal, result.Detail); return; }
                merged = result.Meta!;
                GroupPlaceholders.Keep(local, merged);   // Penumbra can't reload a mod that loses groups
                var referenced = MetaMerge.FilesValues(merged).Where(v => ModPaths.SafeRelative(v)).Select(ModPaths.Norm).ToHashSet(StringComparer.Ordinal);
                // only the recorded files are hashed, never the whole mod
                plan = EffectFilePlanner.Uninstall(rec.Files, key => ModPaths.SafeRelative(key) && diskSha(key) is { } sha ? (key, sha) : (key, null),
                                                   referenced, releaseFiles);
                record = rec with { State = EffectRecord.Pending, Action = EffectRecord.Remove, KeptHelpers = result.KeptHelpers.Select(k => k.Id).ToList() };
                op.KeptMenus = result.KeptHelpers.Select(k => k.Name).ToList();
                if (!SpaceFor(op, mod.Folder, plan.Deletes.Sum(d => SizeOf(mod.Folder, d.Path)), 0)) return;
            }

            byte[] mergedBytes = MetaFormat.Write(merged, localMeta);
            Directory.CreateDirectory(host.StateDirectory);
            UpdateStateStore.WriteAtomic(StagingFile, System.Text.Encoding.UTF8.GetBytes(mod.Folder));
            applier.Stage(mod.Folder, plan, objects, mergedBytes, ct);
            lock (sync)
            {
                if (op.Phase == EffectPhase.Cancelled) { applier.CleanStrays(mod.Folder); return; }
                op.Mod = mod;
                op.ToSeq = installed?.Seq ?? 0;
                op.Plan = plan;
                op.LocalMeta = localMeta;
                op.LocalMetaSha = UpdateFormats.Sha256(localMeta);
                op.Merged = mergedBytes;
                op.Record = record;
                op.Phase = EffectPhase.Ready;
                effectStatus = Base(op, EffectPhase.Ready);
            }
            host.Log.Info($"[Pickles] Effects: {r.Action} ready: {plan.Writes.Count} file(s) to write, {plan.Deletes.Count} to remove, {plan.Kept.Count} kept.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            Fail(op, UpdateProblems.From(e), e is UpdateException { Detail: { } d } ? d : null);
        }
    }

    public const string RewriteWritten = "rewrite-written.json", RewriteRead = "rewrite-penumbra.json";

    /// <summary>
    /// What Cue-cumber wrote and what Penumbra left after its reload, kept in the state folder before the change is undone,
    /// to see what Penumbra changes (the DJ mod's own meta.json: nothing private). Best effort.
    /// </summary>
    private void KeepRewrite(string metaPath, byte[] written, bool reloaded)
    {
        try
        {
            Directory.CreateDirectory(host.StateDirectory);
            File.WriteAllBytes(Path.Combine(host.StateDirectory, RewriteWritten), written);
            File.Copy(metaPath, Path.Combine(host.StateDirectory, RewriteRead), overwrite: true);
            host.Log.Info($"[Pickles] Effects: after the reload ({(reloaded ? "Penumbra said OK" : "Penumbra refused")}) meta.json wasn't what was written; both kept in the state folder as {RewriteWritten} and {RewriteRead}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static long SizeOf(string folder, string path)
    {
        try { var f = new FileInfo(ModPaths.ResolveInside(folder, path)); return f.Exists ? f.Length : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { return 0; }
    }

    /// <summary>
    /// An effect try's download (docs/design/effect-browser.md, "Trying an effect"): the manifest, then the package's
    /// files into the object store, checked as an Add's are. Read-only for the DJ mod and outside the one-change slot.
    /// Throws <see cref="EffectTryException"/> (nothing to play, before the zip; not enough room, with the bytes needed) or,
    /// for a download or package problem, <see cref="UpdateException"/>.
    /// </summary>
    public async Task<(EffectManifest Manifest, Func<string, string?> FileFor)> FetchForTry(CatalogueEffect e, CancellationToken ct)
    {
        var source = host.EffectSource?.Invoke() ?? throw new UpdateException(UpdateProblem.NotFound, "no effect site");
        var m = await EffectPackages.Manifest(source, e, ct).ConfigureAwait(false);
        // something to play: an .avfx of its own, or (a game effect) a swap to the game's own .avfx
        if (!m.Files.Any(f => f.Key.EndsWith(".avfx", StringComparison.Ordinal))
            && !(m.Option["FileSwaps"] is System.Text.Json.Nodes.JsonObject swaps
                 && swaps.Any(s => MetaIndex.Text(s.Value) is { } to && to.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase))))
            throw new EffectTryException(TryProblem.Nothing);
        long missing = m.Files.Where(f => !objects.Has(f.Sha256, f.Size)).Sum(f => f.Size);
        if (missing > 0)
        {
            long need = e.PackageSize + missing + (64 << 20);
            if (host.FreeBytes(host.StateDirectory) is long free && free < need) throw new EffectTryException(TryProblem.DiskFull, need);
            using (await objects.Lock(ct).ConfigureAwait(false))
                await EffectPackages.Fetch(source, e, m, m.Files, objects, ct).ConfigureAwait(false);
        }
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in m.Files) byKey.TryAdd(f.Key, objects.PathOf(f.Sha256));
        return (m, rel => byKey.TryGetValue(ModPaths.Norm(rel), out var path) && File.Exists(path) ? path : null);
    }

    /// <summary>
    /// Room for the change: the state volume takes the download and the backup of what is replaced or removed, the mod
    /// volume what is written. False (and Failed with the size needed) when either is short.
    /// </summary>
    private bool SpaceFor(EffectOp op, string modFolder, long stateBytes, long modBytes)
    {
        const long margin = 64 << 20;
        long? freeState = host.FreeBytes(host.StateDirectory), freeMod = host.FreeBytes(modFolder);
        long need = freeState is long fs && fs < stateBytes + margin ? stateBytes + margin
                  : freeMod is long fm && fm < modBytes + margin ? modBytes + margin : 0;
        if (need == 0) return true;
        Finish(op, Base(op, EffectPhase.Failed) with { Problem = UpdateProblem.DiskFull, NeedBytes = need });
        host.Log.Info("[Pickles] Effects: not enough disk space for the change.");
        return false;
    }

    /// <summary>
    /// True when the copy carries an event Cue-cumber didn't add and can't account for (Pickles' manual "replace meta.json"
    /// download): its jar menu holds an option that is neither the release's, nor recorded, nor exactly a published jar.
    /// </summary>
    private async Task<bool> ManualEventCopy(IUpdateSource source, Catalogue catalogue, JsonObject local, JsonObject releaseBase,
                                             IReadOnlyDictionary<string, string> releaseFiles, IReadOnlyDictionary<string, EffectRecord> records,
                                             Candidate mod, CancellationToken ct)
    {
        var menu = MetaIndex.Find(local, JarRules.JarMenuGroupId);
        if (menu == null) return false;
        var releaseOptions = MetaIndex.AllOptionIds(releaseBase);
        var recorded = Accounted(records);
        var unaccounted = MetaIndex.OptionIds(menu).Where(id => !releaseOptions.Contains(id) && !recorded.Contains(id)).ToList();
        if (unaccounted.Count == 0) return false;
        var jars = new Dictionary<string, EffectManifest>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in unaccounted)
            if (catalogue.Find(id) is { IsJar: true } e)
                jars[id] = await EffectPackages.Manifest(source, e, ct).ConfigureAwait(false);
        return EventCopy.Classify(local, releaseBase, releaseFiles, recorded, jars, p => File.Exists(ModPaths.ResolveInside(mod.Folder, p))).Manual;
    }

    private void TryApplyEffect(EffectOp op, DateTimeOffset now)
    {
        var mod = op.Mod!;
        var reason = Gate(mod, op.OverrideAccepted, out var source, out _, out _);
        if (reason != WaitReason.None) { WaitEffect(op, reason, source, now); return; }

        if (effectVerifyTask is { IsCompleted: false }) return;
        if (!ReferenceEquals(effectVerifyFor, op))
        {
            effectVerifyFor = op;
            effectVerifyOk = false;
            effectVerifyError = null;
            effectVerifyTask = host.Background(() =>
            {
                try { effectVerifyOk = StillAsPlanned(mod.Folder, op.Plan!, op.LocalMetaSha!); }
                catch (Exception e) { effectVerifyError = e; }
                return Task.CompletedTask;
            });
            if (!effectVerifyTask.IsCompleted) return;
        }
        bool planned = effectVerifyOk;
        var verifyFailed = effectVerifyError;
        effectVerifyFor = null;
        effectVerifyTask = null;

        lock (applying)
        {
            if (cts.IsCancellationRequested || op.Phase == EffectPhase.Cancelled) return;
            host.SuppressLibrary(mod.Folder, true);
            try
            {
                if (verifyFailed != null) throw verifyFailed;
                if (!planned || !MetaAsPlanned(mod.Folder, op.LocalMetaSha!))
                {
                    host.Log.Info("[Pickles] Effects: the mod changed since the change was planned; planning again.");
                    applier.CleanStrays(mod.Folder);
                    op.Phase = EffectPhase.Queued;
                    SetEffect(Base(op, EffectPhase.Queued));
                    return;
                }
                reason = Gate(mod, op.OverrideAccepted, out source, out var ownTemp, out var before);
                if (reason != WaitReason.None) { WaitEffect(op, reason, source, now); return; }
                foreach (var c in ownTemp) host.Penumbra.RemoveOwnTemporary(c, mod.Directory, mod.Name);
                ApplyEffect(op, before);
            }
            catch (Exception e)
            {
                var problem = UpdateProblems.From(e);
                host.Log.Warning($"[Pickles] Effects: failed while applying: {problem}.");
                try { applier.CleanStrays(mod.Folder); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                Fail(op, problem);
                if (applier.JournalExists) lock (sync) checkRequested = true;   // the undo didn't finish: a check goes on with it
            }
            finally
            {
                host.SuppressLibrary(mod.Folder, false);
            }
        }
    }

    private void WaitEffect(EffectOp op, WaitReason reason, string source, DateTimeOffset now)
    {
        if (reason == WaitReason.OtherTemp) op.OtherTempSince ??= now;
        else { op.OtherTempSince = null; op.Retries = 0; }
        bool offer = reason == WaitReason.OtherTemp && (now - op.OtherTempSince >= OverrideAfter || op.Retries >= OverrideAfterChecks);
        op.Phase = EffectPhase.Waiting;
        SetEffect(Base(op, EffectPhase.Waiting) with { Wait = reason, WaitSource = source, OverrideAvailable = offer });
    }

    private void ApplyEffect(EffectOp op, Dictionary<Guid, Dictionary<string, List<string>>> before)
    {
        var mod = op.Mod!;
        var r = op.Request;
        string metaPath = Path.Combine(mod.Folder, UpdateApplier.MetaFile);
        if (applier.JournalExists) throw new UpdateException(UpdateProblem.Locked, "unfinished journal");
        if (r.Action == EffectAction.Add) op.Record = op.Record! with { CopyId = CopyMarker.Ensure(mod.Folder) };
        effects.Put(mod.Identifier, mod.Folder, r.OptionId, op.Record!);   // pending: settled at start if the game stops mid-swap
        look = null;   // what it expects is replaced now
        try { applier.Swap(mod.Identifier, mod.Folder, op.ToSeq, op.Plan!, op.LocalMetaSha!, UpdateFormats.Sha256(op.Merged!)); }
        catch
        {
            LookAfterUndo(mod, op.LocalMeta!);
            RevertRecord(op);
            throw;
        }

        bool reloaded = host.Penumbra.Reload(mod.Directory, mod.Name);
        bool ok = reloaded && applier.MetaIs(mod.Folder, op.Merged!);
        if (!ok)
        {
            ok = WriteMetaAgain(mod, op.Merged!);
            if (!ok) KeepRewrite(metaPath, op.Merged!, reloaded);
        }
        UpdateProblem undo = !ok ? UpdateProblem.MetaRewritten
                           : host.Penumbra.ModList() is { } loaded && !loaded.ContainsKey(mod.Directory) ? UpdateProblem.NotLoaded : UpdateProblem.None;
        if (undo != UpdateProblem.None)
        {
            int left = Undo(mod, op.LocalMeta!);
            RevertRecord(op);
            host.Log.Warning($"[Pickles] Effects: Penumbra didn't take the change ({undo}); it was undone ({left} file(s) left as they are).");
            Fail(op, undo);
            return;
        }
        // confirmed: the record is final before the old files are tidied away. If it can't be written, the change is in all
        // the same: the record stays pending and is settled against meta.json at the next start.
        try
        {
            if (r.Action == EffectAction.Add) effects.Put(mod.Identifier, mod.Folder, r.OptionId, op.Record! with { State = EffectRecord.Done, KeptHelpers = [] });
            else if (op.Record!.KeptHelpers.Count > 0) effects.Put(mod.Identifier, mod.Folder, r.OptionId, op.Record with { State = EffectRecord.Done });
            else effects.Remove(mod.Identifier, mod.Folder, r.OptionId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            host.Log.Info("[Pickles] Effects: couldn't confirm the change's record yet (" + UpdateProblems.From(e) + "); it is settled at the next start.");
        }
        // the old files go to the backup folder in the background: a jar's are ~300 MB, maybe on another drive
        var tidy = host.Background(() =>
        {
            lock (applying)
            {
                try
                {   // stops between files when the plugin unloads
                    if (!applier.FinishCommit(BackupRoot, cts.Token))
                    {
                        host.Log.Warning("[Pickles] Effects: meta.json was gone before the old files were moved to the backup folder; the change is undone at the next check.");
                        lock (sync) checkRequested = true;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {   // the journal finishes it at the next start
                    host.Log.Info("[Pickles] Effects: couldn't move the old files to the backup folder yet (" + UpdateProblems.From(e) + ").");
                }
            }
            return Task.CompletedTask;
        });
        lock (sync) running = tidy.IsCompleted ? null : tidy;
        tidy.ContinueWith(_ => { lock (sync) if (running == tidy) running = null; }, TaskScheduler.Default);
        LookLater(mod, op.Merged!);
        TryDelete(StagingFile);

        var oldMeta = MetaFormat.Parse(op.LocalMeta!);
        var newMeta = MetaFormat.Parse(op.Merged!);
        foreach (var (collection, settings) in before)
        {
            var after = host.Penumbra.OwnSettings(collection, mod.Directory, mod.Name, out bool read) ?? [];
            if (!read) continue;
            foreach (var w in SettingsCarry.Plan(collection, settings, oldMeta, newMeta, after, resetRemovedToDefault: true)) settingWrites.Enqueue(w);
        }
        writesDir = mod.Directory;
        writesName = mod.Name;
        if (r.Action == EffectAction.Add)
            postFlush = new PostFlushCheck(mod.Directory, mod.Name, before, oldMeta, newMeta,
                                           new HashSet<string>([r.OptionId], StringComparer.OrdinalIgnoreCase));
        objects.Clear();
        host.Rescan();
        Finish(op, Base(op, EffectPhase.Applied) with { Kept = op.Plan!.Kept.Select(k => k.Path).ToList(), KeptMenus = op.KeptMenus });
        host.Chat(string.Format(r.Action == EffectAction.Add ? Localization.Strings.Effects.AddedFmt : Localization.Strings.Effects.RemovedFmt, r.Name));
        host.Log.Info($"[Pickles] Effects: {r.Action} applied ({op.Plan.Writes.Count} written, {op.Plan.Deletes.Count} removed, {op.Plan.Kept.Count} kept"
                      + (op.KeptMenus.Count > 0 ? $"; {op.KeptMenus.Count} option group(s) you changed kept" : "") + ").");
    }

    /// <summary>The never-on check after an Add, once the carried choices are written (<see cref="SettingsCarry.UnselectInserted"/>).</summary>
    private sealed record PostFlushCheck(string Directory, string Name, Dictionary<Guid, Dictionary<string, List<string>>> Before,
                                         JsonObject OldMeta, JsonObject NewMeta, IReadOnlySet<string> Inserted)
    {
        public int Attempts;
    }

    private PostFlushCheck? postFlush;

    /// <summary>
    /// Framework thread, after the queued writes are flushed: a group that existed before the change and now selects the
    /// added option (Penumbra's positional clamp) goes back to its choice from before. A failed write is tried once more;
    /// then a warning and one chat line. Another plugin's temporary settings are never touched.
    /// </summary>
    private void CheckPostFlush()
    {
        if (postFlush is not { } check || settingWrites.Count > 0) return;
        bool failed = false;
        foreach (var (collection, before) in check.Before)
        {
            var now = host.Penumbra.OwnSettings(collection, check.Directory, check.Name, out bool read);
            if (!read) { failed = true; continue; }   // as a refused write: once more, then the warning
            if (now == null) continue;
            foreach (var w in SettingsCarry.UnselectInserted(collection, before, now, check.OldMeta, check.NewMeta, check.Inserted))
            {
                host.Log.Info("[Pickles] Effects: an added effect was selected by a shifted choice; putting the choice back.");
                if (!host.Penumbra.SaveChoice(w.Collection, check.Directory, check.Name, w.Group, w.Options)) failed = true;
            }
        }
        if (failed && ++check.Attempts < 2) return;   // once more on the next tick
        postFlush = null;
        if (!failed) return;
        host.Log.Warning("[Pickles] Effects: couldn't switch an added effect back off in one collection.");
        host.Chat(Localization.Strings.Effects.ChatStillOn);
    }

    private void RevertRecord(EffectOp op)
    {
        var mod = op.Mod!;
        if (op.Previous != null) effects.Put(mod.Identifier, mod.Folder, op.Request.OptionId, op.Previous);
        else if (op.Request.Action == EffectAction.Add) effects.Remove(mod.Identifier, mod.Folder, op.Request.OptionId);
    }

    /// <summary>At start, once nothing is pending: records from before copies had a marker get this copy's.</summary>
    private void StampEffectRecords()
    {
        if (!Directory.Exists(host.StateDirectory)) return;
        foreach (var dir in Directory.GetDirectories(host.StateDirectory))
            if (Path.GetFileName(dir) is var id && UpdateFormats.IsGuid(id)) effects.Stamp(id);
    }

    /// <summary>At start, after journal recovery: a record left pending by a crash is settled against meta.json.</summary>
    private void SettlePendingEffects()
    {
        if (!Directory.Exists(host.StateDirectory)) return;
        foreach (var dir in Directory.GetDirectories(host.StateDirectory))
        {
            var id = Path.GetFileName(dir);
            if (!UpdateFormats.IsGuid(id)) continue;
            foreach (var (folder, optionId, rec) in effects.All(id).ToList())
            {
                if (rec.State != EffectRecord.Pending) continue;
                bool present, named = false;
                try
                {
                    var metaPath = Path.Combine(folder, UpdateApplier.MetaFile);
                    var meta = File.Exists(metaPath) ? MetaFormat.Parse(File.ReadAllBytes(metaPath)) : new JsonObject();
                    present = MetaIndex.AllOptionIds(meta).Contains(optionId);
                    // an option deleted elsewhere was gone before the uninstall: it went in when nothing names the option any more
                    named = MetaIndex.Groups(meta).Any(g => Conditions.Refs(g["Condition"]).Contains(optionId, StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException or System.Text.Json.JsonException) { continue; }
                bool done = rec.Action == EffectRecord.Add ? present : !present && !named;
                bool leftover = rec.KeptHelpers.Count > 0;   // groups an uninstall left: the record stays, only for them
                if (rec.Action == EffectRecord.Add && done) effects.Put(id, folder, optionId, rec with { State = EffectRecord.Done, KeptHelpers = [] });
                else if (rec.Action == EffectRecord.Add || done)
                {
                    if (leftover) effects.Put(id, folder, optionId, rec with { State = EffectRecord.Done, Action = EffectRecord.Remove });
                    else effects.Remove(id, folder, optionId);
                }
                else effects.Put(id, folder, optionId, rec with { State = EffectRecord.Done, Action = EffectRecord.Add, KeptHelpers = [] });
                host.Log.Info($"[Pickles] Effects: settled an interrupted {rec.Action} ({(done ? "it went in" : "it was undone")}).");
            }
        }
    }
}
