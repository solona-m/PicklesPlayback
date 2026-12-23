using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace PicklesPlayback.ModUpdate;

/// <summary>One journaled file operation: the file's sha256 before and after the swap (null: no file).</summary>
public sealed record JournalEntry(string Path, string? PreSha, string? PostSha);

/// <summary>The Playlist Editor's state.json as part of a swap: it lies outside the mod, under its own root (docs/adr/0004).</summary>
public sealed record EditorFile(string Root, JournalEntry Entry);

/// <param name="Editor">Null when the swap moves no recorded booth picture, and in journals from before there were any.</param>
public sealed record Journal(string Identifier, string Folder, int ToSeq, bool Committed, List<JournalEntry> Files, JournalEntry Meta,
                             EditorFile? Editor = null);

/// <summary>The editor's state.json before (its sha256) and after a swap.</summary>
public sealed record EditorSwap(string Root, string Path, string PreSha, byte[] Content);

/// <summary>What recovery found and did.</summary>
public sealed record RecoveryResult(bool Found, bool RolledBack, bool RolledForward, IReadOnlyList<string> LeftAsIs);

/// <summary>
/// Puts a staged update in place without ever leaving the mod half-updated (docs/design/mod-update.md, crash model).
/// Staging copies each verified object next to its target as "&lt;path&gt;.cu-new". The swap is renames only:
/// target → .cu-old, .cu-new → target, journaled with each file's sha256 before and after; meta.json goes last and is the
/// commit point. Until <see cref="FinishCommit"/> the .cu-old files stay in place, so a failed check can roll back.
/// Recovery at start rolls an uncommitted swap back (only files still exactly as the swap left them) and finishes a
/// committed one.
/// The editor's state.json, when it is part of the swap, goes first and is put back last: at every step in between its
/// rows name both the old and the new content of a booth file, so the editor always knows the file as its own.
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
    public void Swap(string identifier, string modRoot, int toSeq, UpdatePlan plan, string? metaPreSha, string metaPostSha,
                     EditorSwap? editor = null)
    {
        var entries = plan.Writes.Select(w => new JournalEntry(w.Path, w.DiskSha, w.Sha256))
                         .Concat(plan.Deletes.Select(d => new JournalEntry(d.Path, d.DiskSha, null))).ToList();
        var journal = new Journal(identifier, modRoot, toSeq, false, entries, new JournalEntry(MetaFile, metaPreSha, metaPostSha),
                                  editor == null ? null : new EditorFile(editor.Root, new JournalEntry(editor.Path, editor.PreSha, UpdateFormats.Sha256(editor.Content))));
        Directory.CreateDirectory(stateDirectory);
        WriteJournal(journal);
        try
        {
            if (editor != null) SwapEditor(journal.Editor!, editor.Content);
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

    /// <summary>Copy, check, then one replacing move: state.json is never missing, whatever stops the swap.</summary>
    private void SwapEditor(EditorFile editor, byte[] content)
    {
        string target = ModPaths.ResolveInside(editor.Root, editor.Entry.Path);
        string old = target + ModPaths.OldSuffix, staged = target + ModPaths.NewSuffix;
        Retry(() =>
        {
            File.Copy(target, old, overwrite: true);
            File.WriteAllBytes(staged, content);
        });
        if (Fingerprinter.HashFile(old) != editor.Entry.PreSha || Fingerprinter.HashFile(staged) != editor.Entry.PostSha)
            throw new UpdateException(UpdateProblem.Locked, "the Playlist Editor's record changed");
        Retry(() => File.Move(staged, target, overwrite: true));
    }

    /// <summary>Puts state.json back if it is still what the swap wrote; one the editor wrote since stays.</summary>
    private void UndoEditor(EditorFile editor, List<string> left)
    {
        string target;
        try { target = ModPaths.ResolveInside(editor.Root, editor.Entry.Path); }
        catch (UpdateException) { left.Add(editor.Entry.Path); return; }
        string old = target + ModPaths.OldSuffix;
        Retry(() =>
        {
            string? current = File.Exists(target) ? Fingerprinter.HashFile(target) : null;
            if (current == editor.Entry.PostSha && File.Exists(old) && Fingerprinter.HashFile(old) == editor.Entry.PreSha)
                File.Move(old, target, overwrite: true);
            else if (current != editor.Entry.PreSha) left.Add(editor.Entry.Path);
        });
        TryDelete(() => File.Delete(target + ModPaths.NewSuffix));
        TryDelete(() => File.Delete(old));
    }

    private void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception e) when (attempt < 3 && e is (IOException or UnauthorizedAccessException)) { sleep(500); }   // a held target is "access denied"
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
        if (journal.Editor is { } editor)
            TryDelete(() => File.Delete(ModPaths.ResolveInside(editor.Root, editor.Entry.Path) + ModPaths.OldSuffix));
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
                journal = journal with { Meta = journal.Meta with { PostSha = File.Exists(meta) ? Fingerprinter.HashFile(meta) : null } };
        }
        // from here on it is an undo: if it stops halfway, recovery goes on with it instead of finishing the update
        journal = journal with { Committed = false };
        // A journal that can't be written doesn't stop the undo. Once every file is back, Recover drops a leftover one;
        // should the undo fail as well, recovery can only finish the update, and the next check plans from what is on disk.
        try { Retry(() => WriteJournal(journal)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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
        if (journal.Committed && !journal.Files.Append(journal.Meta).Any(e => HasOld(journal.Folder, e.Path)))
        {   // nothing left to move: undone, or finished but for the journal. The backups there are stay.
            if (journal.Editor is { } editor) TryDelete(() => File.Delete(ModPaths.ResolveInside(editor.Root, editor.Entry.Path) + ModPaths.OldSuffix));
            File.Delete(JournalPath);
            return new RecoveryResult(true, false, false, []);
        }
        if (journal.Committed)
        {
            FinishCommit(backupRoot);
            return new RecoveryResult(true, false, true, []);
        }
        Rollback(journal, out var left);
        File.Delete(JournalPath);
        return new RecoveryResult(true, true, false, left);
    }

    private static bool HasOld(string modRoot, string path)
    {
        try { return File.Exists(ModPaths.ResolveInside(modRoot, path) + ModPaths.OldSuffix); }
        catch (UpdateException) { return true; }   // left to FinishCommit, as before
    }

    /// <summary>Puts back each file still exactly as the swap left it; anything changed since is left and reported.</summary>
    private void Rollback(Journal journal, out List<string> left)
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
        if (journal.Editor is { } editor) UndoEditor(editor, left);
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { /* next start */ }
    }
}
