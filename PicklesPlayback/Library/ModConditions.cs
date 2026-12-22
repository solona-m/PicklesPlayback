using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace PicklesPlayback.Library;

/// <summary>
/// The option Ids a Penumbra condition refers to. <see cref="Any"/>: every reference, in any polarity. <see cref="Positive"/>:
/// references outside any Not (selecting the option can turn the owner on). <see cref="Lone"/>: positive references that
/// select the owner by themselves (the only positive term of an And, or alone in an Or branch). <see cref="Unreadable"/>:
/// some part of the tree couldn't be read (an unknown type, a malformed node, too deep); <see cref="Recovered"/> then holds
/// every GUID written anywhere in it (option or group Ids it may depend on). <see cref="Required"/>: the Settings the whole
/// condition needs, its root Setting or the Setting terms of its root And (nested Ands flattened); an Or, a Not or anything
/// deeper adds none.
/// </summary>
internal sealed record ConditionRefs(IReadOnlySet<Guid> Positive, IReadOnlySet<Guid> Lone, IReadOnlySet<Guid> Any, bool Unreadable,
                                     IReadOnlySet<Guid>? Recovered = null, IReadOnlySet<Guid>? Required = null);

/// <summary>What <see cref="ModReader"/> keeps of one group for <see cref="ModConditions.Attribute"/>: the Ids and
/// conditions of the group and of each option, index-aligned with the <see cref="SongGroup"/>'s options.
/// <see cref="GroupIndex"/> is null for a group <see cref="ModReader"/> doesn't keep (Combining, Imc and newer);
/// <see cref="Manipulates"/> marks those that always change metadata (Imc).</summary>
internal sealed record GroupLinks(int? GroupIndex, bool Route, ConditionRefs? Condition, IReadOnlyList<OptionLinks> Options,
                                  bool Manipulates = false, Guid? Id = null);

internal sealed record OptionLinks(Guid? Id, ConditionRefs? Condition);

/// <summary>
/// Penumbra "Layout" mods (docs/design/dances-and-vfx.md, "Layout mods"): visible selector groups whose options change no
/// files, and hidden one-option route groups whose Condition names selector options. This is the one place that knows
/// those rules: it marks routes, credits a route's files to the options that select it, and records "gated" kinds (any
/// option a condition refers to, either way) so the no-redraw checks stay safe. Penumbra itself evaluates the conditions.
/// </summary>
internal static class ModConditions
{
    /// <summary>The deepest condition node read; anything below makes the condition unreadable.</summary>
    public const int MaxConditionDepth = 32;

    private static readonly ConditionRefs Broken = new(new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>(), true);

    /// <summary>The most GUIDs recovered from one unreadable condition; one that holds more names none (the whole mod is gated).</summary>
    private const int MaxRecovered = 4096;

    /// <summary>The owner's Condition: null when absent or JSON null (no condition).</summary>
    public static ConditionRefs? Read(JsonElement owner)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty("Condition", out var c) || c.ValueKind == JsonValueKind.Null)
            return null;
        var w = new Walker();
        var lone = c.ValueKind == JsonValueKind.Object ? w.Walk(c, underNot: false, depth: 1) : new HashSet<Guid>();
        if (c.ValueKind == JsonValueKind.Object && !w.Unreadable) return new ConditionRefs(w.Positive, lone, w.Any, false, Required: RootSettings(c));
        var recovered = new HashSet<Guid>();
        Recover(c, recovered);
        if (recovered.Count >= MaxRecovered) recovered.Clear();   // too many to trust a partial list: treat as naming none
        return new ConditionRefs(new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>(), true, recovered);
    }

    // The Settings a readable condition needs at its root: a root Setting, or the Setting terms of a root And.
    private static HashSet<Guid> RootSettings(JsonElement c)
    {
        var into = new HashSet<Guid>();
        void Term(JsonElement e, int depth)
        {
            if (depth > MaxConditionDepth || e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("Type", out var t)
                || t.ValueKind != JsonValueKind.String) return;
            if (t.GetString() == "Setting") AddGuid(e.TryGetProperty("Setting", out var s) ? s : default, into);
            else if (t.GetString() == "And" && e.TryGetProperty("Conditions", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var x in cs.EnumerateArray()) Term(x, depth + 1);
        }
        Term(c, 1);
        return into;
    }

    // The Ids an unreadable condition still names, at any depth: "Setting" and "Group" values and "Options" arrays
    // (AnySetting/AllSettings write those). A group Id stands for all its options.
    private static void Recover(JsonElement e, HashSet<Guid> into)
    {
        if (into.Count >= MaxRecovered) return;
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray()) Recover(x, into);
            return;
        }
        if (e.ValueKind != JsonValueKind.Object) return;
        foreach (var p in e.EnumerateObject())
        {
            if (p.NameEquals("Setting") || p.NameEquals("Group")) AddGuid(p.Value, into);
            else if (p.NameEquals("Options") && p.Value.ValueKind == JsonValueKind.Array)
                foreach (var x in p.Value.EnumerateArray()) AddGuid(x, into);
            else Recover(p.Value, into);
        }
    }

    private static void AddGuid(JsonElement e, HashSet<Guid> into)
    {
        if (into.Count < MaxRecovered && e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var g) && g != Guid.Empty)
            into.Add(g);
    }

    /// <summary>Layout holds "Hide" (any case): Penumbra hides the owner while its condition is false.</summary>
    public static bool IsHidden(JsonElement owner)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty("Layout", out var l) || l.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var e in l.EnumerateArray())
            if (e.ValueKind == JsonValueKind.String && string.Equals(e.GetString(), "Hide", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>A Penumbra option Id: a non-empty GUID in any of its written forms.</summary>
    public static Guid? IdOf(JsonElement owner) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.String
        && Guid.TryParse(id.GetString(), out var g) && g != Guid.Empty ? g : null;

    private sealed class Walker
    {
        public readonly HashSet<Guid> Positive = new();
        public readonly HashSet<Guid> Any = new();
        public bool Unreadable;

        // Returns the node's Lone set (empty under a Not). Type names match ordinally, as Penumbra's "Setting" does.
        public HashSet<Guid> Walk(JsonElement node, bool underNot, int depth)
        {
            var none = new HashSet<Guid>();
            if (Unreadable) return none;
            if (depth > MaxConditionDepth || node.ValueKind != JsonValueKind.Object
                || !node.TryGetProperty("Type", out var t) || t.ValueKind != JsonValueKind.String)
            {
                Unreadable = true;
                return none;
            }
            switch (t.GetString())
            {
                case "Setting":
                    if (!node.TryGetProperty("Setting", out var s) || s.ValueKind != JsonValueKind.String
                        || !Guid.TryParse(s.GetString(), out var id) || id == Guid.Empty)
                    {
                        Unreadable = true;
                        return none;
                    }
                    Any.Add(id);
                    if (underNot) return none;
                    Positive.Add(id);
                    return new HashSet<Guid> { id };
                case "True":
                case "False":
                    return none;
                case "Not":
                    if (!node.TryGetProperty("Condition", out var inner) || inner.ValueKind != JsonValueKind.Object)
                    {
                        Unreadable = true;
                        return none;
                    }
                    Walk(inner, underNot: true, depth + 1);
                    return none;
                case "Or":
                {
                    var children = Children(node);
                    if (children == null) return none;
                    var lone = new HashSet<Guid>();
                    foreach (var child in children)
                        lone.UnionWith(Walk(child, underNot, depth + 1));
                    return underNot ? none : lone;
                }
                case "And":
                {
                    // Nested Ands flatten; exactly one positive term (Setting or Or) lends its Lone set, more share it.
                    var terms = new List<(JsonElement Node, int Depth)>();
                    if (!Flatten(node, depth, terms)) return none;
                    HashSet<Guid>? only = null;
                    int positive = 0;
                    foreach (var (child, d) in terms)
                    {
                        var lone = Walk(child, underNot, d);
                        if (IsPositiveTerm(child))
                        {
                            positive++;
                            only = lone;
                        }
                    }
                    return !underNot && positive == 1 && only != null ? only : none;
                }
                default:
                    Unreadable = true;   // AnySetting, AllSettings, other casings and anything newer
                    return none;
            }
        }

        private List<JsonElement>? Children(JsonElement node)
        {
            if (!node.TryGetProperty("Conditions", out var cs) || cs.ValueKind != JsonValueKind.Array)
            {
                Unreadable = true;
                return null;
            }
            return cs.EnumerateArray().ToList();
        }

        private bool Flatten(JsonElement and, int depth, List<(JsonElement, int)> terms)
        {
            if (depth > MaxConditionDepth)
            {
                Unreadable = true;
                return false;
            }
            var children = Children(and);
            if (children == null) return false;
            foreach (var c in children)
            {
                if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String
                    && t.GetString() == "And")
                {
                    if (!Flatten(c, depth + 1, terms)) return false;
                }
                else terms.Add((c, depth + 1));
            }
            return true;
        }

        private static bool IsPositiveTerm(JsonElement node) =>
            node.ValueKind == JsonValueKind.Object && node.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String
            && t.GetString() is "Setting" or "Or";
    }

    private sealed class Credit
    {
        public FileKinds Kinds;
        public bool HasFiles;
        public List<string>? Dances;
        public FileKinds Gated;
        public bool GatedManipulations;
        public IReadOnlyList<OptionCompanion>? Companions;
    }

    /// <summary>
    /// Credits route files to the options that select them, adds gated kinds, and applies the conservative fallbacks
    /// (routes are marked by <see cref="ModReader"/>). Returns the groups with the touched options rebuilt.
    /// <list type="bullet">
    /// <item>A route's kinds and HasFiles go to every non-Off option its condition names outside a Not; its dance paths
    /// (dance conflicts) only to an option that selects it alone.</item>
    /// <item>Every option a condition names, either way, gets the owner's kinds as gated kinds (redraw safety).</item>
    /// <item>References to route options are ignored: Penumbra checks only an option's stored setting, never its group's
    /// condition, and Cue-cumber never writes route groups, so they never change.</item>
    /// <item>A group file that couldn't be read (<paramref name="skippedGroups"/>) in a mod with conditions may have been a
    /// route or a gate: the whole mod is gated.</item>
    /// <item>An unreadable condition gates every option or group whose GUID it holds as "something else"; with none it
    /// gates the whole mod (nothing in it may skip a redraw, songs included).</item>
    /// </list>
    /// </summary>
    public static List<SongGroup> Attribute(List<SongGroup> groups, IReadOnlyList<GroupLinks> links, List<string> problems,
                                            bool skippedGroups = false)
    {
        if (!links.Any(l => l.Route || l.Condition != null || l.Options.Any(o => o.Condition != null))) return groups;
        var (byId, groupById) = Index(links);

        var credits = new Dictionary<(int Group, int Option), Credit>();
        Credit CreditOf(int g, int o)
        {
            if (!credits.TryGetValue((g, o), out var c)) credits[(g, o)] = c = new Credit();
            return c;
        }

        // A non-route option of a kept group (Combining/Imc options and unknown Ids are not ours to mark).
        bool Kept(Guid id, out int g, out int o)
        {
            g = o = -1;
            if (!byId.TryGetValue(id, out var at)) return false;
            var link = links[at.Link];
            if (link.Route || link.GroupIndex is not { } gi) return false;
            g = gi;
            o = at.Option;
            return true;
        }

        void Gate(IReadOnlySet<Guid> refs, FileKinds kinds, bool manipulations)
        {
            foreach (var id in refs)
            {
                if (!Kept(id, out int g, out int o)) continue;
                var c = CreditOf(g, o);
                c.Gated |= kinds;
                c.GatedManipulations |= manipulations;
            }
        }

        int unreadable = 0;
        bool modWide = skippedGroups;
        var unreadableIds = new HashSet<Guid>();
        void Unreadable(ConditionRefs c)
        {
            unreadable++;
            if (c.Recovered != null) unreadableIds.UnionWith(c.Recovered);
            int marked = 0;
            foreach (var id in c.Recovered ?? new HashSet<Guid>())
            {
                if (Kept(id, out int g, out int o))
                {
                    CreditOf(g, o).Gated |= FileKinds.Other;
                    marked++;
                }
                else if (groupById.TryGetValue(id, out int li) && !links[li].Route && links[li].GroupIndex is { } gi)
                    for (int oi = 0; oi < groups[gi].Options.Count; oi++, marked++)
                        CreditOf(gi, oi).Gated |= FileKinds.Other;
            }
            if (marked == 0) modWide = true;
        }

        for (int li = 0; li < links.Count; li++)
        {
            var link = links[li];
            if (link.Route && link.GroupIndex is { } ri)
            {
                var cond = RouteCondition(link);
                if (cond.Unreadable)
                {
                    Unreadable(cond);
                    continue;
                }
                var group = groups[ri];
                if (group.Options.Count == 0) continue;
                var route = group.Options[0];
                Gate(cond.Any, route.Kinds, route.HasManipulations);
                if (!route.HasFiles) continue;
                foreach (var id in cond.Positive)
                {
                    if (!Kept(id, out int g, out int o) || IsSingleOff(groups[g], o)) continue;
                    var c = CreditOf(g, o);
                    c.Kinds |= route.Kinds;
                    c.HasFiles = true;
                    if (cond.Lone.Contains(id) && route.Dances.Count > 0) (c.Dances ??= new List<string>()).AddRange(route.Dances);
                }
                continue;
            }

            // A non-route group's own condition gates every option it has; an option's condition gates that option. Groups
            // this plugin doesn't keep (Combining, Imc, newer) gate as "something else" (always redraw).
            FileKinds groupKinds;
            bool groupManips;
            if (link.GroupIndex is { } gi)
            {
                groupKinds = groups[gi].Options.Aggregate(FileKinds.None, (k, o) => k | o.Kinds);
                groupManips = groups[gi].Options.Any(o => o.HasManipulations);
            }
            else
            {
                groupKinds = FileKinds.Other;
                groupManips = link.Manipulates;
            }
            if (link.Condition is { } gc)
            {
                if (gc.Unreadable) Unreadable(gc);
                else Gate(gc.Any, groupKinds, groupManips);
            }
            for (int oi = 0; oi < link.Options.Count; oi++)
            {
                if (link.Options[oi].Condition is not { } oc) continue;
                if (oc.Unreadable) Unreadable(oc);
                else if (link.GroupIndex is { } g2) Gate(oc.Any, groups[g2].Options[oi].Kinds, groups[g2].Options[oi].HasManipulations);
                else Gate(oc.Any, FileKinds.Other, link.Manipulates);
            }
        }

        if (unreadable > 0)
            problems.Add(modWide
                ? $"Some option conditions couldn't be read ({unreadable}); every change and song switch in this mod will redraw."
                : $"Some option conditions couldn't be read ({unreadable}); changes to the options they use will redraw.");
        else if (skippedGroups)
            problems.Add("A group file of this mod couldn't be read; every change and song switch in this mod will redraw.");
        if (modWide)
            for (int g = 0; g < groups.Count; g++)
                for (int o = 0; o < groups[g].Options.Count; o++)
                    CreditOf(g, o).Gated |= FileKinds.Other;
        if (!modWide)
            foreach (var ((g, o), gate) in JarGates(groups, links, byId, groupById, unreadableIds))
                CreditOf(g, o).Companions = new[] { gate };
        return credits.Count == 0 ? groups : Rebuild(groups, credits);
    }

    /// <summary>
    /// Jar gates (docs/design/dances-and-vfx.md, "Jar gates"): an event jar's show menu changes no files; its hidden helper
    /// routes do, each needing the jar's option in the jar menu at its root. An option gets the companion (jar menu, jar k)
    /// only when every file-carrying route naming it, and every one naming any option of its group, needs exactly jar k at
    /// the root; its own option carries no files or manipulations; it isn't a Single group's Off; its group is not one of
    /// the framework menus (<see cref="Effects.CatalogueFormat.FrameworkGroupIds"/>); and no unreadable condition names it
    /// or its group. Base menus, Event Size and Event Booth never get one, so picking them on a cue never turns a jar on.
    /// </summary>
    private static Dictionary<(int Group, int Option), OptionCompanion> JarGates(
        List<SongGroup> groups, IReadOnlyList<GroupLinks> links, Dictionary<Guid, (int Link, int Option)> byId,
        Dictionary<Guid, int> groupById, IReadOnlySet<Guid> unreadableIds)
    {
        var gates = new Dictionary<(int Group, int Option), OptionCompanion>();
        if (!groupById.TryGetValue(Guid.Parse(Effects.CatalogueFormat.JarMenuGroupId), out int menuLink)) return gates;
        var menu = links[menuLink];
        if (menu.Route || menu.GroupIndex is not { } menuGroup || groups[menuGroup].Type != GroupType.Single) return gates;
        var jars = new Dictionary<Guid, int>();   // the jar menu's non-Off option Ids → option index
        for (int oi = 0; oi < menu.Options.Count && oi < groups[menuGroup].Options.Count; oi++)
            if (menu.Options[oi].Id is { } id && !IsSingleOff(groups[menuGroup], oi)) jars[id] = oi;
        if (jars.Count == 0) return gates;

        var need = new Dictionary<(int Group, int Option), HashSet<Guid>>();
        var needGroup = new Dictionary<int, HashSet<Guid>>();
        static void Narrow<TKey>(Dictionary<TKey, HashSet<Guid>> d, TKey key, IEnumerable<Guid> j) where TKey : notnull
        {
            if (d.TryGetValue(key, out var s)) s.IntersectWith(j);
            else d[key] = new HashSet<Guid>(j);
        }
        foreach (var link in links)
        {
            if (!link.Route || link.GroupIndex is not { } ri || groups[ri].Options.Count == 0 || !groups[ri].Options[0].HasFiles) continue;
            var cond = RouteCondition(link);
            if (cond.Unreadable) continue;   // its Ids are in unreadableIds
            var j = (cond.Required ?? new HashSet<Guid>()).Where(jars.ContainsKey).ToList();
            foreach (var id in cond.Positive)
            {
                if (!byId.TryGetValue(id, out var at)) continue;
                var owner = links[at.Link];
                if (owner.Route || owner.GroupIndex is not { } g) continue;
                Narrow(need, (g, at.Option), j);
                Narrow(needGroup, g, j);
            }
        }

        foreach (var ((g, o), j) in need)
        {
            if (j.Count != 1 || !needGroup.TryGetValue(g, out var jg) || jg.Count != 1 || !jg.SetEquals(j)) continue;
            var link = links.First(l => l.GroupIndex == g && !l.Route);
            if (link.Id is { } gid && Effects.CatalogueFormat.FrameworkGroupIds.Contains(gid)) continue;
            if (link.Id is { } gid2 && unreadableIds.Contains(gid2)) continue;
            if (o >= link.Options.Count || link.Options[o].Id is not { } oid || unreadableIds.Contains(oid)) continue;
            var option = groups[g].Options[o];
            if (IsSingleOff(groups[g], o) || option.HasFiles || option.HasManipulations) continue;
            gates[(g, o)] = new OptionCompanion(groups[menuGroup].Name, groups[menuGroup].Options[jars[j.First()]].Name);
        }
        return gates;
    }

    // Id → (link, option) and group Id → link; the first in read order wins.
    private static (Dictionary<Guid, (int Link, int Option)>, Dictionary<Guid, int>) Index(IReadOnlyList<GroupLinks> links)
    {
        var byId = new Dictionary<Guid, (int Link, int Option)>();
        var groupById = new Dictionary<Guid, int>();
        for (int li = 0; li < links.Count; li++)
        {
            if (links[li].Id is { } gid) groupById.TryAdd(gid, li);
            for (int oi = 0; oi < links[li].Options.Count; oi++)
                if (links[li].Options[oi].Id is { } id) byId.TryAdd(id, (li, oi));
        }
        return (byId, groupById);
    }

    // The groups with each credited option rebuilt (untouched groups are kept as they are).
    private static List<SongGroup> Rebuild(List<SongGroup> groups, Dictionary<(int Group, int Option), Credit> credits)
    {
        var result = new List<SongGroup>(groups.Count);
        for (int g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            List<OptionInfo>? rebuilt = null;
            for (int o = 0; o < group.Options.Count; o++)
            {
                if (!credits.TryGetValue((g, o), out var c)) continue;
                rebuilt ??= group.Options.ToList();
                var old = group.Options[o];
                rebuilt[o] = old with
                {
                    Kinds = old.Kinds | c.Kinds,
                    HasFiles = old.HasFiles || c.HasFiles,
                    DancePaths = c.Dances == null ? old.DancePaths : MergeDances(old.Dances, c.Dances),
                    GatedKinds = old.GatedKinds | c.Gated,
                    GatedManipulations = old.GatedManipulations || c.GatedManipulations,
                    Companions = c.Companions ?? old.Companions,
                };
            }
            result.Add(rebuilt == null ? group : group with { Options = rebuilt });
        }
        return result;
    }

    // A route's group condition joined (as an And) with its option's condition.
    private static ConditionRefs RouteCondition(GroupLinks route)
    {
        var g = route.Condition;
        var o = route.Options.Count > 0 ? route.Options[0].Condition : null;
        if (o == null) return g ?? Broken;
        if (g == null) return o;
        if (g.Unreadable || o.Unreadable)
        {
            // An unreadable side that names none (or too many) can't be narrowed by the other side's Ids: the whole mod.
            if ((g.Unreadable && (g.Recovered?.Count ?? 0) == 0) || (o.Unreadable && (o.Recovered?.Count ?? 0) == 0))
                return Broken with { Recovered = new HashSet<Guid>() };
            var rec = new HashSet<Guid>(g.Recovered ?? g.Any);
            rec.UnionWith(o.Recovered ?? o.Any);
            return Broken with { Recovered = rec };
        }
        var lone = g.Positive.Count == 0 ? o.Lone : o.Positive.Count == 0 ? g.Lone : (IReadOnlySet<Guid>)new HashSet<Guid>();
        var required = (g.Required ?? new HashSet<Guid>()).Union(o.Required ?? new HashSet<Guid>()).ToHashSet();
        return new ConditionRefs(g.Positive.Union(o.Positive).ToHashSet(), lone, g.Any.Union(o.Any).ToHashSet(), false, Required: required);
    }

    // A Single group's option named Off (trimmed, any case) takes no positive credit: it stays the group's Off.
    private static bool IsSingleOff(SongGroup group, int option) =>
        group.Type == GroupType.Single
        && string.Equals(group.Options[option].Name.Trim(), SongGroup.OffName, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> MergeDances(IReadOnlyList<string> own, List<string> credited)
    {
        var list = own.ToList();
        var seen = new HashSet<string>(own, StringComparer.Ordinal);
        foreach (var p in credited)
        {
            if (list.Count >= ModReader.MaxDancePaths) break;
            if (seen.Add(p)) list.Add(p);
        }
        return list;
    }
}
