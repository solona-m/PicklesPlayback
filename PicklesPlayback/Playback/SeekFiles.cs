using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Playback;

/// <summary>Why a seek's cut wasn't made.</summary>
public enum SeekFailure { None, Unsupported, ReadFailed, PastEnd }

/// <summary>
/// A cut: each of the song's .scd game paths → the absolute path of the file written for it, and where in the song it
/// really starts. <see cref="Files"/> is empty when the cut failed.
/// </summary>
internal sealed record SeekCut(bool Ok, IReadOnlyDictionary<string, string> Files, TimeSpan Start, SeekFailure Failure)
{
    public static SeekCut Fail(SeekFailure failure) => new(false, new Dictionary<string, string>(), TimeSpan.Zero, failure);
}

/// <summary>A cut being made, away from the game's thread.</summary>
internal interface ISeekJob
{
    /// <summary>The result, once: false while it is still being made.</summary>
    bool TryTake(out SeekCut cut);

    /// <summary>The result isn't wanted any more: its files go.</summary>
    void Cancel();
}

/// <summary>
/// The files a seek plays: written on a cut, deleted once Penumbra and the game are off them. Never throws. They live in
/// a <c>Cue-cumber seek</c> folder in Penumbra's mod folder, so sync plugins share them (docs/design/song-seek.md).
/// </summary>
internal interface ISeekFiles
{
    /// <summary>
    /// Starts cutting the rest of the song from the point. The mod folder and sources both come from <paramref name="resolved"/>.
    /// A point past the audio's real end is moved to 1 s before it.
    /// </summary>
    ISeekJob Begin(Song resolved, TimeSpan position);

    /// <summary>Cancels every cut still being made; the task to wait for at unload, or null.</summary>
    Task? CancelAll();

    /// <summary>Deletes a cut that was never used.</summary>
    void Discard(SeekCut cut);

    /// <summary>Deletes every cut file but <paramref name="current"/>'s (null: all of them); retries any it couldn't before.
    /// A cut still being made is left alone.</summary>
    void KeepOnly(SeekCut? current);

    /// <summary>Deletes every cut file (unload). Makes no Penumbra call.</summary>
    void DeleteAll();

    /// <summary>
    /// Deletes leftover <c>seek-*.scd</c> / <c>seek-*.part</c> files (not this session's) from the cut folder in that mod
    /// root; once per root. Never throws.
    /// </summary>
    void SweepLeftovers(string modRoot);
}

/// <summary>
/// Cut files in <c>&lt;Penumbra mod root&gt;\Cue-cumber seek\seek-&lt;guid&gt;.scd</c>. Mare-style sync plugins only share
/// files under Penumbra's mod folder, so a cut anywhere else plays for the user alone and synced players hear vanilla
/// music. The folder has no meta.json, so Penumbra doesn't list it as a mod; it is removed once empty. A cut is written
/// as <c>.part</c> and then renamed, so a file watcher never hashes half a file. Only the cut folder is checked for links
/// and for a meta.json (a real mod by that name): the root is Penumbra's own setting and may itself be a junction.
/// The source comes from the mod's own Files map, so it's untrusted: it must resolve strictly inside the mod folder,
/// which must sit inside the mod root, and it's capped in size. A delete that fails (the game may still hold the file)
/// is retried at the next cleanup, and leftovers from a crash are swept once the mod root is known. Earlier builds' cut
/// folder (in the plugin's config folder) is swept at construction and never written again. Log lines never carry a path.
/// Reading, cutting and writing run on one worker (<see cref="Job"/>); everything else here is the game thread's.
/// </summary>
internal sealed class SeekFileStore : ISeekFiles
{
    public const long MaxSourceBytes = SongSource.MaxBytes;
    public const string FolderName = "Cue-cumber seek";
    private const string Prefix = "seek-";
    private const string CutExt = ".scd", PartExt = ".part";

    private readonly Func<string?> modRoot;
    private readonly ILogSink log;
    private readonly long maxSourceBytes;
    private readonly Func<Guid> newGuid;
    private readonly TaskScheduler scheduler;
    private readonly HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);   // written (or held leftovers), not yet deleted
    private readonly HashSet<string> dirs = new(StringComparer.OrdinalIgnoreCase);    // cut folders used or swept, removed once empty
    private readonly HashSet<string> sweptRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? legacyDir;
    private readonly List<Job> live = new();      // being made, or not taken yet
    private Task worker = Task.CompletedTask;     // one cut at a time, in order

    public SeekFileStore(Func<string?> modRoot, string? legacyDir, ILogSink log, long maxSourceBytes = MaxSourceBytes,
                         Func<Guid>? newGuid = null, TaskScheduler? scheduler = null)
    {
        this.modRoot = modRoot;   // never invoked here: no IPC at construction
        this.log = log;
        this.maxSourceBytes = maxSourceBytes;
        this.newGuid = newGuid ?? Guid.NewGuid;
        this.scheduler = scheduler ?? TaskScheduler.Default;
        this.legacyDir = legacyDir == null ? null : Path.GetFullPath(legacyDir);
        if (this.legacyDir != null) SweepLegacy(this.legacyDir);
    }

    // ------------------------------------------------------------------ the folder

    /// <summary>The cut folder in <paramref name="root"/>, if the root is usable and the folder may be used.</summary>
    private bool CutFolder(string? root, out string dir)
    {
        dir = "";
        try
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return false;
            dir = Path.Combine(root, FolderName);   // Penumbra's string form of its root, not re-canonicalised
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        return FolderUsable(dir, checkMeta: true);
    }

    /// <summary>
    /// False when a file sits where the folder should be, the folder is a junction or symlink (or can't be checked), or
    /// (with <paramref name="checkMeta"/>) it holds a meta.json. A folder that doesn't exist yet is usable.
    /// </summary>
    internal static bool FolderUsable(string dir, bool checkMeta)
    {
        try
        {
            if (File.Exists(dir)) return false;
            if (!Directory.Exists(dir)) return true;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false;
            return !checkMeta || !File.Exists(Path.Combine(dir, "meta.json"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private bool IsLegacy(string dir) => legacyDir != null && string.Equals(dir, legacyDir, StringComparison.OrdinalIgnoreCase);

    public void SweepLeftovers(string modRoot)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(modRoot)) return;
            Settle();
            if (!sweptRoots.Add(Path.TrimEndingDirectorySeparator(modRoot))) return;
            if (!CutFolder(modRoot, out string dir))
            {
                log.Warning("[Pickles] Seek: the cut folder in the Penumbra mod folder can't be used.");   // once per root
                return;
            }
            if (!Directory.Exists(dir)) return;
            dirs.Add(dir);
            DeleteLeftovers(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Warning("[Pickles] Couldn't clear old seek files: " + LogText.Describe(e));
        }
    }

    private void SweepLegacy(string dir)
    {
        try
        {
            if (!Directory.Exists(dir) || !FolderUsable(dir, checkMeta: false)) return;
            dirs.Add(dir);
            DeleteLeftovers(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Warning("[Pickles] Couldn't clear old seek files: " + LogText.Describe(e));
        }
    }

    private void DeleteLeftovers(string dir)
    {
        // This session's files are known by name (a unique guid), not by path: another spelling of the same root (or a
        // junction to it) must not make the live cut look like a leftover.
        var mine = new HashSet<string>(files.Concat(live.SelectMany(j => j.Outputs)).Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(dir, Prefix + "*").Where(IsSeekFile))
        {
            if (mine.Contains(Path.GetFileName(f))) continue;     // this session's: KeepOnly decides
            if (!TryDelete(f)) files.Add(f);     // still held: the next cleanup tries again
        }
        TryRemoveEmpty(dir);
    }

    private static bool IsSeekFile(string path)
    {
        string ext = Path.GetExtension(path);
        return Path.GetFileName(path).StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            && (ext.Equals(CutExt, StringComparison.OrdinalIgnoreCase) || ext.Equals(PartExt, StringComparison.OrdinalIgnoreCase));
    }

    private void TryRemoveEmpty(string dir)
    {
        if (live.Count > 0) return;   // a cut being made is about to write there
        try
        {
            if (!Directory.Exists(dir) || !FolderUsable(dir, checkMeta: !IsLegacy(dir))) return;
            if (Directory.EnumerateFileSystemEntries(dir).Any()) return;
            Directory.Delete(dir, recursive: false);
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Seek: the cut folder couldn't be removed yet: " + e.GetType().Name);
        }
    }

    private void TryRemoveEmptyAll()
    {
        foreach (var d in dirs.ToList()) TryRemoveEmpty(d);
    }

    // ------------------------------------------------------------------ cuts

    public ISeekJob Begin(Song song, TimeSpan position)
    {
        Settle();
        if (song.SongFiles is not { Count: > 0 } sources) return new Refused();
        string? root = modRoot();
        if (root == null || !ModReader.TryResolve(root, song.Key.ModDirectory, out string modPath))
        {
            log.Warning("[Pickles] Seek: the song's mod folder isn't inside the Penumbra mod folder.");
            return new Refused();
        }
        if (!CutFolder(root, out string dir))
        {
            log.Warning("[Pickles] Seek: the cut folder in the Penumbra mod folder can't be used.");
            return new Refused();
        }
        SweepLeftovers(root);

        var bySource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // resolved source → cut file
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (gamePath, source) in sources)
        {
            if (!SongSource.TryResolveIn(modPath, source, out string full))
            {
                log.Warning("[Pickles] Seek: the song's file path leaves its mod folder.");
                return new Refused();
            }
            if (!bySource.TryGetValue(full, out string? cutFile))
                bySource[full] = cutFile = Path.Combine(dir, Prefix + newGuid().ToString("N") + CutExt);
            map[gamePath] = cutFile;
        }
        dirs.Add(dir);
        var job = new Job(this, dir, bySource, map, position, maxSourceBytes);
        live.Add(job);
        worker = worker.ContinueWith(_ => job.Run(), scheduler);
        return job;
    }

    public Task? CancelAll()
    {
        foreach (var j in live) j.Cancel();
        return worker.IsCompleted ? null : worker;
    }

    /// <summary>Cancelled cuts that have finished: what they couldn't delete themselves is ours to retry.</summary>
    private void Settle()
    {
        foreach (var j in live.Where(j => j.Cancelled && j.Done).ToList()) Close(j, keep: false);
    }

    private void Close(Job job, bool keep)
    {
        live.Remove(job);
        foreach (var (warn, text) in job.Notes)
            if (warn) log.Warning(text); else log.Info(text);
        foreach (var f in job.Written)
            if (keep || !TryDelete(f)) files.Add(f);
        if (!keep) TryRemoveEmptyAll();
    }

    /// <summary>A cut that couldn't start.</summary>
    private sealed class Refused : ISeekJob
    {
        public bool TryTake(out SeekCut cut)
        {
            cut = SeekCut.Fail(SeekFailure.ReadFailed);
            return true;
        }

        public void Cancel() { }
    }

    /// <summary>
    /// One cut. <see cref="Run"/> is on the worker and touches only this object's state, which the game thread reads
    /// once <see cref="Done"/>. A cancelled one deletes what it wrote.
    /// </summary>
    private sealed class Job(SeekFileStore store, string dir, IReadOnlyDictionary<string, string> bySource, IReadOnlyDictionary<string, string> map,
                             TimeSpan position, long maxSourceBytes) : ISeekJob
    {
        private static readonly TimeSpan BeforeEnd = TimeSpan.FromSeconds(1);

        private volatile bool cancelled, done;
        private bool taken;
        private SeekCut result = SeekCut.Fail(SeekFailure.ReadFailed);

        public bool Cancelled => cancelled;
        public bool Done => done;

        /// <summary>On disk after the run: the cut's files, or what a failed one couldn't delete.</summary>
        public List<string> Written { get; } = new();
        public List<(bool Warning, string Text)> Notes { get; } = new();
        public IEnumerable<string> Outputs => bySource.Values.SelectMany(f => new[] { f, PartOf(f) });

        private static string PartOf(string file) => Path.ChangeExtension(file, PartExt);

        public void Cancel() => cancelled = true;

        public bool TryTake(out SeekCut cut)
        {
            cut = result;
            if (!done || cancelled || taken) return false;
            taken = true;
            cut = result;
            store.Close(this, keep: result.Ok);
            return true;
        }

        public void Run()
        {
            try
            {
                if (!cancelled) result = CutAll();
            }
            catch (Exception e)   // nothing may be lost on the worker
            {
                Notes.Add((true, "[Pickles] Seek: the cut failed: " + LogText.Describe(e)));
                result = SeekCut.Fail(SeekFailure.ReadFailed);
            }
            if (cancelled || !result.Ok) DeleteWritten();
            done = true;
        }

        private SeekCut CutAll()
        {
            var at = position;
            var first = CutAt(at, out bool pastEnd);
            if (!pastEnd) return first;

            // The name says the song is longer than its audio: one point for all of its files, 1 s before the shortest one's end.
            DeleteWritten();
            TimeSpan? shortest = null;
            foreach (var source in bySource.Keys)
            {
                if (cancelled || !TryRead(source, out byte[]? data)) return SeekCut.Fail(SeekFailure.ReadFailed);
                var r = ScdCutter.Cut(data, position);
                if (r.Error is not (ScdCutError.None or ScdCutError.PastEnd)) return NotCut(r.Error);
                if (shortest == null || r.Length < shortest) shortest = r.Length;
            }
            at = shortest!.Value - BeforeEnd;
            if (at <= TimeSpan.Zero) return NotCut(ScdCutError.PastEnd);
            return CutAt(at, out _);
        }

        private SeekCut CutAt(TimeSpan at, out bool pastEnd)
        {
            pastEnd = false;
            TimeSpan? start = null;
            foreach (var (source, cutFile) in bySource)
            {
                if (cancelled || !TryRead(source, out byte[]? data)) return SeekCut.Fail(SeekFailure.ReadFailed);
                var r = ScdCutter.Cut(data, at);
                pastEnd = r.Error == ScdCutError.PastEnd;
                if (pastEnd) return SeekCut.Fail(SeekFailure.PastEnd);
                if (r.Error != ScdCutError.None) return NotCut(r.Error);
                if (cancelled || !WriteThenRename(cutFile, r.Data!)) return SeekCut.Fail(SeekFailure.ReadFailed);
                start ??= r.Start;
            }
            return new SeekCut(true, map, start ?? TimeSpan.Zero, SeekFailure.None);
        }

        private SeekCut NotCut(ScdCutError error)
        {
            Notes.Add((false, $"[Pickles] Seek: the song's file can't be cut ({error})."));
            return SeekCut.Fail(error == ScdCutError.PastEnd ? SeekFailure.PastEnd : SeekFailure.Unsupported);
        }

        /// <summary>Writes the .part, then renames it (no overwrite).</summary>
        private bool WriteThenRename(string final, byte[] data)
        {
            string part = PartOf(final);
            try
            {
                Directory.CreateDirectory(dir);
                if (!FolderUsable(dir, checkMeta: true))   // made into a link (or a mod) since the check
                {
                    Notes.Add((true, "[Pickles] Seek: the cut folder in the Penumbra mod folder can't be used."));
                    return false;
                }
                Written.Add(part);
                File.WriteAllBytes(part, data);
                File.Move(part, final, overwrite: false);
                Written.Remove(part);
                Written.Add(final);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                Notes.Add((true, "[Pickles] Seek: couldn't write the cut: " + LogText.Describe(e)));
                return false;   // what's in Written goes: the part, never a final name it didn't make
            }
        }

        private void DeleteWritten() => Written.RemoveAll(f =>
        {
            try
            {
                File.Delete(f);
                return true;
            }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }   // the next cleanup tries again
        });

        private bool TryRead(string path, out byte[]? data)
        {
            data = null;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length > maxSourceBytes)
                {
                    Notes.Add((false, $"[Pickles] Seek: the song's file is over {maxSourceBytes / (1024 * 1024)} MB."));
                    return false;
                }
                data = new byte[fs.Length];
                fs.ReadExactly(data);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                Notes.Add((true, "[Pickles] Seek: couldn't read the song's file: " + LogText.Describe(e)));
                return false;
            }
        }
    }

    public void Discard(SeekCut cut)
    {
        foreach (var f in cut.Files.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            if (TryDelete(f)) files.Remove(f);
        TryRemoveEmptyAll();
    }

    public void KeepOnly(SeekCut? current)
    {
        Settle();
        var keep = new HashSet<string>(current?.Files.Values ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.ToList())
        {
            if (keep.Contains(f)) continue;
            if (TryDelete(f)) files.Remove(f);
        }
        TryRemoveEmptyAll();
    }

    public void DeleteAll() => KeepOnly(null);

    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);   // a missing file is no error
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;   // its folder is gone (or never was: a write that failed), so the file is too
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Seek: a cut file is still in use: " + e.GetType().Name);
            return false;
        }
    }
}
