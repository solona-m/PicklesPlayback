using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Library;

/// <param name="SongMods">Mods that contain at least one song (with "only", every requested mod that was found).</param>
/// <param name="NotFound">Requested mod folders that Penumbra or the disk no longer has.</param>
/// <param name="CueCandidates">Every mod read that has a dance or VFX group (song mods included).</param>
internal sealed record ScanResult(IReadOnlyList<ModReadResult> SongMods, IReadOnlyList<string> NotFound, int Scanned,
                                  IReadOnlyList<string> Problems, bool FullScan, IReadOnlyList<ModReadResult>? CueCandidates = null)
{
    public IReadOnlyList<ModReadResult> Cues => CueCandidates ?? Array.Empty<ModReadResult>();
}

/// <summary>Reads mods off the framework thread. A full scan (only == null) looks at every installed mod to find song mods.</summary>
internal static class SongModScanner
{
    public const int AutoPickLimit = 2;

    public static Task<ScanResult> ScanAsync(string modRoot, IReadOnlyDictionary<string, string> modList,
                                             IReadOnlyCollection<string>? only, CancellationToken ct) =>
        Task.Run(() => Scan(modRoot, modList, only, ct), ct);

    public static ScanResult Scan(string modRoot, IReadOnlyDictionary<string, string> modList, IReadOnlyCollection<string>? only,
                                  CancellationToken ct)
    {
        var found = new List<ModReadResult>();
        var cues = new List<ModReadResult>();
        var notFound = new List<string>();
        var problems = new List<string>();
        int scanned = 0;
        IEnumerable<string> dirs = only ?? (IEnumerable<string>)modList.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (!modList.ContainsKey(dir)) { notFound.Add(dir); continue; }
            var r = ModReader.Read(modRoot, dir, ct);
            scanned++;
            if (!r.Found) { notFound.Add(dir); continue; }
            foreach (var p in r.Problems) problems.Add($"{dir}: {p}");
            if (only != null || r.HasSongs) found.Add(r);
            if (r.HasCueGroups) cues.Add(r);
        }
        return new ScanResult(found, notFound, scanned, problems, only == null, cues);
    }

    /// <summary>First run: tick the found song mods only when there are at most two; otherwise tick none and ask.</summary>
    public static IReadOnlyList<string> AutoPick(ScanResult full) =>
        full.SongMods.Count is > 0 and <= AutoPickLimit ? full.SongMods.Select(m => m.ModDirectory).ToList() : Array.Empty<string>();
}
