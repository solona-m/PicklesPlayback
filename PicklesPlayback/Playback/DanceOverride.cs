using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;

namespace PicklesPlayback.Playback;

/// <summary>A game path a cued dance would lose. <paramref name="Source"/>: its own file inside <paramref name="Mod"/>'s folder
/// (untrusted), or null when only a hidden route brings one. <paramref name="Rivals"/>: the groups that would win it.</summary>
internal sealed record DanceLoss(string Path, string Mod, string? Source, IReadOnlyList<(string Mod, string Group)> Rivals);

/// <summary>
/// Which files of the cued dances another mod would beat (docs/design/dances-and-vfx.md, "Which dance wins"). A dance
/// group with no Off can't be turned off for a cued dance, so Penumbra's priorities would decide between them. Pure.
/// </summary>
internal static class DanceOverride
{
    /// <param name="cued">The cued dances in force, newest first. Each path belongs to the newest Single one that has it.</param>
    /// <param name="priority">A mod's priority in the character's collection.</param>
    public static IReadOnlyList<DanceLoss> Losses(IReadOnlyList<CueChange> cued, CueModCatalog catalog, CueValues live, Func<string, int> priority)
    {
        // What each always-on group maps now: its selected option only.
        var rivals = catalog.DanceGroups
            .Where(g => g.OffValue == null && live.IsEnabled(g.Mod))
            .Select(g => (Key: (g.Mod, g.Name), Priority: priority(g.Mod),
                          Paths: g.DancePathsOf(live.Get(g.Mod, g.Name) ?? g.DefaultOptions).ToHashSet(StringComparer.OrdinalIgnoreCase)))
            .Where(r => r.Paths.Count > 0).ToList();
        var losses = new List<DanceLoss>();
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cued)
        {
            if (catalog.Find(c.Mod, c.Group) is not { Role: CueRole.Dance, Type: GroupType.Single } g) continue;
            int own = priority(c.Mod);
            var files = c.Options.Select(o => g.Option(o)?.DanceFiles).FirstOrDefault(f => f != null);
            foreach (var path in g.DancePathsOf(c.Options))
            {
                if (!owned.Add(path)) continue;   // a newer dance's, whether or not that one needs help
                var over = rivals.Where(r => r.Key != c.Key && r.Priority >= own && r.Paths.Contains(path)).Select(r => r.Key).ToList();
                if (over.Count > 0) losses.Add(new DanceLoss(path, c.Mod, files?.GetValueOrDefault(path), over));
            }
        }
        return losses;
    }
}
