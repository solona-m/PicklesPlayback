using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;

namespace PicklesPlayback.Playback;

/// <summary>A dance picked from a mod whose groups aren't read yet: set once a scan has covered the mod.</summary>
/// <param name="AddToCurrent">A Multi group's dance clicked on: added to what each song has on, as its checkbox would once read.</param>
internal sealed record PendingPick(IReadOnlyList<Guid> EntryIds, CueChange Change, bool Replace, bool AddToCurrent = false);

/// <summary>
/// The decisions behind dances picked from the Dances &amp; VFX panel (docs/design/installed-dances.md): picks waiting for
/// their mod's read, queue entries waiting to adopt their mods after a Load or Append, which panel-added mods nothing
/// holds any more, what a picked dance replaces, the recently-used list, and the reads of mods dropped this session.
/// No IPC, no IO and no queue changes: the controller applies what it returns.
/// </summary>
internal sealed class PanelDances
{
    public const int MaxPending = 8;
    public const int MemoSize = 32;

    // ------------------------------------------------------------------ pending picks

    private readonly List<PendingPick> pending = new();

    public IReadOnlyList<PendingPick> Pending => pending;

    public IEnumerable<string> PendingMods => pending.Select(p => p.Change.Mod);

    /// <summary>Holds a pick; past <see cref="MaxPending"/> the oldest is dropped and returned.</summary>
    public PendingPick? Add(PendingPick pick)
    {
        pending.Add(pick);
        if (pending.Count <= MaxPending) return null;
        var dropped = pending[0];
        pending.RemoveAt(0);
        return dropped;
    }

    /// <summary>A later change to these songs' dances: they leave every pending pick; a pick left with none is dropped. True when any changed.</summary>
    public bool Supersede(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        bool changed = false;
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var p = pending[i];
            if (!p.EntryIds.Any(set.Contains)) continue;
            changed = true;
            var left = p.EntryIds.Where(id => !set.Contains(id)).ToList();
            if (left.Count == 0) pending.RemoveAt(i);
            else pending[i] = p with { EntryIds = left };
        }
        return changed;
    }

    public void ClearPending() => pending.Clear();

    /// <summary>Removes and returns the picks whose mod the finished scan covered, oldest first.</summary>
    public IReadOnlyList<PendingPick> TakeCovered(Func<string, bool> covered)
    {
        var taken = pending.Where(p => covered(p.Change.Mod)).ToList();
        pending.RemoveAll(taken.Contains);
        return taken;
    }

    // ------------------------------------------------------------------ Load / Append adoption

    private readonly HashSet<Guid> adoption = new();

    public bool HasAdoption => adoption.Count > 0;

    /// <summary>Entries a Load or Append added: their dances' mods are adopted once the index is ready.</summary>
    public void MarkForAdoption(IEnumerable<Guid> ids) => adoption.UnionWith(ids);

    /// <summary>
    /// The mods to add for the marked entries: those their changes name on a group the index lists as a dance group,
    /// with no mod entry yet, in queue order, up to the panel-added cap; the rest are counted as left out. Null (and
    /// the marks kept) while the index isn't ready; otherwise the marks are cleared.
    /// </summary>
    public (IReadOnlyList<string> Adopt, int LeftOut)? TakeAdoption(IEnumerable<(Guid Id, Cue Cue)> queue, DanceIndex index, bool indexReady,
                                                                    Func<string, bool> hasModData, int autoCount)
    {
        if (!indexReady) return null;
        var wanted = new List<string>();
        foreach (var (id, cue) in queue)
        {
            if (!adoption.Contains(id)) continue;
            foreach (var c in cue.Changes)
                if (index.IsDanceGroup(c.Mod, c.Group) && !hasModData(c.Mod) && !wanted.Contains(c.Mod, StringComparer.Ordinal)) wanted.Add(c.Mod);
        }
        adoption.Clear();
        int room = Math.Max(0, Configuration.MaxAutoCueMods - autoCount);
        return (wanted.Take(room).ToList(), Math.Max(0, wanted.Count - room));
    }

    public void ClearAdoption() => adoption.Clear();

    // ------------------------------------------------------------------ pruning and demotion

    /// <summary>
    /// The panel-added mods nothing holds: no current-queue change names them, no pending pick waits for them, and
    /// Cue-cumber hasn't written them, or used a dance of theirs, since the last restore (<paramref name="usedMods"/>).
    /// Hand-ticked mods are never in it. Empty when there is nothing to do.
    /// </summary>
    public IReadOnlyList<string> Removals(IEnumerable<CueModData> mods, IEnumerable<Cue> queueCues, IEnumerable<string> usedMods)
    {
        var autos = mods.Where(m => m.AutoTicked).Select(m => m.ModDirectory).ToList();
        if (autos.Count == 0) return Array.Empty<string>();
        var held = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cue in queueCues)
            foreach (var c in cue.Changes) held.Add(c.Mod);
        held.UnionWith(usedMods);
        held.UnionWith(PendingMods);
        return autos.Where(d => !held.Contains(d)).ToList();
    }

    /// <summary>A mod un-ticked in Settings stays (as panel-added) while a queued song or a pending pick uses one of its dances.</summary>
    public bool ShouldDemote(string mod, IEnumerable<Cue> queueCues, DanceIndex index) =>
        PendingMods.Contains(mod, StringComparer.Ordinal)
        || queueCues.Any(cue => cue.Changes.Any(c => c.Mod == mod && index.IsDanceGroup(c.Mod, c.Group)));

    /// <summary>
    /// Whether a cue change is a dance, the one rule for the queue's lines, their ✕, the panel's tabs and "No change": its
    /// group's role in the catalog, or, for a mod not in the catalog, whether the installed dances list the group.
    /// </summary>
    public static bool IsDance(CueChange c, CueModCatalog catalog, IReadOnlyList<IndexedMod>? installed) =>
        catalog.Find(c.Mod, c.Group) is { } g
            ? g.Role == CueRole.Dance
            : catalog.Mod(c.Mod) == null && installed?.Any(m => m.Directory == c.Mod && m.Groups.Any(x => x.Name == c.Group)) == true;

    // ------------------------------------------------------------------ what a picked dance replaces

    /// <summary>
    /// Which of a song's other changes a dance picked from a Single group replaces: a Single dance group's change whose
    /// dance files overlap the new one's (both read); with no files known on either side it stays and the switch's
    /// conflict check decides. One that replaces another dance emote goes too: only one emote is danced. A change on a mod that isn't read (only in the index) goes when the index lists its group
    /// as a Single dance group. Multi dance groups (idle, poses), VFX and unknown groups always stay.
    /// </summary>
    public static Func<CueChange, bool> Displaces(CueChange picked, CueModCatalog catalog, DanceIndex index,
                                                    Func<IEnumerable<string>, bool>? isDanceEmote = null)
    {
        var newPaths = new HashSet<string>(catalog.Find(picked.Mod, picked.Group)?.DancePathsOf(picked.Options) ?? Array.Empty<string>(),
                                           StringComparer.OrdinalIgnoreCase);
        bool danced = isDanceEmote?.Invoke(newPaths) == true;
        return c =>
        {
            if (c.Key == picked.Key) return false;
            if (catalog.Mod(c.Mod) is { } mod)
            {
                var g = mod.Group(c.Group);
                if (g == null || g.Role != CueRole.Dance || g.Type != GroupType.Single || newPaths.Count == 0) return false;
                var paths = g.DancePathsOf(c.Options).ToList();
                return paths.Any(newPaths.Contains) || (danced && isDanceEmote!(paths));
            }
            return index.IsSingleDanceGroup(c.Mod, c.Group);
        };
    }

    // ------------------------------------------------------------------ recently used

    /// <summary>Moves (or adds) the dance to the front, capped at <see cref="Configuration.MaxRecentDances"/>. False when nothing changed.</summary>
    public static bool PushRecent(List<RecentDanceData> list, DanceKey key)
    {
        int at = list.FindIndex(r => r.ModDirectory == key.Mod && r.GroupName == key.Group && r.OptionName == key.Option);
        if (at == 0) return false;
        if (at > 0) list.RemoveAt(at);
        list.Insert(0, new RecentDanceData { ModDirectory = key.Mod, GroupName = key.Group, OptionName = key.Option });
        if (list.Count > Configuration.MaxRecentDances) list.RemoveRange(Configuration.MaxRecentDances, list.Count - Configuration.MaxRecentDances);
        return true;
    }

    // ------------------------------------------------------------------ reads of dropped mods

    private readonly List<ModReadResult> memo = new();

    /// <summary>Keeps a dropped mod's read for a re-pick (the last <see cref="MemoSize"/>).</summary>
    public void Remember(ModReadResult read)
    {
        memo.RemoveAll(m => m.ModDirectory == read.ModDirectory);
        memo.Add(read);
        if (memo.Count > MemoSize) memo.RemoveAt(0);
    }

    public ModReadResult? Recall(string dir) => memo.LastOrDefault(m => m.ModDirectory == dir);

    public void Forget(string dir) => memo.RemoveAll(m => m.ModDirectory == dir);

    public void ForgetAll() => memo.Clear();

    public int MemoCount => memo.Count;
}
