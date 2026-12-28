using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;
using PicklesPlayback.ModUpdate.Booth;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.ModUpdate;

public enum UpdatePhase { Idle, NotEnrolled, Checking, Downloading, UpToDate, Ready, Waiting, Applied, Failed, Ambiguous, Unsupported, NoMatch }

/// <summary>Why an apply waits. <see cref="TryMod"/>: an effect try's temporary mod couldn't be removed yet.</summary>
public enum WaitReason { None, Song, Editor, Penumbra, OtherTemp, TryMod }

/// <summary>What Settings shows. Immutable; replaced on every change. Review: booth pictures that couldn't be moved.</summary>
public sealed record UpdateStatus(UpdatePhase Phase, WaitReason Wait = WaitReason.None, string WaitSource = "",
                                  UpdateProblem Problem = UpdateProblem.None, string? Version = null, int Seq = 0,
                                  long NeedBytes = 0, IReadOnlyList<string>? Copies = null, bool OverrideAvailable = false,
                                  int Review = 0, IReadOnlyList<OldWingDance>? OldWings = null);

/// <summary>The "DJ mod updated" notice.</summary>
public sealed record AppliedNotice(string Version, int Seq, bool SameVersion, string Notes, IReadOnlyList<string> Kept,
                                   IReadOnlyList<string> Panels, int Repaired, IReadOnlyList<MergeNote> MergeNotes,
                                   int Rebased = 0, int OldWings = 0);

/// <summary>The updater's view of the game and plugin.</summary>
public sealed class ModUpdaterHost
{
    public required IPenumbraModAdmin Penumbra { get; init; }
    public required Func<string, IUpdateSource> SourceFor { get; init; }
    public required IEditorProcess Editor { get; init; }
    public required Func<bool> SongActive { get; init; }
    public required Func<bool> LoggedIn { get; init; }
    public required Func<DateTimeOffset> Now { get; init; }
    public required ILogSink Log { get; init; }
    public required string StateDirectory { get; init; }
    public required Configuration Config { get; init; }
    public required Action SaveConfig { get; init; }
    /// <summary>Folder (full path), on: the library ignores changes there while the swap runs.</summary>
    public Action<string, bool> SuppressLibrary { get; init; } = (_, _) => { };
    public Action Rescan { get; init; } = () => { };
    public IReadOnlyDictionary<string, string> BuiltInChannels { get; init; } = UpdateFormats.BuiltInChannels;
    public Action<string> Chat { get; init; } = _ => { };
    /// <summary>Free bytes on the volume holding the path, or null when unknown.</summary>
    public Func<string, long?> FreeBytes { get; init; } = DefaultFreeBytes;
    /// <summary>The Playlist Editor's <c>backups\textures</c> folder: its records of booth pictures (docs/adr/0004). Null: none.</summary>
    public string? EditorTexturesRoot { get; init; }
    /// <summary>Pickles' effect site (the catalogue's folder), for effect packages.</summary>
    public Func<IUpdateSource>? EffectSource { get; init; }
    /// <summary>
    /// Ends an effect try before an apply or an object-store clear: despawn (or forget) first, then remove the try's
    /// temporary mod. False when the removal was refused: the apply waits and the clear stays pending.
    /// </summary>
    public Func<bool> ClearEffectTry { get; init; } = () => true;
    /// <summary>Runs a background check (tests run it inline).</summary>
    public Func<Func<Task>, Task> Background { get; init; } = work => Task.Run(work);

    public static long? DefaultFreeBytes(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// Keeps an installed DJ mod up to date from Pickles' releases (docs/design/mod-update.md). A background check finds
/// the enrolled copy, merges the newest release into it (<see cref="MetaMerge"/>, <see cref="FilePlanner"/>), downloads
/// only what changed and stages it. <see cref="Tick"/> applies it on the framework thread when no song plays, the
/// Playlist Editor is closed and no other plugin holds a temporary setting on the mod: it re-checks the plan, swaps the
/// files (<see cref="UpdateApplier"/>), reloads the mod, keeps each collection's choices (<see cref="SettingsCarry"/>)
/// and shows a notice.
/// </summary>
public sealed partial class ModUpdater : IDisposable
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan OverrideAfter = TimeSpan.FromHours(24);
    public const int OverrideAfterChecks = 10;
    public const int WritesPerTick = 8;
    private const long SpareBytes = BoothStep.SpareBytes, MetaReserve = BoothStep.MetaReserve;
    private static readonly TimeSpan GateEvery = TimeSpan.FromSeconds(5);

    private readonly ModUpdaterHost host;
    private readonly UpdateStateStore store;
    private readonly Effects.EffectStore effects;
    private readonly ObjectStore objects;
    private readonly UpdateApplier applier;
    private readonly Fingerprinter fingerprints = new();
    private readonly CancellationTokenSource cts = new();
    private readonly Queue<SettingWrite> settingWrites = new();
    private readonly object sync = new();
    private readonly object applying = new();   // held for a whole apply; Dispose waits on it

    private UpdateStatus status = new(UpdatePhase.Idle);
    private AppliedNotice? notice;
    private Pending? pending;
    private Task? running;
    private DateTimeOffset nextCheck = DateTimeOffset.MinValue;
    private TimeSpan backoff = FirstBackoff;
    private DateTimeOffset nextGate = DateTimeOffset.MinValue;
    // The pre-swap file check hashes every file the plan replaces, so it runs in the background (#69).
    private Task? verifyTask;
    private Pending? verifyFor;
    private bool verifyOk;
    private Exception? verifyError;
    private bool checkRequested;
    private bool updateNowRequested;
    private bool overrideAccepted;
    private volatile int review;        // booth pictures left where they were: shown with every status
    private const int PacksBusyLimit = 2;
    private int packsBusy;              // checks in a row that ended on busy packs which brought nothing
    private WingOffer? wings;           // dances of the player's with old wings: shown with every status
    private HashSet<(string Key, string Sha)>? wingsApproved;   // what the player clicked to change, in wings' folder
    private int wingFailures;           // applies of a removal that failed in a row
    private const int WingFailureLimit = 3;
    private int followUps;              // checks in a row that an apply asked for
    private const int FollowUpLimit = 2;
    private bool skipRepairs;           // an apply with booth repairs failed: the next check does without them, once
    private DateTimeOffset? otherTempSince;
    private int otherTempChecks;
    private string? reloadAfterRecovery;
    private string? writesDir;
    private string? writesName;

    public ModUpdater(ModUpdaterHost host)
    {
        this.host = host;
        store = new UpdateStateStore(host.StateDirectory);
        effects = new Effects.EffectStore(host.StateDirectory, m => host.Log.Warning(m), m => host.Log.Info(m));
        objects = new ObjectStore(Path.Combine(host.StateDirectory, "objects")) { BeforeClear = host.ClearEffectTry };
        applier = new UpdateApplier(host.StateDirectory);
    }

    private string BackupRoot => Path.Combine(host.StateDirectory, "backup");

    /// <summary>The mod folder holding staged files, so a restart cleans them even before the first update is installed.</summary>
    private string StagingFile => Path.Combine(host.StateDirectory, "staging.txt");

    public UpdateStatus Status
    {
        get { lock (sync) return status.Review == review && status.OldWings == wings?.Dances ? status : status with { Review = review, OldWings = wings?.Dances }; }
    }

    public AppliedNotice? Notice { get { lock (sync) return notice; } }

    private void Set(UpdateStatus s) { lock (sync) status = s; }

    /// <summary>At plugin start, before anything else: finishes or rolls back an interrupted update, then removes strays.</summary>
    public void Start()
    {
        try
        {
            RecoverLeftover();
            SettlePendingEffects();
            StampEffectRecords();
            foreach (var folder in InstalledFolders()) applier.CleanStrays(folder);
            if (File.Exists(StagingFile))
            {
                var staged = File.ReadAllText(StagingFile).Trim();
                if (Directory.Exists(staged)) applier.CleanStrays(staged);
                if (!applier.JournalExists) File.Delete(StagingFile);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException or System.Text.Json.JsonException)
        {
            host.Log.Warning("[Pickles] DJ mod update: recovery failed (" + UpdateProblems.From(e) + ").");
        }
    }

    private Journal? SafeJournal()
    {
        try { return applier.ReadJournal(); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private IEnumerable<string> InstalledFolders()
    {
        if (!Directory.Exists(host.StateDirectory)) yield break;
        foreach (var dir in Directory.GetDirectories(host.StateDirectory))
        {
            var id = Path.GetFileName(dir);
            if (!UpdateFormats.IsGuid(id)) continue;
            var s = store.Installed(id);
            if (s != null && Directory.Exists(s.Folder)) yield return s.Folder;
        }
    }

    public void CheckNow()
    {
        lock (sync)
        {
            checkRequested = true;
            followUps = 0;
            nextGate = DateTimeOffset.MinValue;
            if (status.Wait == WaitReason.OtherTemp) otherTempChecks++;
        }
    }

    /// <summary>Settings' Update now: applies a staged update with auto off, or after the wait on another plugin's setting.</summary>
    public void UpdateNow()
    {
        lock (sync)
        {
            updateNowRequested = true;
            if (status.OverrideAvailable) overrideAccepted = true;
            nextGate = DateTimeOffset.MinValue;
        }
    }

    /// <summary>Settings' button: takes the old wings out of the dances offered now, at the next moment an update could apply.</summary>
    public void RemoveOldWings()
    {
        lock (sync)
        {
            var files = wings?.Dances.Where(d => d.Fixable).SelectMany(d => d.Files).Select(f => (f.Key, f.Sha)).ToHashSet();
            if (files is not { Count: > 0 }) return;
            wingsApproved = files;
            wingFailures = 0;
        }
        CheckNow();
    }

    public void ChooseCopy(string folder)
    {
        host.Config.ModUpdateFolder = folder;
        host.SaveConfig();
        CheckNow();
    }

    public void DismissNotice()
    {
        lock (sync)
        {
            if (notice == null) return;
            host.Config.ModUpdateNoticeSeenSeq = notice.Seq;
            notice = null;
        }
        host.SaveConfig();
    }

    /// <summary>Framework thread, every frame.</summary>
    public void Tick()
    {
        if (cts.IsCancellationRequested) return;   // disposed: no more checks or applies
        var now = host.Now();
        FlushSettingWrites();
        if (host.Penumbra.Status != PenumbraStatus.Available)
        {
            WaitForPenumbra();
            return;
        }
        CheckPostFlush();
        objects.ClearIfPending();
        if (Interlocked.Exchange(ref reloadAfterRecovery, null) is { } dir)   // also set by a check's recovery, off this thread
        {
            var name = host.Penumbra.ModList()?.GetValueOrDefault(dir);
            if (name != null) host.Penumbra.Reload(dir, name);
        }
        TellOldWings();
        if (TickEffect(now)) return;   // an effect change owns the updater until it is applied or given up
        bool due;
        lock (sync) due = running == null && pending == null && (checkRequested || now >= nextCheck);
        if (due && host.LoggedIn()) StartCheck(now);
        Pending? p;
        lock (sync) p = pending;
        if (p != null && running == null && now >= nextGate)
        {
            nextGate = now + GateEvery;
            TryApply(p, now);
        }
    }

    private void StartCheck(DateTimeOffset now)
    {
        var root = host.Penumbra.ModDirectory();
        var mods = host.Penumbra.ModList();
        lock (sync)
        {
            if (!checkRequested) followUps = 0;   // a scheduled check
            checkRequested = false;
            nextCheck = now + CheckEvery;
            if (string.IsNullOrEmpty(root) || mods == null) { nextCheck = now + FirstBackoff; return; }
            Set(status with { Phase = UpdatePhase.Checking, Problem = UpdateProblem.None });
        }
        var task = host.Background(() => CheckAsync(root, mods, cts.Token));
        lock (sync) running = task.IsCompleted ? null : task;
        task.ContinueWith(_ => { lock (sync) if (running == task) running = null; }, TaskScheduler.Default);
    }

    private sealed record Candidate(string Folder, string Directory, string Name, string Identifier, string Channel, bool BuiltIn = false);

    private sealed record Pending(Candidate Mod, Manifest Upstream, byte[] UpstreamMeta, UpdatePlan Plan, IReadOnlyList<MergeNote> Notes,
                                  byte[] LocalMeta, string LocalMetaSha, byte[] MergedMeta, string? PreviousVersion,
                                  EditorBoothState Editor, IReadOnlyList<BoothRepair> Repairs, IReadOnlyList<OldWingDance> Removed, bool CheckAgain);

    /// <summary>The object store's lock, once a check needs it. It can't be taken twice.</summary>
    private sealed class StoreHold : IDisposable
    {
        public IDisposable? Lock { get; set; }
        public void Dispose() => Lock?.Dispose();
    }

    /// <summary>What a look found; <paramref name="Hash"/> names the set that can be changed, empty when there is none.</summary>
    private sealed record WingOffer(string Folder, IReadOnlyList<OldWingDance> Dances, string Hash);

    /// <summary>The background check: enrol, plan, download, stage. Public for tests.</summary>
    public async Task CheckAsync(string modRoot, IReadOnlyDictionary<string, string> mods, CancellationToken ct)
    {
        Candidate? mod = null;
        bool channelRead = false;
        int busyChecks = packsBusy;
        packsBusy = 0;   // only a check that ends on busy packs again counts on
        try
        {
            mod = await Enrol(modRoot, mods, ct).ConfigureAwait(false);
            lock (sync)
                if (wings != null && (mod == null || !SameFolder(wings.Folder, mod.Folder))) { wings = null; wingsApproved = null; }
            if (mod == null) { review = 0; return; }
            var source = host.SourceFor(mod.Channel);
            var channel = UpdateFormats.ParseChannel(await source.Get("channel.json", UpdateFormats.MaxChannelBytes, ct).ConfigureAwait(false));
            channelRead = true;
            if (!string.Equals(channel.Identifier, mod.Identifier, StringComparison.OrdinalIgnoreCase)) throw new UpdateException(UpdateProblem.WrongMod);

            var manifests = new Dictionary<int, Manifest>();
            foreach (var entry in channel.Releases)
            {
                try { manifests[entry.Seq] = await GetManifest(source, mod.Identifier, entry, ct).ConfigureAwait(false); }
                catch (UpdateException e) when (entry.Seq != channel.Latest && e.Problem is UpdateProblem.BadManifest or UpdateProblem.UnsafePath)
                {
                    host.Log.Info($"[Pickles] DJ mod update: skipped release {entry.Seq} ({e.Problem}).");   // an old release can't block every later one
                }
            }
            if (!manifests.TryGetValue(channel.Latest, out var upstream)) throw new UpdateException(UpdateProblem.BadManifest);

            // an earlier update whose cleanup couldn't finish is finished first, before the mod is read or staged
            if (applier.JournalExists) lock (applying) RecoverLeftover();
            byte[] localMeta = File.ReadAllBytes(Path.Combine(mod.Folder, UpdateApplier.MetaFile));
            var localJson = MetaFormat.Parse(localMeta);
            if (MetaNormalizer.Long(localJson["FileVersion"]) != 4 || localJson["Groups"] is not JsonArray)
                throw new UpdateException(UpdateProblem.Unsupported, "not a FileVersion 4 meta.json with groups");
            var disk = fingerprints.Scan(mod.Folder, ct);

            var installed = store.Installed(mod.Identifier);
            byte[]? baseMeta = installed != null ? store.BaseMeta(mod.Identifier) : null;
            string? localVersion = VersionOf(localJson);
            if (installed != null && baseMeta != null && OtherRelease(localVersion, baseMeta, installed, manifests.Values))
            {
                host.Log.Info($"[Pickles] DJ mod update: release {installed.Version} was installed, but the mod is {localVersion} now; matching it again.");
                installed = null;
            }
            // whether what is remembered is this copy's release: an effect is only added while it is (Matched)
            Verdict(mod.Identifier, mod.Folder, localVersion, installed != null && baseMeta != null && SameFolder(installed.Folder, mod.Folder));
            Dictionary<string, string> baseFiles;
            if (installed != null && baseMeta != null) baseFiles = installed.Files;
            else
            {
                var picked = BaseMatcher.Pick(disk, localVersion, manifests.Values);
                if (picked == null) { Set(new UpdateStatus(UpdatePhase.NoMatch)); Reschedule(true); return; }
                baseFiles = picked.Files.ToDictionary(f => f.Key, f => f.Sha256, StringComparer.Ordinal);
                baseMeta = await GetObject(source, picked.MetaSha256, picked.MetaSize, ct).ConfigureAwait(false);
                installed = null;
            }
            byte[] upMeta = await GetObject(source, upstream.MetaSha256, upstream.MetaSize, ct).ConfigureAwait(false);

            var known = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var m in manifests.Values)
                foreach (var f in m.Files)
                    (known.TryGetValue(f.Key, out var set) ? set : known[f.Key] = new HashSet<string>(StringComparer.Ordinal)).Add(f.Sha256);
            // files an effect added are Pickles' too, even when no release lists that content (yet)
            foreach (var (_, _, rec) in effects.All(mod.Identifier))
                foreach (var (key, sha) in rec.Files)
                    (known.TryGetValue(key, out var set) ? set : known[key] = new HashSet<string>(StringComparer.Ordinal)).Add(sha);

            // a placeholder is a group an effect change removed: the merge sees it as deleted, and it stays where it was
            var upJson = MetaFormat.Parse(upMeta);
            var releaseOptions = Effects.MetaIndex.AllOptionIds(upJson);
            var merge = MetaMerge.Merge(MetaFormat.Parse(baseMeta), Effects.GroupPlaceholders.Strip(localJson), upJson, mod.Identifier, upstream.Version);
            Effects.GroupPlaceholders.Keep(localJson, merge.Merged, onlyPlaceholders: true);
            var plan = FilePlanner.Plan(baseFiles, known, upstream, disk, merge.Merged);
            bool metaChanged = !MetaNormalizer.Same(merge.Merged, localJson);
            // The release itself is in: recorded before any booth repair, which may wait or fail (effects need the record).
            bool upToDate = plan.Empty && !metaChanged;
            if (upToDate && (installed == null || installed.Seq != upstream.Seq))
            {
                store.Save(mod.Identifier, Installed(mod, upstream), upMeta);
                Verdict(mod.Identifier, mod.Folder, localVersion, true);
            }

            var editor = new EditorBoothState(host.EditorTexturesRoot, mod.Directory);
            var step = new BoothStep(host, mod.Folder, mod.Identifier, objects, editor);
            bool skip = skipRepairs;
            skipRepairs = false;
            var booth = step.Look(plan.Modified, manifests.Values, merge.Merged, disk, !applier.JournalExists && !host.Editor.Running(), skip, review, ct);
            review = step.Review;
            UpdatePlan With(IEnumerable<KeyValuePair<string, (string Sha, long Size)>> files) =>
                FilePlanner.Plan(baseFiles, known, upstream, disk, merge.Merged, files.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal));
            if (booth.Files.Count > 0) plan = With(booth.Files);

            // With nothing to fetch or make, the store isn't needed: a check doesn't wait for an effect's download. Else it is
            // held to the end of the staging, so nothing clears what was fetched or made here before it is copied.
            using var held = new StoreHold();
            if (step.HasWork || !plan.Empty || metaChanged) held.Lock = await objects.Lock(ct).ConfigureAwait(false);
            if (step.HasWork)
            {
                booth = await step.Move(plan, source, ct).ConfigureAwait(false);
                review = step.Review;
                var moved = With(booth.Files);
                if (!upToDate && booth.Repairs.Count > 0 && NeedsSpace(mod, moved) > 0 && NeedsSpace(mod, plan) == 0)
                {   // the release fits, the repairs don't
                    host.Log.Info("[Pickles] Booth pictures: not enough disk space to move them with this update.");
                    plan = With(booth.Files.Where(f => disk.TryGetValue(f.Key, out var d) && d.Sha == f.Value.Sha));
                    booth = booth with { Repairs = [] };
                }
                else plan = moved;
            }
            IReadOnlyList<OldWingDance> removed = [];
            if (plan.Empty && !metaChanged)
            {
                var oldWings = new OldWingsStep(host, mod.Folder, mod.Identifier, objects);
                var found = oldWings.Look(localJson, releaseOptions, upstream, known, disk, ct);
                bool waiting;
                lock (sync) waiting = wingsApproved != null;
                if (found.Dances == null && waiting)
                {   // the click stays, and is tried again soon
                    Set(new UpdateStatus(UpdatePhase.Failed, Problem: found.Problem));
                    Reschedule(true);
                    return;
                }
                var approved = OfferOldWings(mod.Folder, found.Dances);
                if (approved.Count > 0)
                {
                    held.Lock ??= await objects.Lock(ct).ConfigureAwait(false);
                    var made = oldWings.Make(approved, ct);
                    if (made.Writes.Count == 0)
                    {
                        Set(new UpdateStatus(UpdatePhase.Failed, Problem: made.Problem, NeedBytes: made.NeedBytes));
                        Reschedule(true);
                        return;
                    }
                    removed = made.Dances;
                    plan = plan with { Writes = made.Writes };
                    if (booth.Problem != UpdateProblem.None) Reschedule(true);
                }
            }
            if (plan.Empty && !metaChanged)
            {
                if (booth.Problem != UpdateProblem.None)
                {
                    Set(new UpdateStatus(UpdatePhase.Failed, Problem: booth.Problem, NeedBytes: booth.NeedBytes));
                    Reschedule(true);
                    return;
                }
                Set(new UpdateStatus(UpdatePhase.UpToDate, Version: upstream.Version, Seq: upstream.Seq));
                Reschedule(false);
                return;
            }
            byte[] merged = removed.Count > 0 ? localMeta : MetaFormat.Write(merge.Merged, localMeta);

            var missing = plan.Downloads.Where(d => !objects.Has(d.Sha256, d.Size)).ToList();
            long download = missing.Sum(d => d.Size);
            if (NeedsSpace(mod, plan) is > 0 and var need)
            {
                Set(new UpdateStatus(UpdatePhase.Failed, Problem: UpdateProblem.DiskFull, NeedBytes: need));
                Reschedule(true);
                return;
            }

            Set(new UpdateStatus(UpdatePhase.Downloading, Version: upstream.Version, Seq: upstream.Seq, NeedBytes: download));
            await FetchPacks(source, channel, upstream, missing, busyChecks, ct).ConfigureAwait(false);
            await objects.FetchAll(source, plan.Downloads, ct).ConfigureAwait(false);
            applier.CleanStrays(mod.Folder);
            Directory.CreateDirectory(host.StateDirectory);
            UpdateStateStore.WriteAtomic(StagingFile, System.Text.Encoding.UTF8.GetBytes(mod.Folder));
            applier.Stage(mod.Folder, plan, objects, merged, ct);
            lock (sync)
            {
                pending = new Pending(mod, upstream, upMeta, plan, merge.Notes, localMeta, UpdateFormats.Sha256(localMeta), merged,
                                      localJson["Version"]?.ToString(), editor, booth.Repairs, removed,
                                      removed.Count == 0 && OldWingsStep.Dances(merge.Merged, releaseOptions).Any());
                status = new UpdateStatus(UpdatePhase.Ready, Version: upstream.Version, Seq: upstream.Seq);
            }
            if (removed.Count > 0)
            {   // its backoff stays: a removal that keeps failing is tried less and less often
                host.Log.Info($"[Pickles] Old wings: {removed.Count} dance(s) ready, {plan.Writes.Count} file(s) to write.");
                return;
            }
            lock (sync) backoff = FirstBackoff;
            host.Log.Info($"[Pickles] DJ mod update {upstream.Version} (release {upstream.Seq}) ready: {plan.Writes.Count} file(s) to write, "
                          + $"{plan.Deletes.Count} to remove, {plan.Kept.Count} of yours kept, {plan.Rebased} booth picture file(s) moved.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            var problem = UpdateProblems.From(e);
            string? http = UpdateProblems.Http(e);
            if (mod is { BuiltIn: true } && !channelRead && problem is UpdateProblem.Network or UpdateProblem.NotFound)
            {   // the built-in channel isn't online yet: no warning for every V6 player, look again later
                Set(new UpdateStatus(UpdatePhase.NotEnrolled));
                host.Log.Info($"[Pickles] DJ mod updates aren't online yet ({problem}{(http == null ? "" : ", " + http)}).");
                Reschedule(false);
                return;
            }
            Set(new UpdateStatus(problem is UpdateProblem.Unsupported or UpdateProblem.WrongMod ? UpdatePhase.Unsupported : UpdatePhase.Failed,
                                 Problem: problem));
            host.Log.Info($"[Pickles] DJ mod update check failed: {problem}" + (((e as UpdateException)?.Detail ?? http) is { } d ? $" ({d})" : "") + ".");
            Reschedule(true);
        }
    }

    /// <summary>
    /// The release's update packs, before the rest is fetched one by one. Packs that stay busy fail the check: thousands of
    /// single files are on the same site. When that happened <see cref="PacksBusyLimit"/> checks in a row and brought
    /// nothing, only the packs are blocked, and this check goes without them.
    /// </summary>
    private async Task FetchPacks(IUpdateSource source, Channel channel, Manifest upstream, IReadOnlyList<(string Sha256, long Size)> missing,
                                  int busyChecks, CancellationToken ct)
    {
        if (busyChecks >= PacksBusyLimit)
        {
            host.Log.Info("[Pickles] DJ mod update: the site stayed too busy for its packs; this check goes without them.");
            return;
        }
        var packs = new PackFetcher(source, objects, () => host.FreeBytes(host.StateDirectory), host.Log.Info);
        try { await packs.Fetch(channel, upstream, missing, ct).ConfigureAwait(false); }
        catch (Exception e) when (ObjectStore.IsBusy(e) && packs.Stored == 0)
        {
            packsBusy = busyChecks + 1;
            throw;
        }
    }

    /// <summary>What an update needs free and hasn't: 0 when it fits (or the free space is unknown).</summary>
    private long NeedsSpace(Candidate mod, UpdatePlan plan)
    {
        long download = plan.Downloads.Where(d => !objects.Has(d.Sha256, d.Size)).Sum(d => d.Size);
        long staged = plan.Writes.Sum(w => w.Size) + MetaReserve;
        return host.FreeBytes(host.StateDirectory) is long freeState && freeState < download + SpareBytes
               || host.FreeBytes(mod.Folder) is long freeMod && freeMod < staged + SpareBytes ? Math.Max(download, staged) + SpareBytes : 0;
    }

    private void Reschedule(bool failed)
    {
        lock (sync)
        {
            nextCheck = host.Now() + (failed ? backoff : CheckEvery);
            backoff = failed ? TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, CheckEvery.Ticks)) : FirstBackoff;
        }
    }

    private static string? VersionOf(JsonObject meta) => meta["Version"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>
    /// The copy says it is another published release than the remembered one: the mod was deleted and installed again
    /// from an older (or newer) full pack. Merged against the remembered release, all its differences would look like the
    /// player's edits and stay. A version no release has is the player's own and changes nothing.
    /// </summary>
    private static bool OtherRelease(string? localVersion, byte[] baseMeta, InstalledState installed, IEnumerable<Manifest> releases) =>
        localVersion != null && localVersion != installed.Version && releases.Any(m => m.Version == localVersion)
        && localVersion != VersionOf(MetaFormat.Parse(baseMeta));

    // The last check's answer for each mod: whether the remembered release is the one in the folder. In memory only, for a
    // version nobody published (the player's own text); a check answers it again after a restart.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Folder, string? Version, bool Matched)> verdicts = new(StringComparer.OrdinalIgnoreCase);
    private int matchGeneration;

    /// <summary>Goes up whenever a check's answer to "is this copy matched to a release" changes.</summary>
    public int MatchGeneration => Volatile.Read(ref matchGeneration);

    private void Verdict(string identifier, string folder, string? version, bool matched)
    {
        var now = (folder, version, matched);
        if (verdicts.TryGetValue(identifier, out var was) && was == now) return;
        verdicts[identifier] = now;
        Interlocked.Increment(ref matchGeneration);
    }

    /// <summary>
    /// Whether the remembered release is the one the copy has: its meta.json has that release's version, or the last check
    /// said so for the version it has. A copy without a version is taken as matched.
    /// </summary>
    private bool Matched(string identifier, string folder, string? localVersion, InstalledState installed, byte[] baseMeta) =>
        localVersion == null || localVersion == installed.Version || localVersion == VersionOf(MetaFormat.Parse(baseMeta))
        || verdicts.TryGetValue(identifier, out var v) && v.Matched && v.Version == localVersion && SameFolder(v.Folder, folder);

    private static InstalledState Installed(Candidate mod, Manifest m) =>
        new(mod.Folder, m.Seq, m.Version, m.Files.ToDictionary(f => f.Key, f => f.Sha256, StringComparer.Ordinal));

    private async Task<Manifest> GetManifest(IUpdateSource source, string identifier, ChannelEntry entry, CancellationToken ct)
    {
        var data = store.CachedManifest(identifier, entry.Seq, entry.Sha256);
        if (data == null)
        {
            data = await source.Get(entry.Manifest, UpdateFormats.MaxManifestBytes, ct).ConfigureAwait(false);
            var parsed = UpdateFormats.ParseManifest(data, entry, identifier);
            store.CacheManifest(identifier, entry.Seq, data);
            return parsed;
        }
        return UpdateFormats.ParseManifest(data, entry, identifier);
    }

    private async Task<byte[]> GetObject(IUpdateSource source, string sha, long size, CancellationToken ct)
    {
        await objects.Fetch(source, sha, size, ct).ConfigureAwait(false);
        return File.ReadAllBytes(objects.PathOf(sha));
    }

    private async Task<Candidate?> Enrol(string modRoot, IReadOnlyDictionary<string, string> mods, CancellationToken ct)
    {
        var found = Candidates(modRoot, mods, ct);
        await Task.CompletedTask.ConfigureAwait(false);
        if (found.Count == 0) { Set(new UpdateStatus(UpdatePhase.NotEnrolled)); Reschedule(false); return null; }
        if (found.Count == 1) return found[0];
        var chosen = found.FirstOrDefault(c => string.Equals(c.Directory, host.Config.ModUpdateFolder, StringComparison.Ordinal));
        if (chosen != null) return chosen;
        Set(new UpdateStatus(UpdatePhase.Ambiguous, Copies: found.Select(c => c.Directory).ToList()));
        Reschedule(false);
        return null;
    }

    /// <summary>Every DJ mod copy the updater knows how to update: those with an update file, else the built-in channel's.</summary>
    private List<Candidate> Candidates(string modRoot, IReadOnlyDictionary<string, string> mods, CancellationToken ct)
    {
        var found = new List<Candidate>();
        foreach (var (dir, name) in mods)
        {
            ct.ThrowIfCancellationRequested();
            string folder = Path.Combine(modRoot, dir);
            string pointerPath = Path.Combine(folder, UpdateFormats.PointerFile);
            if (!File.Exists(pointerPath)) continue;
            try
            {
                if (new FileInfo(pointerPath).Length > UpdateFormats.MaxPointerBytes) continue;
                var pointer = UpdateFormats.ParsePointer(File.ReadAllBytes(pointerPath));
                if (string.Equals(MetaIdentifier(folder), pointer.Identifier, StringComparison.OrdinalIgnoreCase))
                    found.Add(new Candidate(folder, dir, name, pointer.Identifier, pointer.Channel));
                else host.Log.Info("[Pickles] DJ mod update: a mod's update file names another mod; ignored.");
            }
            catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException) { }
        }
        if (found.Count == 0)
            foreach (var (dir, name) in mods)
            {
                ct.ThrowIfCancellationRequested();
                string folder = Path.Combine(modRoot, dir);
                if (MetaIdentifier(folder) is not { } id) continue;
                var builtIn = host.BuiltInChannels.FirstOrDefault(kv => string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase)).Value;
                if (builtIn != null) found.Add(new Candidate(folder, dir, name, id, builtIn, BuiltIn: true));
            }
        return found;
    }

    private static string? MetaIdentifier(string folder)
    {
        var meta = Path.Combine(folder, UpdateApplier.MetaFile);
        if (!File.Exists(meta)) return null;
        try
        {
            using var fs = new FileStream(meta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[16 * 1024];
            int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            return UpdateFormats.IdentifierFromHead(head.AsSpan(0, n));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private WaitReason Gate(Candidate mod, bool overrideAccepted, out string source, out List<Guid> ownTemp,
                            out Dictionary<Guid, Dictionary<string, List<string>>> before)
    {
        source = "";
        ownTemp = [];
        before = [];
        if (host.SongActive()) return WaitReason.Song;
        if (host.Editor.Running()) return WaitReason.Editor;
        if (host.Penumbra.Status != PenumbraStatus.Available || !host.LoggedIn()) return WaitReason.Penumbra;
        var collections = host.Penumbra.Collections();
        if (collections == null) return WaitReason.Penumbra;
        foreach (var c in collections.Keys)
        {
            var holder = host.Penumbra.TemporaryHolder(c, mod.Directory, mod.Name);
            if (holder.Any && holder.Ours) ownTemp.Add(c);
            else if (holder.Any && !overrideAccepted) { source = holder.Source; return WaitReason.OtherTemp; }
            var own = host.Penumbra.OwnSettings(c, mod.Directory, mod.Name, out bool ok);
            if (!ok) return WaitReason.Penumbra;
            if (own != null) before[c] = own;
        }
        // last, once everything else lets the apply start: a try's files may be what it replaces (a wait on another
        // check leaves the try playing)
        if (!host.ClearEffectTry()) return WaitReason.TryMod;
        return WaitReason.None;
    }

    private void Wait(WaitReason reason, string source, DateTimeOffset now, Pending p)
    {
        if (reason == WaitReason.OtherTemp) otherTempSince ??= now;
        else { otherTempSince = null; otherTempChecks = 0; }
        bool offer = reason == WaitReason.OtherTemp && (now - otherTempSince >= OverrideAfter || otherTempChecks >= OverrideAfterChecks);
        Set(new UpdateStatus(UpdatePhase.Waiting, reason, source, Version: p.Upstream.Version, Seq: p.Upstream.Seq, OverrideAvailable: offer));
    }

    private void TryApply(Pending p, DateTimeOffset now)
    {
        bool manual;
        lock (sync) manual = updateNowRequested;
        if (!host.Config.ModUpdateAuto && !manual && p.Removed.Count == 0)   // a removal was asked for
        {
            Set(new UpdateStatus(UpdatePhase.Ready, Version: p.Upstream.Version, Seq: p.Upstream.Seq));
            return;
        }
        var reason = Gate(p.Mod, overrideAccepted, out var source, out _, out _);
        if (reason != WaitReason.None) { Wait(reason, source, now, p); return; }

        if (verifyTask is { IsCompleted: false }) return;   // the file check is still running
        if (!ReferenceEquals(verifyFor, p))
        {
            verifyFor = p;
            verifyOk = false;
            verifyError = null;
            verifyTask = host.Background(() =>
            {
                try { verifyOk = StillAsPlanned(p); }
                catch (Exception e) { verifyError = e; }
                return Task.CompletedTask;
            });
            if (!verifyTask.IsCompleted) return;   // applied at a later tick, once the check is done
        }
        bool planned = verifyOk;
        var verifyFailed = verifyError;
        verifyFor = null;
        verifyTask = null;

        lock (applying)
        {
            if (cts.IsCancellationRequested) return;
            host.SuppressLibrary(p.Mod.Folder, true);
            try
            {
                if (verifyFailed != null) throw verifyFailed;
                if (!planned || !MetaAsPlanned(p))
                {
                    host.Log.Info("[Pickles] DJ mod update: the mod changed since the update was planned; planning again.");
                    Replan();
                    return;
                }
                // the check above ran in the background: everything is asked again just before the swap
                reason = Gate(p.Mod, overrideAccepted, out source, out var ownTemp, out var before);
                if (reason != WaitReason.None) { Wait(reason, source, now, p); return; }
                if (!EditorAsPlanned(p, out var records))
                {
                    host.Log.Info("[Pickles] DJ mod update: the Playlist Editor's records changed since the update was planned; planning again.");
                    Replan();
                    return;
                }
                foreach (var c in ownTemp) host.Penumbra.RemoveOwnTemporary(c, p.Mod.Directory, p.Mod.Name);
                Apply(p, before, records);
            }
            catch (Exception e)
            {
                var problem = UpdateProblems.From(e);
                host.Log.Warning($"[Pickles] DJ mod update failed while applying: {problem}.");
                Replan(problem);
            }
            finally
            {
                host.SuppressLibrary(p.Mod.Folder, false);
            }
        }
    }

    private static bool MetaAsPlanned(Pending p) => MetaAsPlanned(p.Mod.Folder, p.LocalMetaSha);

    private static bool MetaAsPlanned(string folder, string localMetaSha)
    {
        var metaPath = Path.Combine(folder, UpdateApplier.MetaFile);
        return File.Exists(metaPath) && UpdateFormats.Sha256(File.ReadAllBytes(metaPath)) == localMetaSha;
    }

    private bool StillAsPlanned(Pending p) => StillAsPlanned(p.Mod.Folder, p.Plan, p.LocalMetaSha)
        && p.Repairs.Where(r => r.RecordOriginal != null).All(r => p.Editor.CleanCopy(r.Edit.TargetSha) != null);

    /// <summary>
    /// The editor's state.json with the moved files' rows, read after the last gate; null when none has a row. False when a
    /// row isn't as planned any more (the editor ran since), so the update is planned again.
    /// </summary>
    private static bool EditorAsPlanned(Pending p, out EditorSwap? swap)
    {
        swap = null;
        if (p.Repairs.Count == 0) return true;
        var state = p.Editor.Read();
        if (state.Blocked || p.Repairs.Any(r => state.Of(r.Edit.Key, r.Edit.DiskSha)?.OriginalSha != r.RecordOriginal)) return false;
        var rows = p.Repairs.Where(r => r.RecordOriginal != null).Select(r => r.Edit).ToList();
        if (rows.Count > 0)
            swap = new EditorSwap(p.Editor.Folder, EditorBoothState.StateFile, UpdateFormats.Sha256(state.Bytes!), EditorBoothState.Edit(state.Bytes!, rows));
        return true;
    }

    /// <summary>Apply-time check, off the game thread: meta.json and every file the plan writes or deletes are still as planned (no cache).</summary>
    private bool StillAsPlanned(string folder, UpdatePlan plan, string localMetaSha)
    {
        var metaPath = Path.Combine(folder, UpdateApplier.MetaFile);
        if (!MetaAsPlanned(folder, localMetaSha)) return false;
        foreach (var w in plan.Writes)
            if (fingerprints.Hash(ModPaths.ResolveInside(folder, w.Path), noCache: true) != w.DiskSha) return false;
        foreach (var d in plan.Deletes)
            if (fingerprints.Hash(ModPaths.ResolveInside(folder, d.Path), noCache: true) != d.DiskSha) return false;
        foreach (var w in plan.Writes)
        {
            var staged = ModPaths.ResolveInside(folder, w.Path) + ModPaths.NewSuffix;
            if (!File.Exists(staged) || new FileInfo(staged).Length != w.Size) return false;
        }
        return File.Exists(metaPath + ModPaths.NewSuffix);
    }

    private void Replan(UpdateProblem problem = UpdateProblem.None)
    {
        lock (sync)
        {
            if (problem != UpdateProblem.None && pending is { Repairs.Count: > 0 }) skipRepairs = true;
            if (problem != UpdateProblem.None && pending is { Removed.Count: > 0 } && ++wingFailures >= WingFailureLimit) wingsApproved = null;
            pending = null;
            updateNowRequested = false;
            checkRequested = problem == UpdateProblem.None;
            if (problem != UpdateProblem.None)
            {
                status = new UpdateStatus(UpdatePhase.Failed, Problem: problem);
                nextCheck = host.Now() + backoff;
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, CheckEvery.Ticks));
            }
        }
    }

    private void Apply(Pending p, Dictionary<Guid, Dictionary<string, List<string>>> before, EditorSwap? records)
    {
        var mod = p.Mod;
        string metaPath = Path.Combine(mod.Folder, UpdateApplier.MetaFile);
        if (applier.JournalExists) throw new UpdateException(UpdateProblem.Locked, "unfinished journal");   // finished at the next check
        applier.Swap(mod.Identifier, mod.Folder, p.Upstream.Seq, p.Plan, p.LocalMetaSha, UpdateFormats.Sha256(p.MergedMeta), records);

        bool ok = host.Penumbra.Reload(mod.Directory, mod.Name) && File.ReadAllBytes(metaPath).AsSpan().SequenceEqual(p.MergedMeta);
        if (!ok)
        {
            // Penumbra may write meta.json from memory: write ours once more, then give up and put everything back.
            File.WriteAllBytes(metaPath, p.MergedMeta);
            ok = host.Penumbra.Reload(mod.Directory, mod.Name) && File.ReadAllBytes(metaPath).AsSpan().SequenceEqual(p.MergedMeta);
        }
        if (!ok)
        {
            var left = applier.RollbackCommitted(forceMeta: true);
            host.Penumbra.Reload(mod.Directory, mod.Name);
            host.Log.Warning($"[Pickles] DJ mod update: Penumbra kept its own meta.json; the update was undone ({left.Count} file(s) left as they are).");
            Replan(UpdateProblem.MetaRewritten);
            return;
        }
        // Penumbra drops a mod whose meta.json it can't load but still reports the reload as a success (#70).
        if (host.Penumbra.ModList() is { } loaded && !loaded.ContainsKey(mod.Directory))
        {
            var left = applier.RollbackCommitted(forceMeta: true);
            host.Log.Warning($"[Pickles] DJ mod update: Penumbra stopped loading the mod after the reload; the update was undone ({left.Count} file(s) left as they are).");
            Replan(UpdateProblem.NotLoaded);
            return;
        }
        try { applier.FinishCommit(BackupRoot); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // applied: the old copies stay next to the files, and the journal finishes moving them at the next start
            host.Log.Info("[Pickles] DJ mod update: couldn't move the old files to the backup folder yet (" + UpdateProblems.From(e) + ").");
        }
        TryDelete(StagingFile);

        if (p.Removed.Count > 0) { RemovedOldWings(p); return; }

        var oldMeta = MetaFormat.Parse(p.LocalMeta);
        var newMeta = MetaFormat.Parse(p.MergedMeta);
        foreach (var (collection, settings) in before)
        {
            var after = host.Penumbra.OwnSettings(collection, mod.Directory, mod.Name, out bool read) ?? [];
            if (!read) continue;
            foreach (var w in SettingsCarry.Plan(collection, settings, oldMeta, newMeta, after)) settingWrites.Enqueue(w);
        }
        writesDir = mod.Directory;
        writesName = mod.Name;

        store.Save(mod.Identifier, Installed(mod, p.Upstream), p.UpstreamMeta);
        Verdict(mod.Identifier, mod.Folder, VersionOf(newMeta), true);
        objects.Clear();
        host.Rescan();

        var applied = new AppliedNotice(p.Upstream.Version, p.Upstream.Seq, string.Equals(p.PreviousVersion, p.Upstream.Version, StringComparison.Ordinal),
                                        Sanitize(p.Upstream.Notes), p.Plan.Kept.Select(k => k.Path).ToList(),
                                        p.Plan.PictureWarnings.Select(w => w.Panel).Distinct().ToList(), p.Plan.Repaired, p.Notes,
                                        p.Plan.Rebased);
        lock (sync)
        {
            pending = null;
            updateNowRequested = false;
            overrideAccepted = false;
            otherTempSince = null;
            otherTempChecks = 0;
            notice = applied;
            if (p.CheckAgain && followUps < FollowUpLimit)
            {   // dances of the player's may have old wings
                followUps++;
                checkRequested = true;
            }
            status = new UpdateStatus(UpdatePhase.Applied, Version: p.Upstream.Version, Seq: p.Upstream.Seq);
        }
        host.Chat(Localization.Strings.ModUpdate.ChatAppliedLine(applied.Version, applied.SameVersion ? applied.Seq : 0));
        host.Log.Info($"[Pickles] DJ mod updated to {p.Upstream.Version} (release {p.Upstream.Seq}).");
    }

    /// <summary>After a removal: meta.json is the same, so no menu choice moved and the release stays as recorded.</summary>
    private void RemovedOldWings(Pending p)
    {
        objects.Clear();
        host.Rescan();
        int count = p.Removed.Count;
        lock (sync)
        {
            pending = null;
            updateNowRequested = false;
            overrideAccepted = false;
            otherTempSince = null;
            otherTempChecks = 0;
            backoff = FirstBackoff;
            wingsApproved = null;
            wingFailures = 0;
            if (wings != null)
            {
                var gone = p.Removed.SelectMany(d => d.Files).Select(f => f.Key).ToHashSet();
                var left = wings.Dances.Where(d => !d.Files.Any(f => gone.Contains(f.Key))).ToList();
                wings = new WingOffer(wings.Folder, left, HashOf(left));
            }
            host.Config.OldWingsTold = wings?.Hash ?? "";
            notice = notice is { } open ? open with { OldWings = open.OldWings + count }
                : new AppliedNotice(p.Upstream.Version, p.Upstream.Seq, true, "", [], [], 0, [], OldWings: count);
            status = new UpdateStatus(UpdatePhase.Applied, Version: p.Upstream.Version, Seq: p.Upstream.Seq);
        }
        host.Chat(string.Format(Localization.Strings.ModUpdate.NoticeOldWingsFmt, count));
        host.Log.Info($"[Pickles] Old wings: removed from {count} dance(s), {p.Plan.Writes.Count} file(s).");
        try { host.SaveConfig(); }
        catch (Exception e) { host.Log.Warning($"[Pickles] Old wings: couldn't save the settings ({UpdateProblems.From(e)})."); }   // the removal is done all the same
    }

    /// <summary>
    /// Shows what a look found, and gives back the dances the player already clicked to change: those with every file in
    /// the approval as it was then. A look that didn't work (null) changes nothing.
    /// </summary>
    private List<OldWingDance> OfferOldWings(string folder, IReadOnlyList<OldWingDance>? found)
    {
        lock (sync)
        {
            if (found == null) return [];
            wings = found.Count > 0 ? new WingOffer(folder, found, HashOf(found)) : null;
            var approved = wingsApproved is { } ok ? found.Where(d => d.Fixable && d.Files.Count > 0 && d.Files.All(f => ok.Contains((f.Key, f.Sha)))).ToList() : [];
            if (approved.Count == 0) wingsApproved = null;
            return approved;
        }
    }

    /// <summary>One chat line per set of dances; none when there is nothing to change.</summary>
    private void TellOldWings()
    {
        int count;
        lock (sync)
        {
            if (wings is not { Hash.Length: > 0 } || wings.Hash == host.Config.OldWingsTold || status.Phase is not (UpdatePhase.UpToDate or UpdatePhase.Applied)) return;
            host.Config.OldWingsTold = wings.Hash;
            count = wings.Dances.Count(d => d.Fixable);
        }
        host.SaveConfig();
        host.Chat(string.Format(Localization.Strings.ModUpdate.OldWingsChatFmt, count, Localization.Strings.Settings.TabMods));
    }

    private static string HashOf(IReadOnlyList<OldWingDance> dances)
    {
        var files = dances.Where(d => d.Fixable).SelectMany(d => d.Files).Select(f => f.Key + " " + f.Sha).Order(StringComparer.Ordinal).ToList();
        return files.Count > 0 ? UpdateFormats.Sha256(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', files))) : "";
    }

    private void FlushSettingWrites()
    {
        for (int i = 0; i < WritesPerTick && settingWrites.Count > 0; i++)
        {
            var w = settingWrites.Dequeue();
            if (!host.Penumbra.SaveChoice(w.Collection, writesDir!, writesName!, w.Group, w.Options))
                host.Log.Info("[Pickles] DJ mod update: couldn't restore a menu choice in one collection.");
        }
    }

    /// <summary>Plain text for ImGui: control characters out, capped.</summary>
    public static string Sanitize(string notes)
    {
        var chars = notes.Where(c => c == '\n' || !char.IsControl(c)).Take(UpdateFormats.MaxNotes).ToArray();
        return new string(chars);
    }

    private void RecoverLeftover()
    {
        var journal = applier.JournalExists ? SafeJournal() : null;
        var result = applier.Recover(BackupRoot);
        if (!result.Found) return;
        host.Log.Info($"[Pickles] DJ mod update: recovered an interrupted update ({(result.RolledForward ? "finished" : result.RolledBack ? "rolled back" : "nothing left to do")}"
                      + (result.LeftAsIs.Count > 0 ? $", {result.LeftAsIs.Count} file(s) left as they are" : "") + ").");
        if (journal != null) Volatile.Write(ref reloadAfterRecovery, Path.GetFileName(journal.Folder.TrimEnd('\\', '/')));
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        cts.Cancel();
        // an apply running on another thread finishes (or rolls back) before the plugin goes away
        if (Monitor.TryEnter(applying, TimeSpan.FromSeconds(30))) Monitor.Exit(applying);
        Task? t;
        lock (sync) t = running;
        try { t?.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
        // cts stays undisposed: a tick or apply still finishing on another thread may read it
    }
}
