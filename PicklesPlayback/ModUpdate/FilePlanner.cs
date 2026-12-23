using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PicklesPlayback.ModUpdate;

/// <summary>A file to write: its path in the mod and the object (sha256) that becomes its content.</summary>
/// <param name="Generated">Made on this machine (a moved booth picture), so it is never downloaded.</param>
public sealed record FileWrite(string Path, string Sha256, long Size, string? DiskSha, bool Generated = false);

/// <summary>A file to delete, with the content it has now.</summary>
public sealed record FileDelete(string Path, string DiskSha);

/// <summary>A file the player changed: kept as it is.</summary>
public sealed record KeptFile(string Path, bool PicklesRemoved);

/// <summary>A changed file the new release has too, whether or not the release changed it.</summary>
public sealed record ModifiedFile(string Path, string DiskSha, ManifestFile Target)
{
    public string Key => Target.Key;
}

/// <summary>A kept picture texture whose panel may have moved. Panel: "table", "laptop", or the file name.</summary>
public sealed record PictureWarning(string Panel, string Path);

public sealed record UpdatePlan(IReadOnlyList<FileWrite> Writes, IReadOnlyList<FileDelete> Deletes, IReadOnlyList<KeptFile> Kept,
                                IReadOnlyList<PictureWarning> PictureWarnings)
{
    public bool Empty => Writes.Count == 0 && Deletes.Count == 0;

    /// <summary>Objects to download: one per distinct sha256.</summary>
    public IEnumerable<(string Sha256, long Size)> Downloads => Writes.Where(w => !w.Generated).GroupBy(w => w.Sha256).Select(g => (g.Key, g.First().Size));

    /// <summary>Files restored or healed rather than changed by the release.</summary>
    public int Repaired { get; init; }

    /// <summary>The player's own versions of files the release has: what <see cref="Booth.BoothRebaser"/> looks at.</summary>
    public IReadOnlyList<ModifiedFile> Modified { get; init; } = [];

    /// <summary>Booth pictures moved onto this release's booth.</summary>
    public int Rebased => Writes.Count(w => w.Generated);
}

/// <summary>
/// Which files an update writes, deletes or keeps (docs/design/mod-update.md). A file counts as the player's own change
/// when its content matches no published version of that path; those are always kept. Only files the merged meta.json
/// uses, or new upstream paths, are written when missing, so files of options the player deleted never come back.
/// </summary>
public static class FilePlanner
{
    public const string TablePanel = "table", LaptopPanel = "laptop";

    /// <summary>The Playlist Editor's picture textures, by file name.</summary>
    private static readonly Dictionary<string, string> PictureFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eq55.atex"] = TablePanel,
        ["eq3.atex"] = LaptopPanel,
    };

    /// <param name="baseFiles">The installed release's files (key → sha).</param>
    /// <param name="known">Every published sha per path key, over all releases seen.</param>
    /// <param name="upstream">The new release.</param>
    /// <param name="disk">The mod folder now (key → (relative path, sha)), meta.json and staged files left out.</param>
    /// <param name="merged">The merged meta.json.</param>
    /// <param name="rebased">Changed files that are a known edit (ADR 0004): path key → the content to leave there. A
    /// file's own hash means it is right as it is: neither written nor listed as kept.</param>
    public static UpdatePlan Plan(IReadOnlyDictionary<string, string> baseFiles, IReadOnlyDictionary<string, HashSet<string>> known,
                                  Manifest upstream, IReadOnlyDictionary<string, (string Path, string Sha)> disk, JsonObject merged,
                                  IReadOnlyDictionary<string, (string Sha, long Size)>? rebased = null)
    {
        var referenced = MetaMerge.FilesValues(merged).Where(v => ModPaths.SafeRelative(v)).Select(ModPaths.Norm).ToHashSet(StringComparer.Ordinal);
        var writes = new List<FileWrite>();
        var deletes = new List<FileDelete>();
        var kept = new List<KeptFile>();
        var changedFiles = new List<ModifiedFile>();
        int repaired = 0;
        var modified = new List<string>();   // the player's own versions of listed files
        bool Known(string key, string sha) => known.TryGetValue(key, out var set) && set.Contains(sha)
                                              || baseFiles.TryGetValue(key, out var b) && b == sha;

        foreach (var f in upstream.Files)
        {
            bool isNew = !baseFiles.ContainsKey(f.Key);
            if (!disk.TryGetValue(f.Key, out var d))
            {
                if (referenced.Contains(f.Key) || isNew)
                {
                    writes.Add(new FileWrite(f.Path, f.Sha256, f.Size, null));
                    if (!isNew) repaired++;
                }
                continue;
            }
            if (d.Sha == f.Sha256) continue;
            if (Known(f.Key, d.Sha))
            {
                writes.Add(new FileWrite(d.Path, f.Sha256, f.Size, d.Sha));   // the disk's own spelling of the path
                if (baseFiles.TryGetValue(f.Key, out var b) && b == f.Sha256) repaired++;
            }
            else if (rebased != null && rebased.TryGetValue(f.Key, out var moved))
            {
                if (moved.Sha != d.Sha) writes.Add(new FileWrite(d.Path, moved.Sha, moved.Size, d.Sha, Generated: true));
            }
            else
            {
                changedFiles.Add(new ModifiedFile(d.Path, d.Sha, f));
                modified.Add(d.Path);
                // reported only when this release changed the file, so a kept edit isn't announced on every update
                if (!baseFiles.TryGetValue(f.Key, out var b) || b != f.Sha256) kept.Add(new KeptFile(d.Path, false));
            }
        }
        foreach (var (key, _) in baseFiles)
        {
            if (upstream.ByKey.ContainsKey(key) || !disk.TryGetValue(key, out var d)) continue;
            if (!Known(key, d.Sha)) { kept.Add(new KeptFile(d.Path, true)); modified.Add(d.Path); }
            else if (!referenced.Contains(key)) deletes.Add(new FileDelete(d.Path, d.Sha));
        }

        var touchedFolders = writes.Select(w => Folder(w.Path)).Concat(deletes.Select(x => Folder(x.Path))).ToHashSet(StringComparer.Ordinal);
        var warnings = new List<PictureWarning>();
        var changed = kept.Select(k => k.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var path in modified)
        {
            string file = path.Replace('\\', '/').Split('/')[^1];
            bool near = changed.Contains(path) || touchedFolders.Contains(Folder(path));
            if (!near) continue;
            if (PictureFiles.TryGetValue(file, out var panel)) warnings.Add(new PictureWarning(panel, path));
            else if (IsTexture(file)) warnings.Add(new PictureWarning(file, path));
        }
        return new UpdatePlan(writes, deletes, kept, warnings) { Repaired = repaired, Modified = changedFiles };
    }

    private static string Folder(string path)
    {
        var p = ModPaths.Norm(path);
        int i = p.LastIndexOf('/');
        return i < 0 ? "" : p[..i];
    }

    private static bool IsTexture(string file) =>
        file.EndsWith(".atex", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase);
}
