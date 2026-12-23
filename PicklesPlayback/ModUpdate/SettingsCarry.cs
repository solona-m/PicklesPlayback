using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PicklesPlayback.ModUpdate;

/// <summary>One saved-settings write: select these options of the group in the collection.</summary>
public sealed record SettingWrite(Guid Collection, string Group, IReadOnlyList<string> Options);

/// <summary>
/// Keeps each collection's menu choices across an update. Penumbra keeps a mod's settings by group position and only
/// clamps them when the mod reloads, so an inserted, removed or moved group or option shifts the choices. This maps each
/// choice made before to group and option Ids through the old meta.json, and back to names through the new one, and
/// writes only where the choice after the reload differs. Groups that didn't exist before go back to their default.
/// </summary>
public static class SettingsCarry
{
    /// <param name="resetRemovedToDefault">When every chosen option is gone (an effect was uninstalled), go back to the
    /// group's default instead of leaving it to Penumbra's clamp.</param>
    public static List<SettingWrite> Plan(Guid collection, IReadOnlyDictionary<string, List<string>> before, JsonObject oldMeta,
                                          JsonObject newMeta, IReadOnlyDictionary<string, List<string>> after, bool resetRemovedToDefault = false)
    {
        var oldGroups = Groups(oldMeta);
        var newGroups = Groups(newMeta);
        var oldByName = oldGroups.GroupBy(g => g.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var writes = new List<SettingWrite>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (groupName, options) in before)
        {
            if (!oldByName.TryGetValue(groupName, out var og)) continue;
            seen.Add(og.Key);
            var ng = newGroups.FirstOrDefault(g => g.Key == og.Key);
            if (ng == null) continue;
            var keys = options.Select(o => og.Options.FirstOrDefault(x => x.Name == o)?.Key).OfType<string>().ToList();
            var wanted = ng.Options.Where(o => keys.Contains(o.Key)).Select(o => o.Name).ToList();
            if (wanted.Count == 0 && keys.Count > 0)
            {
                if (resetRemovedToDefault) Add(collection, ng, ng.Defaults, after, writes);
                continue;   // every chosen option is gone: Penumbra's clamp decides
            }
            Add(collection, ng, wanted, after, writes);
        }
        foreach (var ng in newGroups)
        {
            if (seen.Contains(ng.Key) || oldGroups.Any(g => g.Key == ng.Key)) continue;
            Add(collection, ng, ng.Defaults, after, writes);   // a new group: its default, not a shifted neighbour's choice
        }
        return writes;
    }

    /// <summary>
    /// The post-flush check after an effect is added (never on): in groups that existed before the change, a choice that now
    /// selects an inserted option goes back to the choice made before (or the group's default). New groups are left alone.
    /// </summary>
    public static List<SettingWrite> UnselectInserted(Guid collection, IReadOnlyDictionary<string, List<string>> before,
                                                      IReadOnlyDictionary<string, List<string>> now, JsonObject oldMeta, JsonObject newMeta,
                                                      IReadOnlySet<string> insertedOptionIds)
    {
        var inserted = insertedOptionIds.Select(i => i.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var oldGroups = Groups(oldMeta);
        var newGroups = Groups(newMeta);
        var writes = new List<SettingWrite>();
        foreach (var og in oldGroups)
        {
            var ng = newGroups.FirstOrDefault(g => g.Key == og.Key);
            if (ng == null || !now.TryGetValue(ng.Name, out var chosen)) continue;
            var chosenKeys = chosen.Select(n => ng.Options.FirstOrDefault(o => o.Name == n)?.Key).OfType<string>().ToList();
            if (!chosenKeys.Any(inserted.Contains)) continue;
            var keys = before.TryGetValue(og.Name, out var was)
                ? was.Select(o => og.Options.FirstOrDefault(x => x.Name == o)?.Key).OfType<string>().ToList() : [];
            var wanted = ng.Options.Where(o => keys.Contains(o.Key) && !inserted.Contains(o.Key)).Select(o => o.Name).ToList();
            if (wanted.Count == 0) wanted = ng.Defaults.Where(d => !inserted.Contains(ng.Options.First(o => o.Name == d).Key)).ToList();
            if (wanted.Count == 0 && ng.Options.FirstOrDefault(o => !inserted.Contains(o.Key)) is { } first && !IsMulti(newMeta, ng.Key)) wanted = [first.Name];
            writes.Add(new SettingWrite(collection, ng.Name, wanted));
        }
        return writes;
    }

    private static bool IsMulti(JsonObject meta, string key) =>
        (meta["Groups"] as JsonArray ?? []).OfType<JsonObject>().Any(g => Key(g) == key && Str(g["Type"]) == "Multi");

    private static void Add(Guid collection, GroupInfo g, List<string> wanted, IReadOnlyDictionary<string, List<string>> after, List<SettingWrite> writes)
    {
        after.TryGetValue(g.Name, out var now);
        if (now != null && now.ToHashSet(StringComparer.Ordinal).SetEquals(wanted)) return;
        if (now == null && wanted.Count == 0) return;
        writes.Add(new SettingWrite(collection, g.Name, wanted));
    }

    private sealed record OptionInfo(string Key, string Name);

    private sealed record GroupInfo(string Key, string Name, List<OptionInfo> Options, List<string> Defaults);

    private static List<GroupInfo> Groups(JsonObject meta)
    {
        var list = new List<GroupInfo>();
        foreach (var g in (meta["Groups"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Effects.GroupPlaceholders.Is(g)) continue;   // nothing to choose: as if the group were gone
            string name = Str(g["Name"]);
            var opts = (g["Options"] as JsonArray ?? []).OfType<JsonObject>().Select(o => new OptionInfo(Key(o), Str(o["Name"]))).ToList();
            var defaults = new List<string>();
            if (MetaNormalizer.Long(g["DefaultSettings"]) is long setting)
            {
                if (Str(g["Type"]) == "Multi") { for (int i = 0; i < opts.Count && i < 63; i++) if ((setting & (1L << i)) != 0) defaults.Add(opts[i].Name); }
                else if (setting >= 0 && setting < opts.Count) defaults.Add(opts[(int)setting].Name);
            }
            else if (Str(g["Type"]) != "Multi" && opts.Count > 0) defaults.Add(opts[0].Name);
            list.Add(new GroupInfo(Key(g), name, opts, defaults));
        }
        return list;
    }

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : "";

    private static string Key(JsonObject o) =>
        o["Id"] is JsonValue v && v.TryGetValue(out string? id) && id.Length > 0 ? id.ToLowerInvariant() : "#name:" + Str(o["Name"]);
}
