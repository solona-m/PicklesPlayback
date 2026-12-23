using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// Penumbra group Conditions (Setting / And / Or / Not), as Pickles' splitter reads them
/// (dj-pickles-vfx tools/v6-split/splitlib/conditions.py and build.py's prune_groups). An option Id in the absent set
/// counts as FALSE; a group whose Condition becomes FALSE is dropped, one that becomes TRUE loses its Condition.
/// </summary>
public static class Conditions
{
    /// <summary>
    /// The Condition with every absent Setting taken as FALSE. Returns the same node when nothing changed (so key order
    /// is kept), a new node when it simplified, or null with <paramref name="constant"/> set when it became TRUE or FALSE.
    /// </summary>
    public static JsonNode? Prune(JsonNode c, IReadOnlySet<string> absent, out bool? constant)
    {
        constant = null;
        if (c is not JsonObject o) throw new UpdateException(UpdateProblem.BadManifest, "a Condition is not an object");
        string type = Str(o["Type"]);
        switch (type)
        {
            case "Setting":
                if (absent.Contains(Str(o["Setting"]))) { constant = false; return null; }
                return o;
            case "True":
            case "False":
                return o;   // a constant written as such stays as written (a placeholder's False, say)
            case "Not":
            {
                var inner = o["Condition"] ?? throw new UpdateException(UpdateProblem.BadManifest, "Not without a Condition");
                var p = Prune(inner, absent, out var k);
                if (k is bool b) { constant = !b; return null; }
                if (ReferenceEquals(p, inner)) return o;
                var copy = CopyWithout(o, "Condition");
                copy["Condition"] = p!.DeepClone();
                return Reorder(o, copy);
            }
            case "And":
            case "Or":
            {
                bool isAnd = type == "And";
                var kids = (o["Conditions"] as JsonArray)?.ToList() ?? [];
                var kept = new List<JsonNode>();
                bool changed = false;
                foreach (var kid in kids)
                {
                    var p = Prune(kid!, absent, out var k);
                    if (!ReferenceEquals(p, kid)) changed = true;
                    if (k is bool b)
                    {
                        if (b != isAnd) { constant = b; return null; }   // FALSE in And / TRUE in Or decides it
                        continue;                                          // the neutral element: dropped
                    }
                    kept.Add(p!);
                }
                if (kept.Count == 0 && kids.Count > 0) { constant = isAnd; return null; }
                if (!changed) return o;
                var copy = CopyWithout(o, "Conditions");
                copy["Conditions"] = new JsonArray(kept.Select(k => k.DeepClone()).ToArray());
                return Reorder(o, copy);
            }
            default:
                throw new UpdateException(UpdateProblem.BadManifest, $"unknown Condition type {type}");
        }
    }

    /// <summary>Every option Id the Condition names.</summary>
    public static IEnumerable<string> Refs(JsonNode? c)
    {
        if (c is not JsonObject o) yield break;
        switch (Str(o["Type"]))
        {
            case "Setting":
                yield return Str(o["Setting"]);
                break;
            case "Not":
                foreach (var r in Refs(o["Condition"])) yield return r;
                break;
            case "And":
            case "Or":
                foreach (var kid in o["Conditions"] as JsonArray ?? [])
                    foreach (var r in Refs(kid)) yield return r;
                break;
        }
    }

    /// <summary>
    /// Whether a Condition holds for the selected option Ids (any case): Setting, And, Or, Not, True and False. Anything
    /// else, a malformed node or deeper than 32 is false (an effect try then leaves that group out). A null condition holds.
    /// </summary>
    public static bool Evaluate(JsonNode? c, IReadOnlySet<string> selected, int depth = 0)
    {
        if (c == null) return true;
        if (depth > 32 || c is not JsonObject o) return false;
        switch (Str(o["Type"]))
        {
            case "True": return true;
            case "False": return false;
            case "Setting": return Str(o["Setting"]) is { Length: > 0 } s && selected.Contains(s);
            case "Not": return o["Condition"] is JsonObject inner && !Evaluate(inner, selected, depth + 1) && Valid2(inner, depth + 1);
            case "And":
                return o["Conditions"] is JsonArray all && all.All(k => k is JsonObject && Evaluate(k, selected, depth + 1));
            case "Or":
                return o["Conditions"] is JsonArray any && any.Any(k => k is JsonObject && Evaluate(k, selected, depth + 1));
            default: return false;
        }
    }

    // Not(x) of an x that can't be read is false too, not true: unreadable never selects a group.
    private static bool Valid2(JsonNode? c, int depth)
    {
        if (depth > 32 || c is not JsonObject o) return false;
        return Str(o["Type"]) switch
        {
            "True" or "False" => true,
            "Setting" => Str(o["Setting"]).Length > 0,
            "Not" => Valid2(o["Condition"], depth + 1),
            "And" or "Or" => o["Conditions"] is JsonArray a && a.All(k => Valid2(k, depth + 1)),
            _ => false,
        };
    }

    /// <summary>True when every node is Setting, And, Or or Not.</summary>
    public static bool Valid(JsonNode? c, int depth = 0)
    {
        if (depth > 48 || c is not JsonObject o) return false;
        return Str(o["Type"]) switch
        {
            "Setting" => o["Setting"] is JsonValue v && v.TryGetValue(out string? s) && UpdateFormats.IsGuid(s),
            "Not" => Valid(o["Condition"], depth + 1),
            "And" or "Or" => o["Conditions"] is JsonArray a && a.All(k => Valid(k, depth + 1)),
            _ => false,
        };
    }

    /// <summary>
    /// The group as prune_groups leaves it: the same object when its Condition is untouched, a copy with the simplified
    /// Condition, a copy without one when it became TRUE, or null when it became FALSE (the group is dropped).
    /// </summary>
    public static JsonObject? PruneGroup(JsonObject g, IReadOnlySet<string> absent)
    {
        if (g["Condition"] is not { } cond) return g;
        var p = Prune(cond, absent, out var constant);
        if (constant == false) return null;
        if (constant == true) return CopyWithout(g, "Condition");
        if (ReferenceEquals(p, cond)) return g;
        var copy = (JsonObject)g.DeepClone();
        copy["Condition"] = p!.DeepClone();
        return copy;
    }

    /// <summary>
    /// True when <paramref name="c"/> is <c>Setting(optionId)</c>, or a top-level And with <c>Setting(optionId)</c> as a
    /// direct child: the group can't apply unless that option is chosen.
    /// </summary>
    public static bool GatedAtRoot(JsonNode? c, string optionId)
    {
        if (c is not JsonObject o) return false;
        if (IsSetting(o, optionId)) return true;
        return Str(o["Type"]) == "And" && (o["Conditions"] as JsonArray ?? []).OfType<JsonObject>().Any(k => IsSetting(k, optionId));
    }

    private static bool IsSetting(JsonObject o, string optionId) =>
        Str(o["Type"]) == "Setting" && string.Equals(Str(o["Setting"]), optionId, StringComparison.OrdinalIgnoreCase);

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : "";

    private static JsonObject CopyWithout(JsonObject o, string key)
    {
        var copy = new JsonObject();
        foreach (var (k, v) in o)
            if (k != key) copy[k] = v?.DeepClone();
        return copy;
    }

    // {**cond, key: new}: the replaced key keeps its place.
    private static JsonObject Reorder(JsonObject original, JsonObject copy)
    {
        var result = new JsonObject();
        foreach (var (k, _) in original) result[k] = copy[k]?.DeepClone();
        foreach (var (k, v) in copy) if (!result.ContainsKey(k)) result[k] = v?.DeepClone();
        return result;
    }
}
