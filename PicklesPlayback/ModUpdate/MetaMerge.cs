using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PicklesPlayback.ModUpdate;

public enum MergeNoteKind
{
    /// <summary>The player and Pickles both changed it: the player's version stays.</summary>
    KeptYourChange,
    /// <summary>The player deleted it and Pickles changed it: it stays deleted.</summary>
    StayedDeleted,
    /// <summary>Pickles removed it, but the player had changed or added to it: the player's part stays.</summary>
    KeptRemoved,
    /// <summary>A new item from Pickles had the name of one of the player's: Pickles' one was renamed.</summary>
    Renamed,
}

public sealed record MergeNote(MergeNoteKind Kind, string What);

public sealed record MergeResult(JsonObject Merged, IReadOnlyList<MergeNote> Notes);

/// <summary>
/// The three-way merge of meta.json: base (the release the player has), local (their disk copy, maybe edited with the
/// Playlist Editor) and upstream (the new release). Groups and options are matched by Id, Files and FileSwaps per game
/// path, everything else as whole values, all compared through <see cref="MetaNormalizer"/>. What the player added
/// stays; what they deleted stays deleted; where both changed the same thing the player's version wins and is noted.
/// docs/design/mod-update.md has the full rules.
/// </summary>
public static class MetaMerge
{
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal) { "Single", "Multi" };

    public static MergeResult Merge(JsonObject baseMeta, JsonObject local, JsonObject upstream, string identifier, string upstreamVersion)
    {
        foreach (var m in new[] { baseMeta, local, upstream })
        {
            if (m["Groups"] is not JsonArray groups) throw new UpdateException(UpdateProblem.Unsupported, "meta.json has no Groups");
            foreach (var g in groups)
            {
                string type = (g as JsonObject)?["Type"]?.GetValue<string>() ?? "";
                if (!SupportedTypes.Contains(type)) throw new UpdateException(UpdateProblem.Unsupported, $"group type {type}");
            }
        }
        if (!SameId(local["Identifier"], identifier) || !SameId(upstream["Identifier"], identifier))
            throw new UpdateException(UpdateProblem.WrongMod);
        foreach (var value in FilesValues(upstream))
            if (!ModPaths.SafeRelative(value)) throw new UpdateException(UpdateProblem.UnsafePath, "unsafe Files value upstream");

        var flagged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        local = PrunedAsBase(baseMeta, local, flagged);
        var ctx = new Ctx(upstreamVersion);
        var merged = MergeFields(baseMeta, local, upstream, ctx, "", skip: ["Groups", "DefaultData"]);
        if (baseMeta.ContainsKey("DefaultData") || local.ContainsKey("DefaultData") || upstream.ContainsKey("DefaultData"))
        {
            var dd = MergeItem(baseMeta["DefaultData"] as JsonObject, local["DefaultData"] as JsonObject, upstream["DefaultData"] as JsonObject,
                               ctx, "Default", option: true, name: "Default");
            if (dd != null) merged["DefaultData"] = dd;
        }
        merged["Groups"] = MergeList((JsonArray)baseMeta["Groups"]!, (JsonArray)local["Groups"]!, (JsonArray)upstream["Groups"]!, ctx, null);
        Reprune(merged, flagged, OptionIds(baseMeta).Concat(OptionIds(upstream)).ToHashSet(StringComparer.OrdinalIgnoreCase));
        return new MergeResult(merged, ctx.Notes);
    }

    /// <summary>
    /// A slim install (or one with effects added from the catalogue) holds helper groups pruned for the options it lacks,
    /// as Pickles' splitter writes them. Such a group is still Pickles' own, not the player's change: when it equals the
    /// release's group pruned the same way, it is compared as the release's group (so upstream changes reach it) and
    /// pruned again after the merge (<paramref name="flagged"/>).
    /// </summary>
    private static JsonObject PrunedAsBase(JsonObject baseMeta, JsonObject local, HashSet<string> flagged)
    {
        var baseById = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in (baseMeta["Groups"] as JsonArray ?? []).OfType<JsonObject>())
            if (g["Id"] is JsonValue v && v.TryGetValue(out string? id) && id.Length > 0 && g["Condition"] != null) baseById.TryAdd(id, g);
        if (baseById.Count == 0) return local;
        var localOptions = OptionIds(local);
        var known = OptionIds(baseMeta);
        JsonObject? copy = null;
        var groups = local["Groups"] as JsonArray ?? [];
        for (int i = 0; i < groups.Count; i++)
        {
            if (groups[i] is not JsonObject g || g["Id"] is not JsonValue v || !v.TryGetValue(out string? id) || !baseById.TryGetValue(id, out var b)) continue;
            if (MetaNormalizer.Same(g, b)) continue;
            JsonObject? pruned;
            try
            {
                var absent = Conditions.Refs(b["Condition"]).Where(r => known.Contains(r) && !localOptions.Contains(r))
                                       .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (absent.Count == 0) continue;
                pruned = Conditions.PruneGroup(b, absent);
            }
            catch (UpdateException) { continue; }
            if (pruned == null || !MetaNormalizer.Same(g, pruned)) continue;
            copy ??= (JsonObject)local.DeepClone();
            ((JsonArray)copy["Groups"]!)[i] = b.DeepClone();
            flagged.Add(id);
        }
        return copy ?? local;
    }

    /// <summary>The flagged groups pruned for the options the merged meta lacks; one whose Condition can't hold is dropped.</summary>
    private static void Reprune(JsonObject merged, HashSet<string> flagged, HashSet<string> known)
    {
        if (flagged.Count == 0 || merged["Groups"] is not JsonArray groups) return;
        var options = OptionIds(merged);
        for (int i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] is not JsonObject g || g["Id"] is not JsonValue v || !v.TryGetValue(out string? id) || !flagged.Contains(id) || g["Condition"] == null) continue;
            try
            {
                var absent = Conditions.Refs(g["Condition"]).Where(r => known.Contains(r) && !options.Contains(r))
                                       .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var p = Conditions.PruneGroup(g, absent);
                if (p == null) groups.RemoveAt(i);
                else if (!ReferenceEquals(p, g)) groups[i] = p;
            }
            catch (UpdateException) { }
        }
    }

    private static HashSet<string> OptionIds(JsonObject meta) =>
        (meta["Groups"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(g => (g["Options"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(o => o["Id"] is JsonValue v && v.TryGetValue(out string? s) ? s : "").Where(s => s.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every Files value in the meta (options and DefaultData).</summary>
    public static IEnumerable<string> FilesValues(JsonObject meta) => FilesEntries(meta).Select(f => f.File);

    /// <summary>Every Files entry in the meta: the game path and the mod's file for it.</summary>
    public static IEnumerable<(string Game, string File)> FilesEntries(JsonObject meta)
    {
        IEnumerable<JsonObject> options = (meta["Groups"] as JsonArray ?? [])
            .OfType<JsonObject>().SelectMany(g => (g["Options"] as JsonArray ?? []).OfType<JsonObject>());
        if (meta["DefaultData"] is JsonObject dd) options = options.Append(dd);
        foreach (var o in options)
            if (o["Files"] is JsonObject files)
                foreach (var (game, v) in files)
                    if (v is JsonValue jv && jv.TryGetValue(out string? s)) yield return (game, s);
    }

    private static bool SameId(JsonNode? node, string id) =>
        node is JsonValue v && v.TryGetValue(out string? s) && string.Equals(s, id, StringComparison.OrdinalIgnoreCase);

    private sealed class Ctx(string version)
    {
        public readonly string Version = version;
        public readonly List<MergeNote> Notes = [];
        public void Note(MergeNoteKind kind, string what) => Notes.Add(new MergeNote(kind, what));
    }

    private static string Name(JsonNode? item) => item is JsonObject o && o["Name"] is JsonValue v && v.TryGetValue(out string? s) ? s : "";

    private static string Key(JsonNode? item)
    {
        if (item is JsonObject o && o["Id"] is JsonValue v && v.TryGetValue(out string? id) && id.Length > 0) return id.ToLowerInvariant();
        return "#name:" + Name(item);
    }

    private static JsonNode? Clone(JsonNode? n) => n?.DeepClone();

    private static bool Has(JsonObject? o, string key)
    {
        if (o == null || !o.TryGetPropertyValue(key, out var v)) return false;
        return !(key == "Description" && v is JsonValue jv && jv.TryGetValue(out string? s) && s.Length == 0);
    }

    /// <summary>Three-way merge of plain fields (all keys but <paramref name="skip"/>), upstream's key order first.</summary>
    private static JsonObject MergeFields(JsonObject? b, JsonObject? l, JsonObject? u, Ctx ctx, string label, string[] skip)
    {
        var result = new JsonObject();
        var keys = new List<string>();
        foreach (var o in new[] { u, l, b })
            if (o != null)
                foreach (var (k, _) in o)
                    if (!keys.Contains(k) && !skip.Contains(k)) keys.Add(k);
        foreach (var k in keys)
        {
            bool bh = Has(b, k), lh = Has(l, k), uh = Has(u, k);
            JsonNode? bv = bh ? b![k] : null, lv = lh ? l![k] : null, uv = uh ? u![k] : null;
            bool sameLB = lh == bh && (!lh || MetaNormalizer.Same(lv, bv));
            bool sameUB = uh == bh && (!uh || MetaNormalizer.Same(uv, bv));
            (bool has, JsonNode? val) pick;
            if (sameLB) pick = (uh, uv);
            else if (sameUB || (lh == uh && (!lh || MetaNormalizer.Same(lv, uv)))) pick = (lh, lv);
            else
            {
                ctx.Note(MergeNoteKind.KeptYourChange, label.Length > 0 ? $"{label} ({k})" : k);
                pick = (lh, lv);
            }
            if (pick.has) result[k] = Clone(pick.val);
            else if (k == "Description" && (l?.ContainsKey(k) == true || u?.ContainsKey(k) == true)) result[k] = "";
        }
        return result;
    }

    /// <summary>Files / FileSwaps: per game path, keys and values compared case- and slash-insensitively.</summary>
    private static JsonObject? MergeDict(JsonObject? b, JsonObject? l, JsonObject? u, Ctx ctx, string label)
    {
        static Dictionary<string, (string Key, JsonNode? Value)> Map(JsonObject? o)
        {
            var map = new Dictionary<string, (string, JsonNode?)>(StringComparer.Ordinal);
            if (o != null) foreach (var (k, v) in o) map.TryAdd(MetaNormalizer.FoldPath(k), (k, v));
            return map;
        }
        var bm = Map(b); var lm = Map(l); var um = Map(u);
        var order = new List<string>();
        foreach (var m in new[] { um, lm }) foreach (var k in m.Keys) if (!order.Contains(k)) order.Add(k);
        var result = new JsonObject();
        foreach (var k in order)
        {
            bool bh = bm.TryGetValue(k, out var bv), lh = lm.TryGetValue(k, out var lv), uh = um.TryGetValue(k, out var uv);
            bool sameLB = lh == bh && (!lh || MetaNormalizer.Same(Wrap(lv.Value), Wrap(bv.Value)));
            bool sameUB = uh == bh && (!uh || MetaNormalizer.Same(Wrap(uv.Value), Wrap(bv.Value)));
            (bool has, string? key, JsonNode? val) pick;
            if (sameLB) pick = (uh, uv.Key, uv.Value);
            else if (sameUB || (lh == uh && (!lh || MetaNormalizer.Same(Wrap(lv.Value), Wrap(uv.Value))))) pick = (lh, lv.Key, lv.Value);
            else
            {
                ctx.Note(MergeNoteKind.KeptYourChange, $"{label} ({lv.Key ?? uv.Key})");
                pick = (lh, lv.Key, lv.Value);
            }
            if (pick.has && pick.key != null) result[pick.key] = Clone(pick.val);
        }
        return result;
    }

    // Folded comparison of a Files value: wrap it so the normalizer treats it as a path.
    private static JsonNode Wrap(JsonNode? v) => new JsonObject { ["Files"] = new JsonObject { ["k"] = Clone(v) } };

    /// <summary>One group, option or DefaultData present in all three (or base + local when upstream removed it).</summary>
    private static JsonObject? MergeItem(JsonObject? b, JsonObject? l, JsonObject? u, Ctx ctx, string label, bool option, string name)
    {
        if (l == null) return u == null ? null : (JsonObject)Clone(u)!;
        if (u == null && b == null) return (JsonObject)Clone(l)!;
        if (u == null && b != null && !option)
        {
            // Pickles removed a group the player changed or added to: keep their part.
            var opts = MergeList((JsonArray?)b["Options"] ?? [], (JsonArray?)l["Options"] ?? [], [], ctx, name);
            if (opts.Count == 0 && MetaNormalizer.Same(Without(l, "Options"), Without(b, "Options"))) return null;
            var kept = MergeFields(b, l, l, ctx, label, skip: ["Options", "DefaultSettings"]);
            kept["Options"] = opts;
            RemapDefault(kept, l, opts);
            ctx.Note(MergeNoteKind.KeptRemoved, name);
            return kept;
        }
        var skip = option ? new[] { "Files", "FileSwaps" } : new[] { "Options", "DefaultSettings" };
        var result = MergeFields(b, l, u, ctx, label, skip);
        if (option)
        {
            foreach (var dict in new[] { "Files", "FileSwaps" })
                if (Has(b, dict) || Has(l, dict) || Has(u, dict))
                    result[dict] = MergeDict(b?[dict] as JsonObject, l[dict] as JsonObject, u?[dict] as JsonObject, ctx, label);
        }
        else
        {
            var opts = MergeList((JsonArray?)b?["Options"] ?? [], (JsonArray?)l["Options"] ?? [], (JsonArray?)u?["Options"] ?? [], ctx, name);
            result["Options"] = opts;
            MergeDefault(result, b, l, u, opts);
        }
        return result;
    }

    private static JsonObject Without(JsonObject o, string key)
    {
        var c = (JsonObject)o.DeepClone();
        c.Remove(key);
        return c;
    }

    /// <summary>Groups (group == null) or one group's options, matched by Id (by name only for Id-less items).</summary>
    private static JsonArray MergeList(JsonArray b, JsonArray l, JsonArray u, Ctx ctx, string? group)
    {
        static (List<string> Order, Dictionary<string, JsonObject> Map) Index(JsonArray a)
        {
            var order = new List<string>();
            var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var n in a)
            {
                if (n is not JsonObject o) continue;
                string key = Key(o);
                // a repeated Id or Id-less name: still its own item, never dropped
                for (int i = 2; map.ContainsKey(key); i++) key = Key(o) + "\u0001" + i;
                map[key] = o;
                order.Add(key);
            }
            return (order, map);
        }
        var (bo, bm) = Index(b);
        var (lo, lm) = Index(l);
        var (uo, um) = Index(u);
        bool option = group != null;
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var key in uo.Concat(lo).Concat(bo).Distinct())
        {
            bm.TryGetValue(key, out var bi); lm.TryGetValue(key, out var li); um.TryGetValue(key, out var ui);
            string name = Name(li ?? ui ?? bi);
            string label = option ? $"{group} / {name}" : name;
            JsonObject? merged;
            if (bi != null && li == null)
            {
                if (ui != null && !MetaNormalizer.Same(ui, bi)) ctx.Note(MergeNoteKind.StayedDeleted, label);
                continue;
            }
            if (bi != null && ui == null && li != null)
            {
                if (MetaNormalizer.Same(li, bi)) continue;
                if (option) { ctx.Note(MergeNoteKind.KeptRemoved, label); merged = (JsonObject)Clone(li)!; }
                else merged = MergeItem(bi, li, null, ctx, label, option, name);
            }
            else if (bi == null && li != null && ui != null)
            {
                if (!MetaNormalizer.Same(li, ui)) ctx.Note(MergeNoteKind.KeptYourChange, label);
                merged = (JsonObject)Clone(li)!;
            }
            else merged = MergeItem(bi, li, ui, ctx, label, option, name);
            if (merged != null) result[key] = merged;
        }

        // Order: Pickles' order when the player never reordered her items, else the player's.
        var kept = result.Keys.ToHashSet(StringComparer.Ordinal);
        var localBase = lo.Where(bm.ContainsKey).Where(kept.Contains).ToList();
        var baseOrder = bo.Where(lm.ContainsKey).Where(kept.Contains).ToList();
        var order = localBase.SequenceEqual(baseOrder) ? Interleave(uo, lo, kept) : Interleave(lo, uo, kept);

        // Name clashes: the player's item keeps its name, Pickles' new one gets "(version)".
        var taken = new HashSet<string>(order.Where(lm.ContainsKey).Select(k => Name(result[k])), StringComparer.OrdinalIgnoreCase);
        foreach (var k in order.Where(k => !lm.ContainsKey(k)))
        {
            string name = Name(result[k]);
            if (!taken.Contains(name)) { taken.Add(name); continue; }
            string renamed = $"{name} ({ctx.Version})";
            for (int n = 2; taken.Contains(renamed); n++) renamed = $"{name} ({ctx.Version}, {n})";
            result[k]["Name"] = renamed;
            taken.Add(renamed);
            ctx.Note(MergeNoteKind.Renamed, option ? $"{group} / {name} → {renamed}" : $"{name} → {renamed}");
        }
        var array = new JsonArray();
        foreach (var k in order) array.Add(result[k]);
        return array;
    }

    /// <summary><paramref name="primary"/>'s order; items only in <paramref name="secondary"/> go after their nearest preceding sibling there.</summary>
    private static List<string> Interleave(List<string> primary, List<string> secondary, HashSet<string> keep)
    {
        var result = primary.Where(keep.Contains).Distinct().ToList();
        for (int i = 0; i < secondary.Count; i++)
        {
            string k = secondary[i];
            if (!keep.Contains(k) || result.Contains(k)) continue;
            int at = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                int idx = result.IndexOf(secondary[j]);
                if (idx >= 0) { at = idx + 1; break; }
            }
            result.Insert(at, k);
        }
        foreach (var k in keep) if (!result.Contains(k)) result.Add(k);
        return result;
    }

    private static string Type(JsonObject? g) => g?["Type"]?.GetValue<string>() ?? "Single";

    /// <summary>The option keys a group's DefaultSettings selects (Single: an index, Multi: a bitmask).</summary>
    private static SortedSet<string>? DefaultKeys(JsonObject? g)
    {
        if (g == null || MetaNormalizer.Long(g["DefaultSettings"]) is not long setting) return null;
        var opts = (g["Options"] as JsonArray ?? []).OfType<JsonObject>().Select(Key).ToList();
        var set = new SortedSet<string>(StringComparer.Ordinal);
        if (Type(g) == "Multi") { for (int i = 0; i < opts.Count && i < 63; i++) if ((setting & (1L << i)) != 0) set.Add(opts[i]); }
        else if (setting >= 0 && setting < opts.Count) set.Add(opts[(int)setting]);
        return set;
    }

    private static void MergeDefault(JsonObject merged, JsonObject? b, JsonObject l, JsonObject? u, JsonArray opts)
    {
        var bs = DefaultKeys(b); var ls = DefaultKeys(l); var us = DefaultKeys(u);
        string? Str(SortedSet<string>? s) => s == null ? null : string.Join("|", s);
        SortedSet<string>? pick = Str(ls) == Str(bs) ? us : ls;
        if (pick == null) { merged.Remove("DefaultSettings"); return; }
        merged["DefaultSettings"] = ToSetting(merged, pick, opts);
    }

    private static void RemapDefault(JsonObject merged, JsonObject l, JsonArray opts)
    {
        var ls = DefaultKeys(l);
        if (ls == null) return;
        merged["DefaultSettings"] = ToSetting(merged, ls, opts);
    }

    private static JsonNode ToSetting(JsonObject group, SortedSet<string> keys, JsonArray opts)
    {
        var order = opts.OfType<JsonObject>().Select(Key).ToList();
        if (Type(group) == "Multi")
        {
            long mask = 0;
            for (int i = 0; i < order.Count && i < 63; i++) if (keys.Contains(order[i])) mask |= 1L << i;
            return JsonValue.Create(mask);
        }
        int idx = keys.Count == 0 ? -1 : order.IndexOf(keys.First());
        return JsonValue.Create(Math.Max(idx, 0));
    }
}
