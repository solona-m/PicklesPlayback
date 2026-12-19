using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// sha256 of every file in a mod folder (meta.json and staged .cu-new / .cu-old files left out). A size + write-time
/// cache keeps the background check cheap; apply-time checks pass noCache so a same-size copy can't hide a change.
/// </summary>
public sealed class Fingerprinter
{
    private readonly Dictionary<string, (long Size, DateTime Mtime, string Sha)> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();

    /// <summary>Path key → (path relative to the folder, sha256).</summary>
    public Dictionary<string, (string Path, string Sha)> Scan(string modFolder, CancellationToken ct)
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var root = Path.GetFullPath(modFolder);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(root, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (ModPaths.IsStaged(rel) || string.Equals(rel, "meta.json", StringComparison.OrdinalIgnoreCase)) continue;
            var key = ModPaths.Norm(rel);
            if (result.ContainsKey(key)) continue;
            if (Hash(file, noCache: false) is { } sha) result[key] = (rel, sha);
        }
        return result;
    }

    /// <summary>sha256 of one file, or null when it doesn't exist.</summary>
    public string? Hash(string file, bool noCache)
    {
        var info = new FileInfo(file);
        if (!info.Exists) return null;
        lock (gate)
            if (!noCache && cache.TryGetValue(file, out var c) && c.Size == info.Length && c.Mtime == info.LastWriteTimeUtc) return c.Sha;
        string sha = HashFile(file);
        lock (gate) cache[file] = (info.Length, info.LastWriteTimeUtc, sha);
        return sha;
    }

    public static string HashFile(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }
}
