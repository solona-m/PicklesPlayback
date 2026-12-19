using System;
using System.IO;
using System.Text.RegularExpressions;

namespace PicklesPlayback.ModUpdate;

/// <summary>Relative paths inside a mod folder: validation, the comparison key, and resolving without leaving the folder.</summary>
public static partial class ModPaths
{
    public const string NewSuffix = ".cu-new";
    public const string OldSuffix = ".cu-old";

    [GeneratedRegex(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"~[0-9]")]
    private static partial Regex ShortName();

    /// <summary>The comparison key: forward slashes, lower case (Penumbra matches paths case-insensitively).</summary>
    public static string Norm(string path) => path.Replace('\\', '/').ToLowerInvariant();

    public static bool IsStaged(string path) =>
        path.EndsWith(NewSuffix, StringComparison.OrdinalIgnoreCase) || path.EndsWith(OldSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for a relative path that stays inside its root: no rooted or drive path, no "..", ":", device names,
    /// trailing dot or space, 8.3 short-name segments, staged suffixes, and (when <paramref name="upstream"/>) no
    /// Playlist Editor "ppe-" first segment.
    /// </summary>
    public static bool SafeRelative(string? path, bool upstream = false)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 400) return false;
        var p = path.Replace('\\', '/');
        if (p.StartsWith('/') || p.Contains(':') || p.Contains('\0') || IsStaged(p)) return false;
        var segments = p.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            var s = segments[i];
            if (s.Length == 0 || s == "." || s == ".." || s.EndsWith('.') || s.EndsWith(' ') || s.StartsWith(' ')) return false;
            if (DeviceName().IsMatch(s) || ShortName().IsMatch(s)) return false;
            if (s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            if (upstream && i == 0 && s.StartsWith("ppe-", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>
    /// The full path of <paramref name="relative"/> under <paramref name="modRoot"/>. Throws UnsafePath when the path is
    /// unsafe, ends outside the root, or any existing component below the root is a reparse point (junction or symlink).
    /// </summary>
    public static string ResolveInside(string modRoot, string relative)
    {
        if (!SafeRelative(relative)) throw new UpdateException(UpdateProblem.UnsafePath);
        string root = Path.GetFullPath(modRoot).TrimEnd('\\', '/');
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', '\\')));
        if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new UpdateException(UpdateProblem.UnsafePath);
        string current = root;
        foreach (var segment in full[(root.Length + 1)..].Split('\\'))
        {
            current = Path.Combine(current, segment);
            if (IsReparse(current)) throw new UpdateException(UpdateProblem.UnsafePath);
        }
        return full;
    }

    private static bool IsReparse(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
