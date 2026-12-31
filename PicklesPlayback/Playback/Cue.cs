using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Playback;

/// <summary>
/// One change a song makes: a group of a dance &amp; VFX mod set to these options. A Single group holds exactly one
/// option (its Off option for Off); a Multi group holds 0..n, and none means Off.
/// </summary>
internal sealed record CueChange(string Mod, string Group, IReadOnlyList<string> Options)
{
    public (string Mod, string Group) Key => (Mod, Group);

    public bool SameAs(CueChange other) =>
        Mod == other.Mod && Group == other.Group && CueValues.SameOptions(Options, other.Options);

    public CueItemData ToData() => new() { ModDirectory = Mod, GroupName = Group, Options = Options.ToList() };

    public static CueChange From(CueItemData d) => new(d.ModDirectory, d.GroupName, d.Options.ToList());
}

/// <summary>
/// A song's cue: the groups it changes, at most one change per group, in the order they were set. Immutable. A group
/// the cue doesn't list is No change: it keeps what earlier songs set.
/// </summary>
internal sealed class Cue
{
    public static readonly Cue Empty = new(Array.Empty<CueChange>());

    public IReadOnlyList<CueChange> Changes { get; }

    public Cue(IEnumerable<CueChange> changes)
    {
        var list = new List<CueChange>();
        foreach (var c in changes)
        {
            int at = list.FindIndex(x => x.Key == c.Key);
            if (at >= 0) list[at] = c;   // the later change to a group wins
            else list.Add(c);
        }
        Changes = list;
    }

    public bool IsEmpty => Changes.Count == 0;

    public CueChange? Get(string mod, string group)
    {
        foreach (var c in Changes)
            if (c.Mod == mod && c.Group == group) return c;
        return null;
    }

    public Cue With(CueChange change) => new(Changes.Append(change));

    public Cue Without(string mod, string group) => new(Changes.Where(c => c.Mod != mod || c.Group != group));

    /// <summary>
    /// Drops every change on a group that has this role now (unknown groups are kept, except that for Dance a group the
    /// installed dances list counts as a dance: <see cref="PanelDances.IsDance"/>).
    /// </summary>
    public Cue WithoutRole(CueRole role, CueModCatalog catalog, IReadOnlyList<IndexedMod>? installed = null) =>
        new(Changes.Where(c => role == CueRole.Dance ? !PanelDances.IsDance(c, catalog, installed) : catalog.Find(c.Mod, c.Group)?.Role != role));

    public bool SameAs(Cue other) =>
        Changes.Count == other.Changes.Count && Changes.All(c => other.Get(c.Mod, c.Group) is { } o && o.SameAs(c));

    public List<CueItemData>? ToData() => IsEmpty ? null : Changes.Select(c => c.ToData()).ToList();

    public static Cue From(IEnumerable<CueItemData>? items) =>
        items == null ? Empty : new(items.Where(i => i != null && i.IsValid).Select(CueChange.From));
}

/// <summary>An edit to the cues of one or more queue entries.</summary>
internal abstract record CueEdit
{
    public sealed record Set(CueChange Change) : CueEdit;
    public sealed record Clear(string Mod, string Group) : CueEdit;
    public sealed record ClearRole(CueRole Role, IReadOnlyList<IndexedMod>? Installed = null) : CueEdit;
    public sealed record ClearAll : CueEdit;
    public sealed record Replace(Cue Cue) : CueEdit;
    /// <summary>A dance picked from the panel: the changes it displaces go, then it is set (one edit).</summary>
    public sealed record SetDance(CueChange Change, Func<CueChange, bool> Displaces) : CueEdit;

    public Cue ApplyTo(Cue cue, CueModCatalog catalog) => this switch
    {
        Set s => cue.With(s.Change),
        Clear c => cue.Without(c.Mod, c.Group),
        ClearRole r => cue.WithoutRole(r.Role, catalog, r.Installed),
        Replace p => p.Cue,
        SetDance d => new Cue(cue.Changes.Where(c => c.Key == d.Change.Key || !d.Displaces(c)).Append(d.Change)),
        _ => Cue.Empty,
    };
}

/// <summary>
/// Concrete values: (mod, group) → the options selected, and each mod's enabled state. A group a setting doesn't name,
/// and every group of a mod with no setting, is its default (what Penumbra uses).
/// </summary>
internal sealed class CueValues
{
    public static readonly CueValues Empty = new(new Dictionary<(string, string), IReadOnlyList<string>>(), new Dictionary<string, bool>(StringComparer.Ordinal));

    public IReadOnlyDictionary<(string Mod, string Group), IReadOnlyList<string>> Values { get; }
    public IReadOnlyDictionary<string, bool> Enabled { get; }

    public CueValues(IReadOnlyDictionary<(string, string), IReadOnlyList<string>> values, IReadOnlyDictionary<string, bool> enabled)
    {
        Values = values;
        Enabled = enabled;
    }

    public IReadOnlyList<string>? Get(string mod, string group) => Values.TryGetValue((mod, group), out var v) ? v : null;

    public bool IsEnabled(string mod) => Enabled.TryGetValue(mod, out bool e) && e;

    public bool Has(string mod) => Enabled.ContainsKey(mod);

    /// <summary>
    /// One mod's values from a settings read: a null read (no settings in the collection, so disabled) or an absent
    /// group gives the group's defaults. Only the catalog's groups are kept.
    /// </summary>
    public static (Dictionary<(string, string), IReadOnlyList<string>> Values, bool Enabled) Resolve(ModState? read, CueMod mod)
    {
        var values = new Dictionary<(string, string), IReadOnlyList<string>>();
        foreach (var g in mod.Groups)
        {
            IReadOnlyList<string>? sel = null;
            if (read != null)
                foreach (var kv in read.Selected)
                    if (string.Equals(kv.Key, g.Name, StringComparison.OrdinalIgnoreCase)) { sel = kv.Value; break; }
            values[(mod.Directory, g.Name)] = sel ?? g.DefaultOptions;
        }
        return (values, read?.Enabled ?? false);
    }

    /// <summary>Several mods' values merged (later mods win on a repeated key).</summary>
    public static CueValues Of(IEnumerable<(Dictionary<(string, string), IReadOnlyList<string>> Values, bool Enabled, string Mod)> mods)
    {
        var values = new Dictionary<(string, string), IReadOnlyList<string>>();
        var enabled = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var m in mods)
        {
            foreach (var kv in m.Values) values[kv.Key] = kv.Value;
            enabled[m.Mod] = m.Enabled;
        }
        return new CueValues(values, enabled);
    }

    /// <summary>Option lists compared as sets (Multi groups have no order that matters).</summary>
    public static bool SameOptions(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Count == b.Count && a.All(x => b.Contains(x, StringComparer.Ordinal)) && b.All(x => a.Contains(x, StringComparer.Ordinal));
}

/// <summary>What the fold found at an index.</summary>
/// <param name="Values">The concrete value of every Dance and VFX group of the ticked mods.</param>
/// <param name="Enabled">Each ticked mod's enabled state.</param>
/// <param name="SetAt">The queue index that last set a group (a cue or a conflict); absent = as it was at Play.</param>
/// <param name="EnabledFrom">The index from which the fold turned a mod on.</param>
/// <param name="NoOff">Groups a picked dance overlaps that have no Off to turn them off, with the index.</param>
/// <param name="ConflictOff">Groups a picked dance turned off, with the index.</param>
/// <param name="Domain">The groups Cue-cumber manages this set: touched, mentioned by any queued cue, or turned off.</param>
internal sealed record CueFoldResult(
    IReadOnlyDictionary<(string Mod, string Group), IReadOnlyList<string>> Values,
    IReadOnlyDictionary<string, bool> Enabled,
    IReadOnlyDictionary<(string Mod, string Group), int> SetAt,
    IReadOnlyDictionary<string, int> EnabledFrom,
    IReadOnlyList<((string Mod, string Group) Group, int Index)> NoOff,
    IReadOnlyDictionary<(string Mod, string Group), int> ConflictOff,
    IReadOnlySet<(string Mod, string Group)> Domain)
{
    /// <summary>Groups a cue set as a companion of another change (a jar turned on for its show): the index and the group that needed it.</summary>
    public IReadOnlyDictionary<(string Mod, string Group), (int Index, string NeededBy)> CompanionOf { get; init; } =
        new Dictionary<(string Mod, string Group), (int Index, string NeededBy)>();

    /// <summary>Companions that couldn't be set, or that two changes in one cue disagreed on.</summary>
    public IReadOnlyList<CompanionIssue> CompanionProblems { get; init; } = Array.Empty<CompanionIssue>();

    /// <summary>The Dance groups a cue set to a dance that is still on, oldest first (setting one again makes it the newest).</summary>
    public IReadOnlyList<(string Mod, string Group)> CuedDances { get; init; } = Array.Empty<(string, string)>();

    public IReadOnlyList<string>? Get(string mod, string group) => Values.TryGetValue((mod, group), out var v) ? v : null;

    public bool IsEnabled(string mod) => Enabled.TryGetValue(mod, out bool e) && e;

    public int? SetAtOf(string mod, string group) => SetAt.TryGetValue((mod, group), out int i) ? i : null;

    /// <summary>The value at a group when its mod is on; nothing when the mod is off (what the game shows).</summary>
    public IReadOnlyList<string> Effective(string mod, string group) =>
        IsEnabled(mod) ? Get(mod, group) ?? Array.Empty<string>() : Array.Empty<string>();
}

/// <summary>Why a change in a cue can't apply.</summary>
internal enum CueProblem { None, ModMissing, GroupGone, LeftAlone, OptionGone, ModOff }

/// <summary>Why a companion wasn't set as asked: its group is Leave alone, the group or option is gone, or two changes in one cue
/// need different choices in it (the later wins).</summary>
internal enum CompanionProblem { LeftAlone, Gone, Conflict }

/// <summary>A companion problem at queue index <paramref name="Index"/>: <paramref name="NeededBy"/> needs <paramref name="Companion"/>.
/// For a Conflict, <paramref name="Other"/> is the earlier group whose choice lost.</summary>
internal sealed record CompanionIssue(int Index, CueChange NeededBy, OptionCompanion Companion, CompanionProblem Problem, string? Other = null);

/// <summary>
/// The carry-forward model: what is on at song N is what was on at Play (the initial values), then each earlier cue
/// in queue order, with dance conflicts turned off. Pure: the engine and the panel use the same function.
/// </summary>
internal static class CueFolding
{
    /// <summary>The problem with one change, or None. <paramref name="state"/>: the values now (for "its mod is off").</summary>
    public static CueProblem Validate(CueChange c, CueModCatalog catalog, CueValues? state = null)
    {
        var mod = catalog.Mod(c.Mod);
        if (mod == null) return CueProblem.ModMissing;
        var g = mod.Group(c.Group);
        if (g == null) return CueProblem.GroupGone;
        if (g.Role == CueRole.LeaveAlone) return CueProblem.LeftAlone;
        if (g.Type == GroupType.Single && c.Options.Count != 1) return CueProblem.OptionGone;
        if (c.Options.Any(o => g.Option(o) == null)) return CueProblem.OptionGone;
        if (mod.IsSongMod && state != null && state.Has(c.Mod) && !state.IsEnabled(c.Mod)) return CueProblem.ModOff;
        return CueProblem.None;
    }

    /// <summary>A companion's problem in this catalog, or null when it can be set.</summary>
    public static CompanionProblem? CheckCompanion(string mod, OptionCompanion c, CueModCatalog catalog)
    {
        var g = catalog.Find(mod, c.Group);
        if (g == null || g.Option(c.Option) == null) return CompanionProblem.Gone;
        if (g.Role == CueRole.LeaveAlone) return CompanionProblem.LeftAlone;
        return null;
    }

    /// <summary>The words for a companion problem.</summary>
    public static string Describe(CompanionProblem p) => p switch
    {
        CompanionProblem.LeftAlone => Strings.Cue.ProblemLeftAlone,
        CompanionProblem.Gone => Strings.Cue.ProblemOptionGone,
        _ => "",
    };

    /// <summary>The words for a problem, for a warning or a tooltip.</summary>
    public static string Describe(CueProblem p) => p switch
    {
        CueProblem.ModMissing => Strings.Cue.ProblemModMissing,
        CueProblem.GroupGone => Strings.Cue.ProblemGroupGone,
        CueProblem.LeftAlone => Strings.Cue.ProblemLeftAlone,
        CueProblem.OptionGone => Strings.Cue.ProblemOptionGone,
        CueProblem.ModOff => Strings.Cue.ProblemModOff,
        _ => "",
    };

    /// <summary>Every problem in a cue, in order.</summary>
    public static IReadOnlyList<(CueChange Change, CueProblem Problem)> Problems(Cue cue, CueModCatalog catalog, CueValues? state = null) =>
        cue.Changes.Select(c => (c, Validate(c, catalog, state))).Where(x => x.Item2 != CueProblem.None).ToList();

    /// <summary>
    /// Folds the cues of entries 0..<paramref name="n"/> over the initial values.
    /// </summary>
    /// <param name="cues">Every queue entry's cue in queue order (played, skipped and unplayable ones count).</param>
    /// <param name="n">The index to fold through (inclusive); -1 folds nothing.</param>
    /// <param name="initial">The values at the start: every Dance and VFX group of the ticked mods, and each mod's enabled state.</param>
    /// <param name="touched">Groups Cue-cumber has written this set.</param>
    public static CueFoldResult Fold(IReadOnlyList<Cue> cues, int n, CueModCatalog catalog, CueValues initial,
                                     IReadOnlySet<(string Mod, string Group)>? touched = null)
    {
        var values = new Dictionary<(string Mod, string Group), IReadOnlyList<string>>();
        var enabled = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var mod in catalog.Mods)
        {
            enabled[mod.Directory] = initial.IsEnabled(mod.Directory);
            foreach (var g in mod.Groups)
                if (g.Role != CueRole.LeaveAlone)
                    values[(mod.Directory, g.Name)] = initial.Get(mod.Directory, g.Name) ?? g.DefaultOptions;
        }
        var setAt = new Dictionary<(string, string), int>();
        var setByCue = new HashSet<(string, string)>();
        var enabledFrom = new Dictionary<string, int>(StringComparer.Ordinal);
        var noOff = new List<((string, string), int)>();
        var conflictOff = new Dictionary<(string, string), int>();
        var domain = new HashSet<(string Mod, string Group)>(touched ?? new HashSet<(string, string)>());
        var companionOf = new Dictionary<(string Mod, string Group), (int Index, string NeededBy)>();
        var issues = new List<CompanionIssue>();
        var cuedDances = new List<(string Mod, string Group)>();
        foreach (var cue in cues)
            foreach (var c in cue.Changes)
            {
                if (Validate(c, catalog) != CueProblem.None) continue;
                domain.Add(c.Key);
                foreach (var comp in catalog.Find(c.Mod, c.Group)!.CompanionsOf(c.Options))
                    if (CheckCompanion(c.Mod, comp, catalog) == null) domain.Add((c.Mod, comp.Group));
            }

        for (int i = 0; i <= n && i < cues.Count; i++)
        {
            var applied = new List<CueChange>();
            foreach (var c in cues[i].Changes)
            {
                if (Validate(c, catalog) != CueProblem.None) continue;
                values[c.Key] = c.Options;
                setAt[c.Key] = i;
                setByCue.Add(c.Key);
                conflictOff.Remove(c.Key);
                companionOf.Remove(c.Key);
                cuedDances.Remove(c.Key);
                if (catalog.Find(c.Mod, c.Group) is { Role: CueRole.Dance } dance && dance.SelectsFiles(c.Options)) cuedDances.Add(c.Key);
                applied.Add(c);
            }
            // Companions (jar gates): a change whose options need another group's choice sets it too, as a cue change at
            // this index. The cue's own change to that group wins; within one cue the later change wins.
            var gatedHere = new Dictionary<(string Mod, string Group), (string Option, string By)>();
            foreach (var c in applied)
                foreach (var comp in catalog.Find(c.Mod, c.Group)!.CompanionsOf(c.Options))
                {
                    var key = (c.Mod, comp.Group);
                    if (cues[i].Get(c.Mod, comp.Group) != null) continue;
                    if (CheckCompanion(c.Mod, comp, catalog) is { } problem)
                    {
                        issues.Add(new CompanionIssue(i, c, comp, problem));
                        continue;
                    }
                    if (gatedHere.TryGetValue(key, out var prev) && prev.Option != comp.Option)
                        issues.Add(new CompanionIssue(i, c, comp, CompanionProblem.Conflict, prev.By));
                    gatedHere[key] = (comp.Option, c.Group);
                    values[key] = new[] { comp.Option };
                    setAt[key] = i;
                    setByCue.Add(key);
                    conflictOff.Remove(key);
                    companionOf[key] = (i, c.Group);
                }
            // A mod that's off is turned on only by a cue value that changes something; a song mod never is.
            foreach (var mod in catalog.Mods)
            {
                if (mod.IsSongMod || enabled[mod.Directory]) continue;
                bool files = mod.Groups.Any(g => setByCue.Contains((mod.Directory, g.Name)) && !conflictOff.ContainsKey((mod.Directory, g.Name))
                                                 && g.SelectsFiles(values[(mod.Directory, g.Name)]));
                if (!files) continue;
                enabled[mod.Directory] = true;
                enabledFrom[mod.Directory] = i;
            }
            // Dance conflicts: a picked dance turns off every other Dance group it overlaps that is on and has an Off.
            var setHere = applied.Select(c => c.Key).ToHashSet();
            foreach (var c in applied)
            {
                var g = catalog.Find(c.Mod, c.Group)!;
                if (g.Role != CueRole.Dance) continue;
                var paths = new HashSet<string>(g.DancePathsOf(c.Options), StringComparer.OrdinalIgnoreCase);
                if (paths.Count == 0) continue;
                foreach (var other in catalog.DanceGroups)
                {
                    var key = (other.Mod, other.Name);
                    if (setHere.Contains(key) || !enabled[other.Mod]) continue;
                    if (!other.DancePathsOf(values[key]).Any(paths.Contains)) continue;
                    if (other.OffValue is not { } off) { noOff.Add((key, i)); continue; }
                    values[key] = off;
                    setAt[key] = i;
                    conflictOff[key] = i;
                    companionOf.Remove(key);
                    cuedDances.Remove(key);
                    domain.Add(key);
                }
            }
        }
        return new CueFoldResult(values, enabled, setAt, enabledFrom, noOff, conflictOff, domain)
        {
            CompanionOf = companionOf,
            CompanionProblems = issues,
            CuedDances = cuedDances,
        };
    }
}
