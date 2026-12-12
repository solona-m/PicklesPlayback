using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PicklesPlayback.Logging;

namespace PicklesPlayback.TitleVfx;

/// <summary>Why a song's scroller files weren't written.</summary>
public enum TitleWriteFailure { None, FolderUnusable, PathTooLong, WriteRefused }

/// <summary>One song's scroller files: game path → absolute local path, or why there are none.</summary>
internal sealed record TitleFiles(string Id, IReadOnlyDictionary<string, string> Map, TitleWriteFailure Failure)
{
    public bool Ok => Failure == TitleWriteFailure.None;

    public static TitleFiles Fail(string id, TitleWriteFailure failure) => new(id, new Dictionary<string, string>(), failure);
}

/// <summary>The scroller's files on disk. Never throws.</summary>
internal interface ITitleVfxFiles
{
    /// <summary>Writes the song's effect and texture into the scroller folder in <paramref name="modRoot"/>.</summary>
    TitleFiles Write(string? modRoot, string id, byte[] avfx, byte[] atex);

    /// <summary>Deletes a song's files that were never used.</summary>
    void Discard(string id);

    /// <summary>Deletes every file this session wrote but <paramref name="id"/>'s (null: all); retries any it couldn't before.</summary>
    void KeepOnly(string? id);

    /// <summary>Deletes every file this session wrote (unload).</summary>
    void DeleteAll();

    /// <summary>Deletes leftover scroller files (not this session's) from the folder in that mod root; once per root.</summary>
    void SweepLeftovers(string modRoot);

    /// <summary>The id in a resolved file name when it is a scroller effect in this mod root's scroller folder, else null.</summary>
    string? OwnEffectId(string? modRoot, string? resolvedPath);
}

/// <summary>
/// Files in <c>&lt;Penumbra mod root&gt;\Cue-cumber title\</c>: <c>scroller-&lt;id&gt;.avfx</c> and <c>title-&lt;id&gt;.atex</c>.
/// Sync plugins only share files under Penumbra's mod folder (docs/design/title-scroller.md), as for the seek's cuts.
/// The folder has no meta.json, so Penumbra doesn't list it as a mod, and it is removed once empty. Each file is written
/// as <c>.part</c> and then renamed. The folder is refused when it is a junction or symlink, a file sits there, or it
/// holds a meta.json. A local path must stay under Penumbra's game path limit. A delete that fails is retried at the
/// next cleanup. Log lines never carry a path.
/// </summary>
internal sealed class TitleVfxFileStore(ILogSink log, int maxPathBytes = TitleVfxFileStore.MaxPathBytes) : ITitleVfxFiles
{
    public const string FolderName = "Cue-cumber title";
    public const string EffectPrefix = "scroller-", TexturePrefix = "title-";
    public const string EffectExt = ".avfx", TextureExt = ".atex", PartExt = ".part";

    /// <summary>Penumbra's Utf8GamePath.MaxGamePathLength (2 &lt;&lt; 10): a longer path is refused.</summary>
    public const int MaxPathBytes = 2048;

    private readonly HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);   // written, not yet deleted
    private readonly HashSet<string> dirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> sweptRoots = new(StringComparer.OrdinalIgnoreCase);

    private static bool Folder(string? root, out string dir)
    {
        dir = "";
        try
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return false;
            dir = Path.Combine(root, FolderName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        return FolderUsable(dir);
    }

    private static bool FolderUsable(string dir)
    {
        try
        {
            if (File.Exists(dir)) return false;
            if (!Directory.Exists(dir)) return true;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false;
            return !File.Exists(Path.Combine(dir, "meta.json"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public TitleFiles Write(string? modRoot, string id, byte[] avfx, byte[] atex)
    {
        if (!TitleVfxTuning.IsId(id)) return TitleFiles.Fail(id, TitleWriteFailure.WriteRefused);
        if (!Folder(modRoot, out string dir))
        {
            log.Warning("[Pickles] Title scroller: the folder in the Penumbra mod folder can't be used.");
            return TitleFiles.Fail(id, TitleWriteFailure.FolderUnusable);
        }
        string effect = Path.Combine(dir, EffectPrefix + id + EffectExt);
        string texture = Path.Combine(dir, TexturePrefix + id + TextureExt);
        foreach (var p in new[] { effect + PartExt, texture + PartExt })
        {
            if (Encoding.UTF8.GetByteCount(p) >= maxPathBytes)
            {
                log.Warning("[Pickles] Title scroller: the Penumbra mod folder's path is too long for the scroller's files.");
                return TitleFiles.Fail(id, TitleWriteFailure.PathTooLong);
            }
        }
        var written = new List<string>();
        if (!WriteThenRename(dir, texture, atex, written) || !WriteThenRename(dir, effect, avfx, written))
        {
            foreach (var w in written)
                if (!TryDelete(w)) files.Add(w);
            TryRemoveEmpty(dir);
            return TitleFiles.Fail(id, TitleWriteFailure.WriteRefused);
        }
        dirs.Add(dir);
        files.Add(effect);
        files.Add(texture);
        return new TitleFiles(id, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TitleVfxTuning.Trigger] = effect,
            [TitleVfxTuning.TexturePath(id)] = texture,
        }, TitleWriteFailure.None);
    }

    private bool WriteThenRename(string dir, string final, byte[] data, List<string> written)
    {
        string part = final + PartExt;
        try
        {
            Directory.CreateDirectory(dir);
            if (!FolderUsable(dir))
            {
                log.Warning("[Pickles] Title scroller: the folder in the Penumbra mod folder can't be used.");
                return false;
            }
            written.Add(part);
            File.WriteAllBytes(part, data);
            File.Move(part, final, overwrite: false);
            written.Remove(part);
            written.Add(final);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            log.Warning("[Pickles] Title scroller: couldn't write its files: " + LogText.Describe(e));
            return false;
        }
    }

    public void Discard(string id)
    {
        foreach (var f in files.Where(f => IdOf(f) == id).ToList())
            if (TryDelete(f)) files.Remove(f);
        TryRemoveEmptyAll();
    }

    public void KeepOnly(string? id)
    {
        foreach (var f in files.ToList())
        {
            if (id != null && IdOf(f) == id) continue;
            if (TryDelete(f)) files.Remove(f);
        }
        TryRemoveEmptyAll();
    }

    public void DeleteAll() => KeepOnly(null);

    public void SweepLeftovers(string modRoot)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(modRoot)) return;
            if (sweptRoots.Contains(Path.TrimEndingDirectorySeparator(modRoot))) return;
            if (!Folder(modRoot, out string dir)) return;   // unusable now: swept once it is usable
            sweptRoots.Add(Path.TrimEndingDirectorySeparator(modRoot));
            if (!Directory.Exists(dir)) return;
            dirs.Add(dir);
            var mine = new HashSet<string>(files.Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(dir).Where(IsScrollerFile))
            {
                if (mine.Contains(Path.GetFileName(f))) continue;   // this session's: KeepOnly decides
                if (!TryDelete(f)) files.Add(f);
            }
            TryRemoveEmpty(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Warning("[Pickles] Title scroller: couldn't clear old files: " + LogText.Describe(e));
        }
    }

    public string? OwnEffectId(string? modRoot, string? resolvedPath)
    {
        try
        {
            if (string.IsNullOrEmpty(resolvedPath) || !Folder(modRoot, out string dir)) return null;
            if (!Path.IsPathFullyQualified(resolvedPath)) return null;
            string full = Path.GetFullPath(resolvedPath);
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) return null;
            string name = Path.GetFileName(full);
            if (!name.StartsWith(EffectPrefix, StringComparison.Ordinal) || !name.EndsWith(EffectExt, StringComparison.Ordinal)) return null;
            string id = name[EffectPrefix.Length..^EffectExt.Length];
            return TitleVfxTuning.IsId(id) ? id : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The id in one of our file names (with or without .part), or null.</summary>
    internal static string? IdOf(string path)
    {
        string name = Path.GetFileName(path);
        if (name.EndsWith(PartExt, StringComparison.OrdinalIgnoreCase)) name = name[..^PartExt.Length];
        foreach (var (prefix, ext) in new[] { (EffectPrefix, EffectExt), (TexturePrefix, TextureExt) })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return name[prefix.Length..^ext.Length];
        return null;
    }

    private static bool IsScrollerFile(string path) => IdOf(path) != null;

    private void TryRemoveEmpty(string dir)
    {
        try
        {
            if (!Directory.Exists(dir) || !FolderUsable(dir)) return;
            if (Directory.EnumerateFileSystemEntries(dir).Any()) return;
            Directory.Delete(dir, recursive: false);
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Title scroller: the folder couldn't be removed yet: " + e.GetType().Name);
        }
    }

    private void TryRemoveEmptyAll()
    {
        foreach (var d in dirs.ToList()) TryRemoveEmpty(d);
    }

    private bool TryDelete(string path)
    {
        try
        {
            try
            {
                File.Delete(path);
            }
            catch (UnauthorizedAccessException) when (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);   // only scroller files reach here
                File.Delete(path);
            }
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Debug("[Pickles] Title scroller: a file is still in use: " + e.GetType().Name);
            return false;
        }
    }
}
