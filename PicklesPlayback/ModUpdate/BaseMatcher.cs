using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// For a copy with no update history (installed from a full pack): the published release its files match best. Releases
/// with the copy's own Version go first; ties go to the newer release; no matching file at all means none.
/// </summary>
public static class BaseMatcher
{
    public static Manifest? Pick(IReadOnlyDictionary<string, (string Path, string Sha)> disk, string? localVersion, IEnumerable<Manifest> candidates)
    {
        var scored = candidates.Select(m => (Manifest: m, Score: m.Files.Count(f => disk.TryGetValue(f.Key, out var d) && d.Sha == f.Sha256)))
                               .Where(x => x.Score > 0)
                               .ToList();
        if (scored.Count == 0) return null;
        var sameVersion = scored.Where(x => string.Equals(x.Manifest.Version, localVersion, StringComparison.Ordinal)).ToList();
        var pool = sameVersion.Count > 0 ? sameVersion : scored;
        return pool.OrderByDescending(x => x.Score).ThenByDescending(x => x.Manifest.Seq).First().Manifest;
    }
}
