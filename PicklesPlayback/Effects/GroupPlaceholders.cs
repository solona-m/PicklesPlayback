using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>
/// Penumbra (1.7.2.1, and its stable and testing branches as of 2026-12) fails any reload that leaves a mod with fewer
/// groups than before, in every collection that has settings for it: SettingList.FixAll reads mod.Groups[i] for each old
/// setting before trimming the list. So an effect change never lowers the group count: a group it takes out stays as an
/// empty, hidden placeholder at the same place (Penumbra keeps a collection's settings by group position). An Add that
/// brings the group back replaces its placeholder. Penumbra's Hide only hides a group whose Condition doesn't hold, so a
/// placeholder's Condition is the constant False (Penumbra 1.7.2.1 reads it; Luna's ConditionParser).
/// </summary>
public static class GroupPlaceholders
{
    public const string Description = "Removed by Cue-cumber. Kept empty and hidden so that Penumbra can reload the mod.";

    public static bool Is(JsonObject g) =>
        string.Equals(MetaIndex.Text(g["Description"]), Description, StringComparison.Ordinal) && !MetaIndex.Options(g).Any();

    /// <summary>The placeholder for <paramref name="removed"/>: its Id, name and page; no options, never shown.</summary>
    public static JsonObject Of(JsonObject removed) => new()
    {
        ["Version"] = 0,
        ["Name"] = MetaIndex.Text(removed["Name"]),
        ["Description"] = Description,
        ["Image"] = "",
        ["Page"] = removed["Page"]?.DeepClone() ?? 0,
        ["Priority"] = 0,
        ["Type"] = "Multi",
        ["Layout"] = new JsonArray("Hide"),
        ["Condition"] = new JsonObject { ["Type"] = "False" },
        ["Id"] = MetaIndex.Text(removed["Id"]),
        ["DefaultSettings"] = 0,
        ["Options"] = new JsonArray(),
    };

    /// <summary>The meta without its placeholders (the same object when it has none), for a merge to see the groups as absent.</summary>
    public static JsonObject Strip(JsonObject meta)
    {
        if (!MetaIndex.Groups(meta).Any(Is)) return meta;
        var copy = (JsonObject)meta.DeepClone();
        var groups = (JsonArray)copy["Groups"]!;
        for (int i = groups.Count - 1; i >= 0; i--)
            if (groups[i] is JsonObject g && Is(g)) groups.RemoveAt(i);
        return copy;
    }

    /// <summary>
    /// Puts a placeholder into <paramref name="after"/> for every group of <paramref name="before"/> it no longer has, at
    /// that group's place, so the count never goes down. With <paramref name="onlyPlaceholders"/>, only the placeholders of
    /// <paramref name="before"/> are put back (a DJ mod update keeps them but doesn't make new ones). Returns how many.
    /// </summary>
    public static int Keep(JsonObject before, JsonObject after, bool onlyPlaceholders = false)
    {
        var groups = (JsonArray)(after["Groups"] ??= new JsonArray());
        var present = MetaIndex.Groups(after).Select(MetaIndex.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int added = 0;
        var old = MetaIndex.Groups(before);
        for (int i = 0; i < old.Count; i++)
        {
            string id = MetaIndex.Id(old[i]);
            if (id.Length == 0 || present.Contains(id) || (onlyPlaceholders && !Is(old[i]))) continue;
            groups.Insert(Math.Min(i, groups.Count), Of(old[i]));
            present.Add(id);
            added++;
        }
        return added;
    }
}
