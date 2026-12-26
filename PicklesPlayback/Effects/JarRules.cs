using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>
/// The rules an event jar must keep before Cue-cumber adds it ("What Cue-cumber accepts" in Pickles'
/// tools/v6-split/EVENT_FRAMEWORK.md). They are checked on the manifest, before anything is downloaded, and never read
/// the disk. A jar that breaks one is refused and the mod is left as it is.
/// </summary>
public static class JarRules
{
    public const string JarMenuGroupId = CatalogueFormat.JarMenuGroupId;

    /// <summary>J1–J6 on <paramref name="m"/> against the player's meta (<paramref name="local"/>) and release.</summary>
    /// <param name="releaseFiles">The release's file path keys (<see cref="ModPaths.Norm"/>).</param>
    public static (EffectRefusal Refusal, UpdateProblem Problem, string? Rule) Check(JsonObject local, JsonObject releaseBase,
        IReadOnlyCollection<string> releaseFiles, EffectManifest m)
    {
        var groups = MetaIndex.Groups(local);
        int jarMenu = groups.FindIndex(g => MetaIndex.SameId(g, JarMenuGroupId));
        if (jarMenu < 0) return (EffectRefusal.NeedsMenus, UpdateProblem.None, "framework");
        if (!string.Equals(m.GroupId, JarMenuGroupId, StringComparison.OrdinalIgnoreCase)) return (EffectRefusal.None, UpdateProblem.BadManifest, "J5");

        var package = m.AllHelpers.ToList();
        var packageGroupIds = package.Select(h => h.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packageOptionIds = package.SelectMany(h => MetaIndex.OptionIds(h.Value)).Append(m.OptionId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // J2: Single or Multi only (checked when the manifest is parsed; repeated here for manifests built in tests)
        foreach (var h in package)
            if ((string?)h.Value["Type"] is not ("Single" or "Multi")) return (EffectRefusal.None, UpdateProblem.BadManifest, "J2");

        // J5: complete manifest, files under the asset root
        if (string.IsNullOrEmpty(m.AssetRoot) || !ModPaths.SafeRelative(m.AssetRoot, upstream: true)) return (EffectRefusal.None, UpdateProblem.BadManifest, "J5");
        foreach (var f in m.Files)
            if (!UnderAssetRoot(f.Path, m.AssetRoot)) return (EffectRefusal.None, UpdateProblem.BadManifest, "J5");
        foreach (var o in package.SelectMany(h => MetaIndex.Options(h.Value)).Append(m.Option))
            foreach (var v in MetaIndex.FilesValues(o))
                if (!UnderAssetRoot(v, m.AssetRoot)) return (EffectRefusal.None, UpdateProblem.BadManifest, "J5");
        foreach (var h in package)
            if (!h.PackagedRefs.Contains(m.OptionId, StringComparer.OrdinalIgnoreCase)) return (EffectRefusal.None, UpdateProblem.BadManifest, "J5");

        // J4: nothing shared with the base
        if (m.SharedHelpers.Count > 0) return (EffectRefusal.ChangesBase, UpdateProblem.None, "J4");
        var existingIds = MetaIndex.AllIds(local).Concat(MetaIndex.AllIds(releaseBase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (existingIds.Contains(m.OptionId) || packageGroupIds.Any(existingIds.Contains)
            || package.SelectMany(h => MetaIndex.OptionIds(h.Value)).Any(existingIds.Contains))
            return (EffectRefusal.ChangesBase, UpdateProblem.None, "J4");
        var localFiles = MetaMerge.FilesValues(local).Select(ModPaths.Norm).ToHashSet(StringComparer.Ordinal);
        var release = releaseFiles.ToHashSet(StringComparer.Ordinal);
        foreach (var f in m.Files)
            if (release.Contains(f.Key) || localFiles.Contains(f.Key)) return (EffectRefusal.ChangesBase, UpdateProblem.None, "J4");
        // a folder worked out from the files (no assetRoot published) must be the jar's own: nothing of the release or
        // of the player's menus may already sit in it, or a jar under, say, chara/ would pass J5
        if (m.AssetRootDerived && (release.Any(k => UnderAssetRoot(k, m.AssetRoot!)) || localFiles.Any(k => UnderAssetRoot(k, m.AssetRoot!))))
            return (EffectRefusal.ChangesBase, UpdateProblem.None, "J4");

        // J3: after the jar menu, so adding a jar never shifts a menu players already use
        foreach (var h in package)
            if (Math.Min(h.Index, groups.Count) <= jarMenu) return (EffectRefusal.ChangesBase, UpdateProblem.None, "J3");

        // J1: every group with content is gated on the jar at its root
        foreach (var h in package)
            if (MetaIndex.HasContent(h.Value) && !Conditions.GatedAtRoot(h.Value["Condition"], m.OptionId))
                return (EffectRefusal.EventNotGated, UpdateProblem.None, "J1");

        // J6: no base group names the jar or its groups
        foreach (var g in groups)
        {
            if (packageGroupIds.Contains(MetaIndex.Id(g))) continue;
            if (Conditions.Refs(g["Condition"]).Any(packageOptionIds.Contains)) return (EffectRefusal.ChangesBase, UpdateProblem.None, "J6");
            if (MetaIndex.Text(g["ParentSetting"]) is { Length: > 0 } ps && (packageOptionIds.Contains(ps) || packageGroupIds.Contains(ps)))
                return (EffectRefusal.ChangesBase, UpdateProblem.None, "J6");
        }

        // J5: every reference resolves within the player's meta plus the jar
        var resolvable = MetaIndex.AllIds(local).Concat(packageGroupIds).Concat(packageOptionIds).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var h in package)
        {
            if (Conditions.Refs(h.Value["Condition"]).Any(r => !resolvable.Contains(r))) return (EffectRefusal.NeedsMenus, UpdateProblem.None, "J5");
            if (MetaIndex.Text(h.Value["ParentSetting"]) is { Length: > 0 } ps && !resolvable.Contains(ps)) return (EffectRefusal.NeedsMenus, UpdateProblem.None, "J5");
        }
        return (EffectRefusal.None, UpdateProblem.None, null);
    }

    /// <summary>True when <paramref name="path"/> is inside the folder <paramref name="assetRoot"/> (whole segments, case ignored).</summary>
    public static bool UnderAssetRoot(string path, string assetRoot)
    {
        string p = path.Replace('\\', '/'), root = assetRoot.Replace('\\', '/').TrimEnd('/') + "/";
        return root.Length > 1 && p.StartsWith(root, StringComparison.OrdinalIgnoreCase) && p.Length > root.Length;
    }
}

/// <summary>Reading meta.json groups and options by Id.</summary>
public static class MetaIndex
{
    public static List<JsonObject> Groups(JsonObject meta) => (meta["Groups"] as JsonArray ?? []).OfType<JsonObject>().ToList();

    public static IEnumerable<JsonObject> Options(JsonObject group) => (group["Options"] as JsonArray ?? []).OfType<JsonObject>();

    public static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : "";

    public static string Id(JsonObject o) => Text(o["Id"]).ToLowerInvariant();

    public static bool SameId(JsonObject o, string id) => string.Equals(Text(o["Id"]), id, StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<string> OptionIds(JsonObject group) => Options(group).Select(Id).Where(i => i.Length > 0);

    /// <summary>Every option Id in the meta.</summary>
    public static HashSet<string> AllOptionIds(JsonObject meta) =>
        Groups(meta).SelectMany(OptionIds).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every group and option Id in the meta.</summary>
    public static IEnumerable<string> AllIds(JsonObject meta) =>
        Groups(meta).SelectMany(g => OptionIds(g).Prepend(Id(g))).Where(i => i.Length > 0);

    public static IEnumerable<string> FilesValues(JsonObject option) =>
        option["Files"] is JsonObject files ? files.Select(kv => Text(kv.Value)).Where(s => s.Length > 0) : [];

    /// <summary>True when any option of the group changes something: Files, FileSwaps or Manipulations.</summary>
    public static bool HasContent(JsonObject group) =>
        Options(group).Any(o => o["Files"] is JsonObject { Count: > 0 } || o["FileSwaps"] is JsonObject { Count: > 0 }
                                || o["Manipulations"] is JsonArray { Count: > 0 });

    /// <summary>The group with that Id. Scans the whole meta: for a lookup per group, use <see cref="ById"/>.</summary>
    public static JsonObject? Find(JsonObject meta, string groupId) => Groups(meta).FirstOrDefault(g => SameId(g, groupId));

    /// <summary>Every group by Id (any case); the first one of an Id counts, as with <see cref="Find"/>.</summary>
    public static Dictionary<string, JsonObject> ById(JsonObject meta)
    {
        var map = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in Groups(meta)) map.TryAdd(Id(g), g);
        return map;
    }
}
