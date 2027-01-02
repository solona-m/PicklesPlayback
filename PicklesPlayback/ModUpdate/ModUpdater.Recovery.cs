using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// Keeps the DJ mod whole (docs/design/mod-update.md, "Crashes"): one game client owns the updater, an interrupted change is
/// finished or undone before anything else, and after every change meta.json is looked at again. Without a meta.json Penumbra
/// drops the mod, and the player would have to reinstall it.
/// </summary>
public sealed partial class ModUpdater
{
    /// <summary>How long after a change meta.json is looked at once more: Penumbra saves late, and so do virus scanners act.</summary>
    public static readonly TimeSpan MetaLookAfter = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MetaLookRetry = TimeSpan.FromSeconds(1);
    public const int MetaLookTries = 5;

    /// <summary>Busy: an interrupted change must be undone first, and that waits for the song or the Playlist Editor.</summary>
    private enum Ownership { Ready, OtherClient, Busy }

    private readonly UpdaterLock ownership;
    private string? refusalLogged;
    private bool started;                                        // the start's work is done; under `applying`, as all of Own
    private readonly HashSet<string> missingLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> recovered = new();  // mod folders Penumbra must read again
    private DateTimeOffset nextLoad = DateTimeOffset.MinValue;

    /// <summary>At plugin start, before anything else: finishes or rolls back an interrupted update, then removes strays.</summary>
    public void Start()
    {
        try { lock (applying) Own(atStart: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException or System.Text.Json.JsonException)
        {
            host.Log.Warning("[Pickles] DJ mod update: recovery failed (" + UpdateProblems.From(e) + ").");
        }
    }

    /// <summary>
    /// Whether this client may write the mod, with any interrupted change settled first. Everything that stages, swaps or cleans
    /// asks this before it starts. The caller holds <see cref="applying"/> and never <see cref="sync"/>. A client that gets the
    /// lock only later (the other game closed) does the start's work then.
    /// </summary>
    private Ownership Own(bool atStart = false)
    {
        if (!ownership.TryTake())
        {
            if (ownership.Refusal is { } why && why != refusalLogged)
                host.Log.Info($"[Pickles] DJ mod update: this game client leaves the mod alone for now ({(why == UpdaterLock.OtherClient ? "another game client has the updates" : "the lock file: " + why)}).");
            refusalLogged = ownership.Refusal;
            return Ownership.OtherClient;
        }
        refusalLogged = null;
        if (!atStart && applier.RecoveryRollsBack() && (host.SongActive() || host.Editor.Running())) return Ownership.Busy;
        RecoverLeftover();
        if (started) return Ownership.Ready;
        SettlePendingEffects();
        StampEffectRecords();
        foreach (var folder in InstalledFolders()) applier.CleanStrays(folder);
        if (StagedFolder() is { } staged) applier.CleanStrays(staged);
        if (!applier.JournalExists && File.Exists(StagingFile)) File.Delete(StagingFile);
        started = true;
        return Ownership.Ready;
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

    private string? StagedFolder() =>
        File.Exists(StagingFile) && File.ReadAllText(StagingFile).Trim() is { Length: > 0 } staged && Directory.Exists(staged) ? staged : null;

    private void RecoverLeftover()
    {
        var journal = applier.ReadJournal();
        bool lost = journal != null && Lost(journal.Folder);
        var result = applier.Recover(BackupRoot);
        if (result.Unreadable) host.Log.Warning("[Pickles] DJ mod update: the record of an interrupted update was damaged; the next check puts the mod right.");
        if (result.Found)
        {
            host.Log.Info($"[Pickles] DJ mod update: recovered an interrupted update ({(result.RolledForward ? "finished" : result.RolledBack ? "rolled back" : "nothing left to do")}"
                          + (result.LeftAsIs.Count > 0 ? $", {result.LeftAsIs.Count} file(s) left as they are" : "") + ").");
            if (journal != null) recovered.Enqueue(journal.Folder);
            if (lost && !Lost(journal!.Folder)) LogPutBack();
        }
        foreach (var folder in InstalledFolders().Append(StagedFolder()).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (applier.RestoreMeta(folder))
            {
                LogPutBack();
                recovered.Enqueue(folder);
            }
            else if (!File.Exists(Path.Combine(folder, UpdateApplier.MetaFile)) && missingLogged.Add(folder))
                host.Log.Warning("[Pickles] DJ mod update: the DJ mod's meta.json is missing and there is no copy left; the mod has to be installed again.");
        }
    }

    /// <summary>The mod folder is there without a meta.json Penumbra could load.</summary>
    private static bool Lost(string folder)
    {
        try { return Directory.Exists(folder) && !UpdateApplier.MetaUsable(folder); }
        catch (UpdateException) { return false; }   // not a folder we write in
    }

    private void LogPutBack() => host.Log.Warning("[Pickles] DJ mod update: the DJ mod's meta.json was missing or broken; it was put back from the copy next to it.");

    /// <summary>
    /// Framework thread: Penumbra reads a recovered mod again. Not while a song plays (a reload drops its temporary settings),
    /// nor while a check runs: one that just put meta.json back still has the mod list from before.
    /// </summary>
    private void LoadRecovered(DateTimeOffset now)
    {
        if (recovered.IsEmpty || now < nextLoad || host.SongActive()) return;
        lock (sync) if (running != null) return;
        var root = host.Penumbra.ModDirectory();
        if (string.IsNullOrEmpty(root) || host.Penumbra.ModList() == null) { nextLoad = now + MetaLookRetry; return; }
        if (!recovered.TryDequeue(out var folder)) return;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        // Penumbra takes the folder's name only: one that isn't right under its own root would name another mod
        if (Path.GetDirectoryName(folder) is not { } parent || !SameFolder(parent, root) || !File.Exists(Path.Combine(folder, UpdateApplier.MetaFile))) return;
        LoadAgain(Path.GetFileName(folder), "");
    }

    /// <summary>Framework thread: has Penumbra read the mod from disk, and list it again when it dropped it. False when it doesn't have it after.</summary>
    private bool LoadAgain(string directory, string name)
    {
        var mods = host.Penumbra.ModList();
        if (mods == null) return host.Penumbra.Reload(directory, name);
        // in Penumbra's own spelling: it compares folders by case, and would list the same one twice
        if (mods.Keys.FirstOrDefault(k => string.Equals(k, directory, StringComparison.OrdinalIgnoreCase)) is { } listed)
            return host.Penumbra.Reload(listed, mods[listed]);
        // Penumbra goes over a folder's models first, and only then sees that there is no meta.json to load
        bool loadable = host.Penumbra.ModDirectory() is { Length: > 0 } root && File.Exists(Path.Combine(root, directory, UpdateApplier.MetaFile));
        bool added = loadable && host.Penumbra.AddMod(directory) && Lists(host.Penumbra.ModList(), directory);
        host.Log.Info(added ? "[Pickles] DJ mod update: Penumbra had dropped the DJ mod; it has it again."
                            : "[Pickles] DJ mod update: Penumbra doesn't list the DJ mod and didn't take it back.");
        lock (sync) nextCheck = host.Now() + FirstBackoff;   // Penumbra may still be going over its files
        return added;
    }

    private static bool Lists(IReadOnlyDictionary<string, string>? mods, string directory) =>
        mods != null && mods.Keys.Any(k => string.Equals(k, directory, StringComparison.OrdinalIgnoreCase));

    /// <summary>Framework thread, in an apply: undoes a swap Penumbra didn't take, and has it read the mod again. Returns how many files stayed as they are.</summary>
    private int Undo(Candidate mod, byte[] original)
    {
        var left = applier.RollbackCommitted(forceMeta: true);
        LookAfterUndo(mod, original);
        LoadAgain(mod.Directory, mod.Name);
        return left.Count;
    }

    // ---- the look at meta.json once a change's writes are done ----

    /// <summary>One look to come: what meta.json must be if it is gone by then. In memory only; framework thread.</summary>
    private sealed class MetaLook(string folder, string directory, byte[] expected)
    {
        public string Folder { get; } = folder;
        public string Directory { get; } = directory;
        public byte[] Expected { get; } = expected;
        public DateTimeOffset Due;
        public int Tries;
    }

    private volatile MetaLook? look;

    private void LookLater(Candidate mod, byte[] expected) =>
        look = new MetaLook(mod.Folder, mod.Directory, expected) { Due = host.Now() + MetaLookAfter };

    /// <summary>The first look after an undo, before Penumbra reads the mod again. With a journal left the undo isn't done: recovery goes on with it.</summary>
    private void LookAfterUndo(Candidate mod, byte[] original)
    {
        look = null;
        if (applier.JournalExists) return;
        LookLater(mod, original);
        try
        {
            if (!Directory.Exists(mod.Folder) || UpdateApplier.MetaLooksWhole(mod.Folder)) return;
            applier.PutBackMeta(mod.Folder, original);
            LogWrittenBack();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { look!.Due = host.Now() + MetaLookRetry; }
    }

    private void LogWrittenBack() => host.Log.Warning("[Pickles] DJ mod update: the DJ mod's meta.json was gone or broken after a change; it was written back.");

    /// <summary>
    /// Framework thread, before a check or effect change may start: looks when it is time, or now when one is about to start
    /// (it would find no mod). True while those have to wait for the next try.
    /// </summary>
    private bool TickLook(DateTimeOffset now)
    {
        if (look is not { } l) return false;
        bool due = now >= l.Due;
        if (!due && l.Tries > 0) return true;
        if (!due && !WorkAboutToStart(now)) return false;
        lock (sync) if (running != null) return false;
        try
        {
            if (!Directory.Exists(l.Folder)) { look = null; return false; }   // the player deleted the mod
            if (UpdateApplier.MetaLooksWhole(l.Folder))
            {   // whatever it holds: Penumbra's and the editor's own changes stay
                if (due) look = null;
                return false;
            }
            if (host.Penumbra.ModList() is { } mods)
            {
                look = null;
                if (!Lists(mods, l.Directory))
                    host.Log.Warning("[Pickles] DJ mod update: the DJ mod's meta.json is missing and Penumbra doesn't list the mod any more; nothing was written.");
                else if (applier.JournalExists && File.Exists(Path.Combine(l.Folder, UpdateApplier.MetaFile + ModPaths.OldSuffix)))
                    lock (sync) checkRequested = true;   // recovery undoes the whole change, files and menus together
                else
                {
                    look = l;   // until it is written
                    lock (applying)
                    {
                        if (cts.IsCancellationRequested) return true;   // unloading
                        applier.PutBackMeta(l.Folder, l.Expected);
                    }
                    look = null;
                    LogWrittenBack();
                }
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { /* held: again in a moment */ }
        l.Due = now + MetaLookRetry;
        if (++l.Tries < MetaLookTries) return true;
        look = null;
        host.Log.Warning("[Pickles] DJ mod update: couldn't check the DJ mod's meta.json after a change.");
        return false;
    }

    /// <summary>A queued effect change or a check starts in this tick. Not while an effect change is further on: no check starts then.</summary>
    private bool WorkAboutToStart(DateTimeOffset now)
    {
        lock (sync)
        {
            if (running != null) return false;
            bool starts = effectStatus.Busy ? effect is { Phase: EffectPhase.Queued } && verifyTask is not { IsCompleted: false }
                                            : pending == null && (checkRequested || now >= nextCheck);
            if (!starts) return false;
        }
        return host.LoggedIn();
    }

    /// <summary>The lock goes only once nothing of ours writes any more; the plugin doesn't wait longer for that than it did.</summary>
    private void ReleaseWhenDone(bool idle, Task? work)
    {
        if (idle) { ownership.Dispose(); return; }
        Task.Run(() =>
        {
            try { work?.Wait(); }
            catch (AggregateException) { }
            lock (applying) ownership.Dispose();
        });
    }
}
