using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Library;

internal enum MainModOrigin { Registry, MostSongs }

/// <summary>The one song mod whose changes are followed.</summary>
internal sealed record FollowedMod(string Directory, string Name, MainModOrigin Origin);

internal sealed record MainModResolution(FollowedMod? Followed, string? EditorNote);

/// <summary>Picks the main DJ mod: the editor's mod when it's installed and in use, else the song mod with the most songs.</summary>
internal static class MainModResolver
{
    public static MainModResolution Resolve(string? registryName, IReadOnlyDictionary<string, string>? modList,
                                            IReadOnlyList<string> songMods, Func<string, int> songCount)
    {
        string? note = null;
        if (!string.IsNullOrWhiteSpace(registryName))
        {
            string? dir = Installed(registryName, modList);
            if (dir == null) note = string.Format(Strings.Penumbra.EditorNotInstalledFmt, registryName);
            else if (!songMods.Contains(dir, StringComparer.Ordinal)) note = string.Format(Strings.Penumbra.EditorNotSongModFmt, registryName);
            else return new(new FollowedMod(dir, NameOf(dir, modList), MainModOrigin.Registry), null);
        }

        string? best = null;
        int bestCount = 0;
        foreach (var dir in songMods)
        {
            int n = songCount(dir);
            if (n > bestCount) { best = dir; bestCount = n; }
        }
        return new(best == null ? null : new FollowedMod(best, NameOf(best, modList), MainModOrigin.MostSongs), note);
    }

    /// <summary>The editor's mod as the default song-mod choice, when it's installed and has songs.</summary>
    public static string? DefaultFromRegistry(string? registryName, IReadOnlyDictionary<string, string>? modList,
                                              IEnumerable<string> modsWithSongs)
    {
        if (string.IsNullOrWhiteSpace(registryName)) return null;
        string? dir = Installed(registryName, modList);
        return dir != null && modsWithSongs.Contains(dir, StringComparer.Ordinal) ? dir : null;
    }

    private static string? Installed(string name, IReadOnlyDictionary<string, string>? modList) =>
        modList?.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    private static string NameOf(string dir, IReadOnlyDictionary<string, string>? modList) =>
        modList != null && modList.TryGetValue(dir, out var n) && !string.IsNullOrWhiteSpace(n) ? n : dir;
}
