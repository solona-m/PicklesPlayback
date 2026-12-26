using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>Why an effect can't be added or removed. Each has a <c>Strings.Effects.Refusal*</c> text.</summary>
public enum EffectRefusal
{
    None,
    /// <summary>The mod lacks a menu the package needs (for a jar: the event framework).</summary>
    NeedsMenus,
    /// <summary>Adding it would change something already in the mod.</summary>
    ChangesBase,
    /// <summary>A helper group the effect shares differs from Pickles' release (the player or a tool changed it).</summary>
    HelperEdited,
    /// <summary>A jar group with content isn't switched by the jar.</summary>
    EventNotGated,
    /// <summary>The menu already has an option with that name.</summary>
    NameClash,
    /// <summary>The package was split from another release than the player's.</summary>
    VersionMismatch,
    /// <summary>The copy carries an event the catalogue doesn't publish (a hand-made event copy).</summary>
    ManualEventCopy,
    NoMod,
    SeveralCopies,
    /// <summary>Uninstall of something Cue-cumber didn't add to this copy.</summary>
    NotRecorded,
    /// <summary>It's part of the player's DJ mod release: no Add, no Uninstall.</summary>
    PartOfMod,
    /// <summary>The updater hasn't matched the copy to a release yet (no check has run, or none matched).</summary>
    NotMatched,
    /// <summary>A helper group kept at an uninstall because the player changed it no longer fits the effect.</summary>
    HelperKept,
}

/// <summary>The option and groups a package leaves in meta.json, as <see cref="EffectMerge.Install"/> writes them.</summary>
public sealed record ExpectedPackage(JsonObject Option, IReadOnlyList<JsonObject> Groups);

/// <summary>A helper group as Cue-cumber wrote it: its canonical hash, and the one without Condition and ParentSetting.</summary>
public readonly record struct HelperHash(string Whole, string Bare)
{
    public static HelperHash Of(JsonObject group)
    {
        var bare = (JsonObject)group.DeepClone();
        bare.Remove("Condition");
        bare.Remove("ParentSetting");
        return new HelperHash(Sha(group), Sha(bare));
    }

    private static string Sha(JsonObject o) => UpdateFormats.Sha256(System.Text.Encoding.UTF8.GetBytes(MetaNormalizer.Canon(o)));
}

/// <summary>A helper group the player changed, left in the mod (hidden) when its effect was uninstalled.</summary>
public sealed record KeptHelper(string Id, string Name);

/// <summary>The merged meta.json, or why there is none.</summary>
public sealed record EffectMergeResult(JsonObject? Meta, EffectRefusal Refusal, IReadOnlyList<string> InsertedHelpers, bool InsertedOption,
                                       UpdateProblem Problem = UpdateProblem.None, string? Detail = null)
{
    /// <summary>Install: the package's helpers as Pickles has them, for telling the player's changes later.</summary>
    public IReadOnlyDictionary<string, HelperHash> HelperHashes { get; init; } = new Dictionary<string, HelperHash>();

    /// <summary>Uninstall: the helper groups that stayed because the player changed them.</summary>
    public IReadOnlyList<KeptHelper> KeptHelpers { get; init; } = [];

    public static EffectMergeResult Refused(EffectRefusal r, string? detail = null) => new(null, r, [], false, UpdateProblem.None, detail);

    public static EffectMergeResult Failed(UpdateProblem p, string? detail = null) => new(null, EffectRefusal.None, [], false, p, detail);

    public bool Ok => Meta != null;
}

/// <summary>What Cue-cumber recorded adding to one copy of the mod (effects.json).</summary>
public sealed record EffectRecord(string State, string Action, string Kind, bool Release, string GroupId, string CatalogueVersion,
                                  IReadOnlyList<string> Helpers, IReadOnlyDictionary<string, string> Files)
{
    public const string Pending = "pending", Done = "done", Add = "add", Remove = "remove";
    /// <summary>The copy it was added to (<see cref="CopyMarker"/>); null when unknown: trusted.</summary>
    public string? CopyId { get; init; }
    /// <summary>The effect's name when it was added; null in older records.</summary>
    public string? Name { get; init; }
    /// <summary>The package's helpers as they were written; empty in older records.</summary>
    public IReadOnlyDictionary<string, HelperHash> HelperHashes { get; init; } = new Dictionary<string, HelperHash>();
    /// <summary>
    /// The helper groups an uninstall left because the player changed them. A record with some stays as done/remove, only
    /// so that adding the effect again finds them.
    /// </summary>
    public IReadOnlyList<string> KeptHelpers { get; init; } = [];

    /// <summary>The effect is in the mod because Cue-cumber added it (never a leftover of an uninstall).</summary>
    public bool IsAdded => State == Done && Action == Add;

    public bool IsLeftover => State == Done && Action == Remove;

    public const string KindEffect = "effect", KindEvent = "event", KindGame = "game";
}

/// <summary>
/// Merges one package into the player's meta.json, and takes it out again: the C# port of <c>assemble()</c> and
/// <c>prune_groups()</c> in Pickles' splitter (dj-pickles-vfx tools/v6-split/splitlib/build.py), applied one package at
/// a time (docs/design/effect-browser.md).
/// <list type="bullet">
/// <item>A <b>release effect</b> (its option is in the player's release) takes its values from that release; the manifest
/// only says where they go and which helpers come along.</item>
/// <item><b>Added content</b> (jars, game effects) takes its values from the manifest and may never change anything the
/// mod already has.</item>
/// </list>
/// </summary>
public static class EffectMerge
{
    /// <param name="kept">Ids of helper groups an earlier uninstall left because the player changed them: used again as they are.</param>
    /// <param name="releaseFiles">The player's release files: path key → sha256.</param>
    /// <param name="catalogueIndexes">Option Id → its position in the full pack's menu, for placing options added out of order.</param>
    public static EffectMergeResult Install(JsonObject local, JsonObject releaseBase, IReadOnlyDictionary<string, string> releaseFiles,
                                            EffectManifest m, CatalogueEffect e, IReadOnlyDictionary<string, int> catalogueIndexes,
                                            IReadOnlyCollection<string>? kept = null)
    {
        try { return Merge(local, releaseBase, releaseFiles, m, e.IsJar, catalogueIndexes, kept); }
        catch (UpdateException x) { return EffectMergeResult.Failed(x.Problem, x.Detail); }
    }

    /// <summary>The jar's option and groups as <see cref="Install"/> would write them into <paramref name="local"/> (which must not hold them).</summary>
    public static ExpectedPackage? Expected(JsonObject local, JsonObject releaseBase, IReadOnlyDictionary<string, string> releaseFiles, EffectManifest m)
    {
        EffectMergeResult r;
        try { r = Merge(local, releaseBase, releaseFiles, m, jar: true, new Dictionary<string, int>()); }
        catch (UpdateException) { return null; }
        if (r.Meta == null) return null;
        var group = MetaIndex.Find(r.Meta, m.GroupId)!;
        var option = MetaIndex.Options(group).First(o => MetaIndex.SameId(o, m.OptionId));
        var ids = m.AllHelpers.Select(h => h.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new ExpectedPackage(option, MetaIndex.Groups(r.Meta).Where(g => ids.Contains(MetaIndex.Id(g))).ToList());
    }

    private static EffectMergeResult Merge(JsonObject local, JsonObject releaseBase, IReadOnlyDictionary<string, string> releaseFiles,
                                           EffectManifest m, bool jar, IReadOnlyDictionary<string, int> catalogueIndexes,
                                           IReadOnlyCollection<string>? kept = null)
    {
        var keptIds = (kept ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // what the package is checked against: the groups its own earlier uninstall left aren't somebody else's
        var others = local;
        if (MetaIndex.Groups(local).Any(g => keptIds.Contains(MetaIndex.Id(g))))
        {
            others = (JsonObject)local.DeepClone();
            RemoveGroups((JsonArray)others["Groups"]!, g => keptIds.Contains(MetaIndex.Id(g)));
        }
        var releaseOptions = MetaIndex.AllOptionIds(releaseBase);
        bool release = !jar && releaseOptions.Contains(m.OptionId);

        if (jar)
        {
            var (refusal, problem, rule) = JarRules.Check(others, releaseBase, releaseFiles.Keys.ToList(), m);
            if (problem != UpdateProblem.None) return EffectMergeResult.Failed(problem, rule);
            if (refusal != EffectRefusal.None) return EffectMergeResult.Refused(refusal, rule);
        }

        var meta = (JsonObject)local.DeepClone();
        var groups = (JsonArray)(meta["Groups"] ??= new JsonArray());
        var target = MetaIndex.Find(meta, m.GroupId);
        if (target == null || MetaIndex.Text(target["Type"]) != "Single") return EffectMergeResult.Refused(EffectRefusal.NeedsMenus, "target menu");
        var targetOptions = (JsonArray)(target["Options"] ??= new JsonArray());
        if (MetaIndex.Options(target).Any(o => MetaIndex.SameId(o, m.OptionId))) return EffectMergeResult.Refused(EffectRefusal.PartOfMod);

        // the values that go in
        JsonObject option;
        var helperValues = new List<(ManifestHelper Helper, JsonObject Value)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var helpers = m.AllHelpers.Where(h => seen.Add(h.Id)).ToList();
        if (release)
        {
            var baseGroup = MetaIndex.Find(releaseBase, m.GroupId);
            var baseOption = baseGroup == null ? null : MetaIndex.Options(baseGroup).FirstOrDefault(o => MetaIndex.SameId(o, m.OptionId));
            if (baseOption == null || !MetaNormalizer.Same(baseOption, m.Option)) return EffectMergeResult.Refused(EffectRefusal.VersionMismatch, "option");
            option = (JsonObject)baseOption.DeepClone();
            foreach (var f in m.Files)
                if (!releaseFiles.TryGetValue(f.Key, out var sha) || sha != f.Sha256) return EffectMergeResult.Refused(EffectRefusal.VersionMismatch, "files");
            foreach (var h in helpers)
            {
                var bv = MetaIndex.Find(releaseBase, h.Id);
                if (bv == null || !MetaNormalizer.Same(bv, h.Value)) return EffectMergeResult.Refused(EffectRefusal.VersionMismatch, "helper");
                helperValues.Add((h, bv));
            }
        }
        else
        {
            option = (JsonObject)m.Option.DeepClone();
            var existing = MetaIndex.AllIds(others).Concat(MetaIndex.AllIds(releaseBase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (existing.Contains(m.OptionId)) return EffectMergeResult.Refused(EffectRefusal.ChangesBase, "option Id");
            foreach (var h in helpers)
            {
                if (existing.Contains(h.Id) || MetaIndex.OptionIds(h.Value).Any(existing.Contains))
                    return EffectMergeResult.Refused(EffectRefusal.ChangesBase, "helper Id");
                helperValues.Add((h, h.Value));
            }
            var localFiles = MetaMerge.FilesValues(others).Select(ModPaths.Norm).ToHashSet(StringComparer.Ordinal);
            foreach (var f in m.Files)
                if (releaseFiles.ContainsKey(f.Key) || localFiles.Contains(f.Key)) return EffectMergeResult.Refused(EffectRefusal.ChangesBase, "file path");
        }
        string name = MetaIndex.Text(option["Name"]);
        if (MetaIndex.Options(target).Any(o => string.Equals(MetaIndex.Text(o["Name"]), name, StringComparison.OrdinalIgnoreCase)))
            return EffectMergeResult.Refused(EffectRefusal.NameClash);

        var before = jar || !release ? Snapshot(others, m.GroupId) : null;

        // the option, at its place in the full pack's menu (a jar goes last), switched off
        string? defaultId = DefaultId(target);
        int at = jar ? targetOptions.Count : Position(target, releaseBase, m, catalogueIndexes);
        if (at == 0 && target["DefaultSettings"] == null && targetOptions.Count > 0) at = 1;   // the implicit default stays the first option
        targetOptions.Insert(at, option);
        PinDefault(target, defaultId);

        // the helpers: present ones replaced by Pickles' value when the player hasn't changed them, absent ones inserted
        var localOptionIds = MetaIndex.AllOptionIds(local);
        var inserted = new List<string>();
        var inserts = new List<(int Index, JsonObject Value)>();
        var touched = new List<ManifestHelper>();
        foreach (var (h, value) in helperValues)
        {
            int pos = IndexOf(groups, h.Id);
            if (pos >= 0 && keptIds.Contains(h.Id))
            {
                var mine = (JsonObject)groups[pos]!;
                if (Reuse(mine, value) is not { } again) return EffectMergeResult.Refused(EffectRefusal.HelperKept, MetaIndex.Text(mine["Name"]));
                groups[pos] = again;
            }
            else if (pos >= 0)
            {
                var present = (JsonObject)groups[pos]!;
                var absentBefore = Conditions.Refs(value["Condition"]).Where(r => releaseOptions.Contains(r) && !localOptionIds.Contains(r))
                                             .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var expected = Conditions.PruneGroup(value, absentBefore);
                if (!MetaNormalizer.Same(present, value) && (expected == null || !MetaNormalizer.Same(present, expected)))
                    // one an uninstall kept, hidden: the message says which, and that deleting it helps
                    return EffectMergeResult.Refused(MetaIndex.Text(present["Condition"]?["Type"]) == "False" ? EffectRefusal.HelperKept : EffectRefusal.HelperEdited,
                                                     MetaIndex.Text(present["Name"]));
                groups[pos] = value.DeepClone();
            }
            else
            {
                inserts.Add((h.Index, (JsonObject)value.DeepClone()));
                inserted.Add(h.Id);
            }
            touched.Add(h);
        }
        foreach (var (index, value) in inserts.OrderBy(x => x.Index))
            groups.Insert(Math.Min(index, groups.Count), value);

        // prune: options of packages that aren't here count as off
        var present2 = MetaIndex.AllOptionIds(meta);
        var absent = touched.SelectMany(h => h.PackagedRefs).Where(r => !present2.Contains(r)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packageIds = touched.Select(h => h.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        PruneGroups(groups, absent, release ? null : packageIds);
        if (release) Refresh(groups, releaseBase, releaseOptions, m.OptionId, localOptionIds, present2, packageIds);

        // every reference the new parts make must resolve
        var optionIds = MetaIndex.AllOptionIds(meta);
        var allIds = MetaIndex.AllIds(meta).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in MetaIndex.Groups(meta).Where(g => packageIds.Contains(MetaIndex.Id(g))))
        {
            // a release helper may name an option its release doesn't have (Pickles' splitter keeps those as they are)
            if (Conditions.Refs(g["Condition"]).Any(r => !optionIds.Contains(r) && (!release || releaseOptions.Contains(r))))
                return EffectMergeResult.Refused(EffectRefusal.NeedsMenus, "Condition");
            if (MetaIndex.Text(g["ParentSetting"]) is { Length: > 0 } ps && !allIds.Contains(ps)) return EffectMergeResult.Refused(EffectRefusal.NeedsMenus, "ParentSetting");
        }

        // added content may not change anything that was there
        if (before != null && !Unchanged(before, meta, m.GroupId)) return EffectMergeResult.Refused(EffectRefusal.ChangesBase, "existing group changed");
        var hashes = new Dictionary<string, HelperHash>(StringComparer.OrdinalIgnoreCase);
        foreach (var (h, value) in helperValues)   // Pickles' value, not the group in the mod: one used again stays the player's
            if (Conditions.PruneGroup(value, absent) is { } written) hashes[h.Id] = HelperHash.Of(written);
        return new EffectMergeResult(meta, EffectRefusal.None, inserted, true) { HelperHashes = hashes };
    }

    /// <summary>
    /// A helper group the player changed, switched by its effect again: the package's Condition and ParentSetting, the rest
    /// the player's. Null when it doesn't fit any more: another type, or an option the package's group has is gone.
    /// </summary>
    private static JsonObject? Reuse(JsonObject mine, JsonObject package)
    {
        if (MetaIndex.Text(mine["Type"]) != MetaIndex.Text(package["Type"])) return null;
        var have = MetaIndex.OptionIds(mine).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!MetaIndex.OptionIds(package).All(have.Contains)) return null;
        var g = (JsonObject)mine.DeepClone();
        foreach (var key in new[] { "Condition", "ParentSetting" })
            if (package[key] is { } v) g[key] = v.DeepClone();
            else g.Remove(key);
        foreach (var o in MetaIndex.Options(package))
            if (o["Condition"] is { } c && MetaIndex.Options(g).FirstOrDefault(x => MetaIndex.SameId(x, MetaIndex.Id(o))) is { } to && to["Condition"] == null)
                to["Condition"] = c.DeepClone();
        return g;
    }

    private static void RemoveGroups(JsonArray groups, Func<JsonObject, bool> which)
    {
        for (int i = groups.Count - 1; i >= 0; i--)
            if (groups[i] is JsonObject g && which(g)) groups.RemoveAt(i);
    }

    /// <summary>
    /// Takes out what <see cref="Install"/> put in, from the record: the option (the menu's default stays the same
    /// option, or goes to the first when it was this one) and, for added content, every group it brought. A release
    /// effect's helpers are pruned as the splitter would without it, so one another effect still needs stays.
    /// <para>A helper that would go but that the player changed stays, never shown (<see cref="EffectMergeResult.KeptHelpers"/>).
    /// When the option was already deleted elsewhere, the rest of the package still comes out.</para>
    /// </summary>
    public static EffectMergeResult Uninstall(JsonObject local, JsonObject releaseBase, string optionId, EffectRecord record)
    {
        if (!record.Release && MetaIndex.AllOptionIds(releaseBase).Contains(optionId)) return EffectMergeResult.Refused(EffectRefusal.PartOfMod);
        var meta = (JsonObject)local.DeepClone();
        var groups = (JsonArray)(meta["Groups"] ??= new JsonArray());
        var target = MetaIndex.Find(meta, record.GroupId);
        var options = target?["Options"] as JsonArray;
        int idx = options == null ? -1 : options.Select((o, i) => (o, i)).FirstOrDefault(x => x.o is JsonObject jo && MetaIndex.SameId(jo, optionId), (null, -1)).Item2;
        bool missing = target == null || options == null || idx < 0;   // deleted elsewhere: Penumbra may have changed its helpers' Conditions
        if (!missing)
        {
            string? defaultId = DefaultId(target!);
            options!.RemoveAt(idx);
            if (defaultId != null && string.Equals(defaultId, optionId, StringComparison.OrdinalIgnoreCase)) target!["DefaultSettings"] = 0;
            else PinDefault(target!, defaultId);
        }

        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { optionId };
        var had = MetaIndex.AllOptionIds(local);
        had.Add(optionId);
        var releaseOptions = MetaIndex.AllOptionIds(releaseBase);
        var ours = record.Helpers.Concat(record.HelperHashes.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var releaseById = record.Release ? MetaIndex.ById(releaseBase) : [];   // every local group is looked up: a scan each took 14 s on V6.588
        var kept = new List<JsonObject>();
        for (int i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] is not JsonObject g || GroupPlaceholders.Is(g)) continue;
            string id = MetaIndex.Id(g);
            bool unedited;
            if (record.Release)
            {
                var release = releaseById.GetValueOrDefault(id);
                // the release's group as it was with the effect in, and without it
                var with = release == null ? null : Conditions.PruneGroup(release, AbsentRefs(release, releaseOptions, had, null));
                var pruned = Conditions.PruneGroup(g, gone);
                bool drop = pruned == null
                            || missing && ours.Contains(id) && with != null
                               && Conditions.PruneGroup(release!, AbsentRefs(release!, releaseOptions, had, optionId)) == null;
                if (!drop)
                {
                    if (!ReferenceEquals(pruned, g)) groups[i] = pruned!.Parent == null ? pruned : pruned.DeepClone();
                    continue;
                }
                unedited = with != null && (MetaNormalizer.Same(g, with) || missing && HelperHash.Of(g).Bare == HelperHash.Of(with).Bare)
                           || record.HelperHashes.TryGetValue(id, out var h) && Matches(g, h, missing);
            }
            else
            {
                if (!ours.Contains(id)) continue;
                unedited = !record.HelperHashes.TryGetValue(id, out var h) || Matches(g, h, missing);   // an older record can't tell
            }
            if (unedited) groups.RemoveAt(i);
            else kept.Add(g);
        }

        // what stays is never shown, and names nothing that isn't there: Penumbra must be able to load the mod
        var optionsNow = MetaIndex.AllOptionIds(meta);
        var idsNow = MetaIndex.AllIds(meta).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in kept)
        {
            g["Condition"] = new JsonObject { ["Type"] = "False" };
            if (g["ParentSetting"] != null && !idsNow.Contains(MetaIndex.Text(g["ParentSetting"]))) g.Remove("ParentSetting");
            foreach (var o in MetaIndex.Options(g))
                if (Conditions.Refs(o["Condition"]).Any(r => !optionsNow.Contains(r))) o.Remove("Condition");
        }
        kept.Reverse();   // the mod's order
        return new EffectMergeResult(meta, EffectRefusal.None, [], false)
        {
            KeptHelpers = kept.Select(g => new KeptHelper(MetaIndex.Id(g), MetaIndex.Text(g["Name"]))).ToList(),
        };
    }

    private static bool Matches(JsonObject g, HelperHash written, bool ignoreCondition)
    {
        var now = HelperHash.Of(g);
        return now.Whole == written.Whole || ignoreCondition && now.Bare == written.Bare;
    }

    /// <summary>The release options a release group names that the copy doesn't have (or, with <paramref name="without"/>, wouldn't).</summary>
    private static HashSet<string> AbsentRefs(JsonObject release, IReadOnlySet<string> releaseOptions, IReadOnlySet<string> present, string? without) =>
        Conditions.Refs(release["Condition"])
                  .Where(r => releaseOptions.Contains(r) && (!present.Contains(r) || string.Equals(r, without, StringComparison.OrdinalIgnoreCase)))
                  .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Helpers of other packages that name the new option (the 336 "Clear solo" helpers that switch off under five rock
    /// venues, in 6.586) were pruned without it. Each one still exactly as Pickles' release has it, pruned for the options
    /// that were there, is pruned again for the options there now; one the player changed is left as it is.
    /// </summary>
    private static void Refresh(JsonArray groups, JsonObject releaseBase, IReadOnlySet<string> known, string optionId, IReadOnlySet<string> before,
                                IReadOnlySet<string> after, IReadOnlySet<string> skip)
    {
        var baseById = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in MetaIndex.Groups(releaseBase))
            if (g["Condition"] != null && MetaIndex.Id(g) is { Length: > 0 } id) baseById.TryAdd(id, g);
        for (int i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] is not JsonObject g || skip.Contains(MetaIndex.Id(g)) || !baseById.TryGetValue(MetaIndex.Id(g), out var b)) continue;
            var refs = Conditions.Refs(b["Condition"]).Where(known.Contains).ToList();
            if (!refs.Contains(optionId, StringComparer.OrdinalIgnoreCase)) continue;
            var was = Conditions.PruneGroup(b, refs.Where(r => !before.Contains(r)).ToHashSet(StringComparer.OrdinalIgnoreCase));
            if (was == null || !MetaNormalizer.Same(g, was)) continue;
            var now = Conditions.PruneGroup(b, refs.Where(r => !after.Contains(r)).ToHashSet(StringComparer.OrdinalIgnoreCase));
            if (now == null) groups.RemoveAt(i);
            else groups[i] = now.DeepClone();
        }
    }

    /// <summary>Where the option goes: after the last option of the menu that comes before it in the full pack.</summary>
    private static int Position(JsonObject target, JsonObject releaseBase, EffectManifest m, IReadOnlyDictionary<string, int> catalogueIndexes)
    {
        var baseGroup = MetaIndex.Find(releaseBase, m.GroupId);
        var basePos = baseGroup == null
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : MetaIndex.Options(baseGroup).Select((o, i) => (Id: MetaIndex.Id(o), i)).Where(x => x.Id.Length > 0)
                       .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        int? Rank(string id) => catalogueIndexes.TryGetValue(id, out var c) ? c : basePos.TryGetValue(id, out var b) ? b : null;
        int rank = Rank(m.OptionId) ?? m.OptionIndex;
        var options = MetaIndex.Options(target).ToList();
        int at = 0;
        for (int i = 0; i < options.Count; i++)
            if (Rank(MetaIndex.Id(options[i])) is int r && r < rank) at = i + 1;
        return at;
    }

    /// <summary>prune_groups over the meta's groups (only <paramref name="only"/> when given): FALSE groups go, TRUE ones lose their Condition.</summary>
    private static void PruneGroups(JsonArray groups, IReadOnlySet<string> absent, IReadOnlySet<string>? only)
    {
        if (absent.Count == 0) return;
        for (int i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] is not JsonObject g || g["Condition"] == null) continue;
            if (only != null && !only.Contains(MetaIndex.Id(g))) continue;
            var p = Conditions.PruneGroup(g, absent);
            if (p == null) groups.RemoveAt(i);
            else if (!ReferenceEquals(p, g)) groups[i] = p.Parent == null ? p : p.DeepClone();
        }
    }

    private static string? DefaultId(JsonObject group)
    {
        if (MetaNormalizer.Long(group["DefaultSettings"]) is not long d) return null;
        var opts = MetaIndex.Options(group).ToList();
        return d >= 0 && d < opts.Count ? MetaIndex.Id(opts[(int)d]) : null;
    }

    private static void PinDefault(JsonObject group, string? defaultId)
    {
        if (defaultId == null) return;
        int i = MetaIndex.Options(group).Select(MetaIndex.Id).ToList().FindIndex(x => string.Equals(x, defaultId, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) group["DefaultSettings"] = i;
    }

    private static int IndexOf(JsonArray groups, string id)
    {
        for (int i = 0; i < groups.Count; i++)
            if (groups[i] is JsonObject g && MetaIndex.SameId(g, id)) return i;
        return -1;
    }

    /// <summary>Each group's canonical text by Id; the target group without its option list and default.</summary>
    private static Dictionary<string, string> Snapshot(JsonObject meta, string targetId)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in MetaIndex.Groups(meta))
        {
            var id = MetaIndex.Id(g);
            if (id.Length == 0 || map.ContainsKey(id)) continue;
            JsonObject view = g;
            if (string.Equals(id, targetId, StringComparison.OrdinalIgnoreCase))
            {
                view = (JsonObject)g.DeepClone();
                view.Remove("Options");
                view.Remove("DefaultSettings");
            }
            map[id] = MetaNormalizer.Canon(view);
        }
        var rest = (JsonObject)meta.DeepClone();
        rest.Remove("Groups");
        map["\u0001meta"] = MetaNormalizer.Canon(rest);
        return map;
    }

    private static bool Unchanged(Dictionary<string, string> before, JsonObject after, string targetId)
    {
        var now = Snapshot(after, targetId);
        return before.All(kv => now.TryGetValue(kv.Key, out var v) && v == kv.Value);
    }
}
