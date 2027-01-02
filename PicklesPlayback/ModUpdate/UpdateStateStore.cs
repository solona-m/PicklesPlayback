using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PicklesPlayback.ModUpdate;

/// <summary>What the player has installed: the release, its folder and its files' sha256 (by path key).</summary>
public sealed record InstalledState(string Folder, int Seq, string Version, Dictionary<string, string> Files);

/// <summary>
/// The updater's own files under the plugin config folder (never in the mod or the Penumbra root): installed.json and
/// base-meta.json per mod Identifier, and the cached release manifests, which are immutable.
/// </summary>
public sealed class UpdateStateStore(string directory)
{
    public string Directory { get; } = directory;

    private string ModDir(string identifier) => Path.Combine(Directory, identifier.ToLowerInvariant());

    public InstalledState? Installed(string identifier)
    {
        var p = Path.Combine(ModDir(identifier), "installed.json");
        if (!File.Exists(p)) return null;
        try
        {
            var s = JsonSerializer.Deserialize<InstalledState>(File.ReadAllBytes(p));
            return s is { Seq: > 0, Files: not null, Folder: not null } ? s : null;
        }
        catch (JsonException) { return null; }
    }

    public byte[]? BaseMeta(string identifier)
    {
        var p = Path.Combine(ModDir(identifier), "base-meta.json");
        return File.Exists(p) ? File.ReadAllBytes(p) : null;
    }

    /// <summary>Records a finished update: base meta first, installed.json last.</summary>
    public void Save(string identifier, InstalledState state, byte[] baseMeta)
    {
        var dir = ModDir(identifier);
        System.IO.Directory.CreateDirectory(dir);
        WriteAtomic(Path.Combine(dir, "base-meta.json"), baseMeta);
        WriteAtomic(Path.Combine(dir, "installed.json"), JsonSerializer.SerializeToUtf8Bytes(state));
    }

    /// <summary>A cached manifest whose bytes hash to <paramref name="sha"/>; a stale one is deleted.</summary>
    public byte[]? CachedManifest(string identifier, int seq, string sha)
    {
        var p = ManifestPath(identifier, seq);
        if (!File.Exists(p)) return null;
        var data = File.ReadAllBytes(p);
        if (UpdateFormats.Sha256(data) == sha) return data;
        File.Delete(p);
        return null;
    }

    public void CacheManifest(string identifier, int seq, byte[] data)
    {
        var p = ManifestPath(identifier, seq);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        WriteAtomic(p, data);
    }

    private string ManifestPath(string identifier, int seq) => Path.Combine(Directory, "manifests", identifier.ToLowerInvariant(), $"{seq}.json");

    /// <param name="flush">On disk before the move: a power cut leaves the old file or the new one, never an empty one.</param>
    public static void WriteAtomic(string path, byte[] data, bool flush = false)
    {
        string tmp = path + ".tmp";
        if (flush) WriteFlushed(tmp, data);
        else File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Returns once the content is on the disk itself, not only in Windows' cache.</summary>
    public static void WriteFlushed(string path, byte[] data)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(data);
        fs.Flush(flushToDisk: true);
    }
}
