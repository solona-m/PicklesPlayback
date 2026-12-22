using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace PicklesPlayback.ModUpdate;

/// <summary>One journaled file operation: the file's sha256 before and after the swap (null: no file).</summary>
public sealed record JournalEntry(string Path, string? PreSha, string? PostSha);

public sealed record Journal(string Identifier, string Folder, int ToSeq, bool Committed, List<JournalEntry> Files, JournalEntry Meta);

/// <summary>What recovery found and did.</summary>
public sealed record RecoveryResult(bool Found, bool RolledBack, bool RolledForward, IReadOnlyList<string> LeftAsIs);

/// <summary>
/// Puts a staged update in place without ever leaving the mod half-updated (docs/design/mod-update.md, crash model).
/// Staging copies each verified object next to its target as "&lt;path&gt;.cu-new". The swap is renames only:
/// target → .cu-old, .cu-new → target, journaled with each file's sha256 before and after; meta.json goes last and is the
/// commit point. Until <see cref="FinishCommit"/> the .cu-old files stay in place, so a failed check can roll back.
/// Recovery at start rolls an uncommitted swap back (only files still exactly as the swap left them) and finishes a
/// committed one.
/// </summary>
public sealed class UpdateApplier(string stateDirectory, Action<int>? sleep = null)
{
    public const string MetaFile = "meta.json";
    private readonly Action<int> sleep = sleep ?? Thread.Sleep;

    public string JournalPath => Path.Combine(stateDirectory, "journal.json");

    public bool JournalExists => File.Exists(JournalPath);

    /// <summary>Copies each write's object next to its target as .cu-new, checks it, and stages the new meta.json too.</summary>
    public void Stage(string modRoot, UpdatePlan plan, ObjectStore objects, byte[] newMeta, CancellationToken ct)
    {
        foreach (var w in plan.Writes)
        {
            ct.ThrowIfCancellationRequested();
            string target = ModPaths.ResolveInside(modRoot, w.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string staged = target + ModPaths.NewSuffix;
            File.Copy(objects.PathOf(w.Sha256), staged, overwrite: true);
            if (Fingerprinter.HashFile(staged) != w.Sha256)
            {
                File.Delete(staged);
                throw new UpdateException(UpdateProblem.ShaMismatch);
            }
        }
        File.WriteAllBytes(Path.Combine(modRoot, MetaFile + ModPaths.NewSuffix), newMeta);
    }

    /// <summary>
    /// Swaps the staged files in, meta.json last. Throws (after rolling back) when a file stays locked through three
    /// tries. On return the journal is committed and the .cu-old files are still in place.
    /// </summary>
    public void Swap(string identifier, string modRoot, int toSeq, UpdatePlan plan, string? metaPreSha, string metaPostSha)
    {
        var entries = plan.Writes.Select(w => new JournalEntry(w.Path, w.DiskSha, w.Sha256))
                         .Concat(plan.Deletes.Select(d => new JournalEntry(d.Path, d.DiskSha, null))).ToList();
        var journal = new Journal(identifier, modRoot, toSeq, false, entries, new JournalEntry(MetaFile, metaPreSha, metaPostSha));
        Directory.CreateDirectory(stateDirectory);
        WriteJournal(journal);
        try
        {
            foreach (var e in entries) SwapOne(modRoot, e);
            SwapOne(modRoot, journal.Meta);
            WriteJournal(journal with { Committed = true });
        }
        catch (Exception)
        {
            Rollback(journal, out _);
            File.Delete(JournalPath);
            throw;
        }
    }

    private void SwapOne(string modRoot, JournalEntry e)
    {
        string target = ModPaths.ResolveInside(modRoot, e.Path);
        Retry(() =>
        {
            if (File.Exists(target)) File.Move(target, target + ModPaths.OldSuffix, overwrite: true);
            if (e.PostSha != null) File.Move(target + ModPaths.NewSuffix, target);
        });
    }

    private void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (IOException) when (attempt < 3) { sleep(500); }
        }
    }

    /// <summary>After the post-reload check: moves the .cu-old files to the backup folder and drops the journal.</summary>
    /// <param name="ct">Cancelled (the plugin unloads): stops between files and keeps the journal, which finishes the move at
    /// the next start.</param>
    public void FinishCommit(string backupRoot, CancellationToken ct = default)
    {
        var journal = ReadJournal();
        if (journal == null) return;
        string dest = Path.Combine(backupRoot, journal.Identifier.ToLowerInvariant(), journal.ToSeq.ToString());
        if (Directory.Exists(Path.Combine(backupRoot, journal.Identifier.ToLowerInvariant())))
            foreach (var old in Directory.GetDirectories(Path.Combine(backupRoot, journal.Identifier.ToLowerInvariant())))
                if (!string.Equals(Path.GetFullPath(old), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    TryDelete(() => Directory.Delete(old, true));
        foreach (var e in journal.Files.Append(journal.Meta))
        {
            if (ct.IsCancellationRequested) return;
            string target = ModPaths.ResolveInside(journal.Folder, e.Path);
            string old = target + ModPaths.OldSuffix;
            if (!File.Exists(old)) continue;
            string to = Path.Combine(dest, e.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            try { File.Move(old, to, overwrite: true); }
            catch (IOException) { File.Copy(old, to, overwrite: true); File.Delete(old); }   // another volume
            TryDelete(() => File.Delete(target + ModPaths.NewSuffix));
        }
        File.Delete(JournalPath);
    }

    /// <summary>The post-reload check failed after the commit: puts every file and meta.json back from the .cu-old files.</summary>
    /// <param name="forceMeta">Put the old meta.json back even when Penumbra rewrote the new one since.</param>
    public IReadOnlyList<string> RollbackCommitted(bool forceMeta = false)
    {
        var journal = ReadJournal();
        if (journal == null) return [];
        if (forceMeta)
        {
            string meta = ModPaths.ResolveInside(journal.Folder, journal.Meta.Path);
            if (File.Exists(meta + ModPaths.OldSuffix) && Fingerprinter.HashFile(meta + ModPaths.OldSuffix) == journal.Meta.PreSha)
                File.WriteAllBytes(meta, File.ReadAllBytes(meta + ModPaths.OldSuffix));   // its sha is now the pre-apply one
        }
        Rollback(journal, out var left);
        File.Delete(JournalPath);
        return left;
    }

    /// <summary>At start, before <see cref="CleanStrays"/>: finishes or rolls back an interrupted swap.</summary>
    public RecoveryResult Recover(string backupRoot)
    {
        Journal? journal;
        try { journal = ReadJournal(); }
        catch (JsonException) { File.Delete(JournalPath); return new RecoveryResult(false, false, false, []); }
        if (journal == null) return new RecoveryResult(false, false, false, []);
        if (journal.Committed)
        {
            FinishCommit(backupRoot);
            return new RecoveryResult(true, false, true, []);
        }
        Rollback(journal, out var left);
        File.Delete(JournalPath);
        return new RecoveryResult(true, true, false, left);
    }

    /// <summary>Puts back each file still exactly as the swap left it; anything changed since is left and reported.</summary>
    private static void Rollback(Journal journal, out List<string> left)
    {
        left = [];
        foreach (var e in journal.Files.Append(journal.Meta).Reverse())
        {
            string target;
            try { target = ModPaths.ResolveInside(journal.Folder, e.Path); }
            catch (UpdateException) { left.Add(e.Path); continue; }
            string old = target + ModPaths.OldSuffix, staged = target + ModPaths.NewSuffix;
            string? current = File.Exists(target) ? Fingerprinter.HashFile(target) : null;
            string? backup = File.Exists(old) ? Fingerprinter.HashFile(old) : null;
            bool swapped = current == e.PostSha && (e.PostSha != null || current == null);
            if (current == e.PreSha && backup == null) { }   // never touched
            else if (current == null && backup != null && backup == e.PreSha) File.Move(old, target);   // half-done swap
            else if (swapped && backup == e.PreSha)
            {
                if (File.Exists(target)) File.Delete(target);
                if (backup != null) File.Move(old, target);
            }
            else if (swapped && e.PreSha == null && backup == null) { if (File.Exists(target)) File.Delete(target); }
            else if (!(current == e.PreSha)) left.Add(e.Path);
            TryDelete(() => File.Delete(staged));
            if (File.Exists(old) && current == e.PreSha) TryDelete(() => File.Delete(old));
        }
    }

    /// <summary>Removes leftover .cu-new / .cu-old files from the mod (they'd be packed into an exported .pmp). Never while a journal exists.</summary>
    public int CleanStrays(string modRoot)
    {
        if (JournalExists || !Directory.Exists(modRoot)) return 0;
        int n = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var f in Directory.EnumerateFiles(modRoot, "*", options).ToList())
            if (ModPaths.IsStaged(f)) { TryDelete(() => File.Delete(f)); n++; }
        return n;
    }

    public Journal? ReadJournal() => File.Exists(JournalPath) ? JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(JournalPath)) : null;

    private void WriteJournal(Journal j) => UpdateStateStore.WriteAtomic(JournalPath, JsonSerializer.SerializeToUtf8Bytes(j));

    private static void TryDelete(Action delete)
    {
        try { delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next start */ }
    }
}
