using System;
using System.Collections.Generic;
using System.IO;

namespace PicklesPlayback.Library;

/// <summary>
/// A song's source .scd inside its mod folder, under the rules seeking uses: a Files value is untrusted, so it must stay
/// strictly inside the mod folder (which must sit inside the mod root), with no junction or symlink on the way, and the
/// file is capped in size. <see cref="PickSource"/> is the waveform contract's "Which file" rule (docs/design/waveform.md).
/// </summary>
internal static class SongSource
{
    public const long MaxBytes = 64L * 1024 * 1024;

    /// <summary>The game path whose file is the song's, when the option maps it.</summary>
    public const string PreferredGamePath = "sound/bpmloop.scd";

    /// <summary>
    /// The song's file among its .scd game paths (lower-cased keys): the source of <see cref="PreferredGamePath"/> when
    /// mapped, otherwise the source of the ordinally first key. Null when there are none.
    /// </summary>
    public static string? PickSource(IReadOnlyDictionary<string, string>? songFiles)
    {
        if (songFiles == null) return null;
        string? firstKey = null, first = null;
        foreach (var (key, source) in songFiles)
        {
            if (string.Equals(key, PreferredGamePath, StringComparison.Ordinal)) return source;
            if (firstKey == null || string.CompareOrdinal(key, firstKey) < 0) (firstKey, first) = (key, source);
        }
        return first;
    }

    /// <summary>The mod folder inside the root, then the source inside the mod folder.</summary>
    public static bool TryResolve(string modRoot, string modDirectory, string source, out string full)
    {
        full = "";
        return ModReader.TryResolve(modRoot, modDirectory, out string modPath) && TryResolveIn(modPath, source, out full);
    }

    // A Files value is relative to the mod folder; anything rooted, with a drive or a UNC prefix, or climbing out is refused.
    internal static bool TryResolveIn(string modPath, string source, out string full)
    {
        full = "";
        string s = source.Replace('/', '\\');
        if (s.Length == 0 || s.StartsWith('\\') || s.Contains(':') || Path.IsPathRooted(s)) return false;
        return ModReader.TryResolve(modPath, s, out full) && !ThroughLink(modPath, full);
    }

    // A junction or symlink inside the mod folder could point anywhere: the source and every folder up to the mod
    // folder must be plain. A component that can't be checked counts as a link.
    private static bool ThroughLink(string modPath, string full)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modPath));
        for (string? p = full; p != null && p.Length > root.Length; p = Path.GetDirectoryName(p))
        {
            try
            {
                if (!File.Exists(p) && !Directory.Exists(p)) continue;
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return true;
            }
        }
        return false;
    }
}
