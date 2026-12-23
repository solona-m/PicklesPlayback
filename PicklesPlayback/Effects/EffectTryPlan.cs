using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>A group an effect try reads: a manifest helper (its manifest index) or a local meta.json group (its index there).</summary>
public sealed record TryGroup(int Index, JsonObject Value);

/// <summary>
/// What a try reads: the tried option and its group, the groups that can bring its files (the manifest's helpers, or the
/// local groups whose condition names it), and where a mod-relative file is on disk (null when it isn't there).
/// </summary>
public sealed record TrySource(string OptionId, string GroupId, JsonObject Option, IReadOnlyList<TryGroup> Groups, Func<string, string?> FileFor,
                               int OptionGroupIndex = -1);

/// <summary>
/// What a try serves and spawns. <see cref="Serve"/>: lower-case game path → rooted file. <see cref="Spawn"/>: the served
/// .avfx paths to spawn (stable order, at most <see cref="EffectTryPlan.MaxSpawns"/>). <see cref="Choices"/>: the menu
/// options the try plays (a jar's show). <see cref="Skipped"/>: files the source names that aren't there.
/// <see cref="Manipulations"/>: counted, never applied. <see cref="Game"/>: the game's own .avfx a swap points at (a game
/// effect is only that), spawned by their own path: nothing is served for them.
/// </summary>
public sealed record TryMap(IReadOnlyDictionary<string, string> Serve, IReadOnlyList<string> Spawn, IReadOnlyList<string> Choices,
                            int Skipped, int Manipulations, IReadOnlyList<string> Game);

/// <summary>
/// Which files a try serves and which effects it spawns (docs/design/effect-browser.md, "Trying an effect"). Pure.
/// The selection is the player's: their settings for the local DJ mod's groups (else each group's default), the source's
/// own groups at their defaults, and the tried option chosen (it replaces its Single group's choice). A group brings its
/// chosen options' files when its condition and the option's hold for that selection. A path in two groups goes to the
/// higher Priority, then the lower index; within an option Files beat FileSwaps.
/// </summary>
public static class EffectTryPlan
{
    public const int MaxSpawns = 16;

    public static TryMap Build(TrySource src, JsonObject? local, IReadOnlyDictionary<string, IReadOnlyList<string>>? settings)
    {
        var localGroups = local == null ? new List<JsonObject>() : MetaIndex.Groups(local);
        var localIds = localGroups.Select(MetaIndex.Id).Where(i => i.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chosen = new Dictionary<JsonObject, List<int>>(ReferenceEqualityComparer.Instance);
        var localById = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in localGroups)
        {
            chosen[g] = Chosen(g, SettingFor(settings, MetaIndex.Text(g["Name"])));
            if (MetaIndex.Id(g) is { Length: > 0 } id) localById.TryAdd(id, g);
        }
        foreach (var g in src.Groups)
            if (!localIds.Contains(MetaIndex.Id(g.Value))) chosen.TryAdd(g.Value, Chosen(g.Value, null));
        // a source group the player also has: the player's copy says what is chosen in it
        List<int> PicksOf(JsonObject g) =>
            MetaIndex.Id(g) is { Length: > 0 } id && localById.TryGetValue(id, out var mine) ? chosen[mine]
            : chosen.TryGetValue(g, out var c) ? c : Chosen(g, null);

        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (g, idx) in chosen)
        {
            var options = MetaIndex.Options(g).ToList();
            foreach (int i in idx)
                if (i < options.Count && MetaIndex.Id(options[i]) is { Length: > 0 } id) selected.Add(id);
        }
        // the tried option: chosen in its group (a Single group's other choice goes)
        var own = localById.TryGetValue(src.GroupId, out var ownLocal) ? ownLocal : chosen.Keys.FirstOrDefault(g => MetaIndex.SameId(g, src.GroupId));
        if (own != null)
        {
            var options = MetaIndex.Options(own).ToList();
            if (MetaIndex.Text(own["Type"]) != "Multi")
            {
                foreach (var o in options) selected.Remove(MetaIndex.Id(o));
                int at = options.FindIndex(o => MetaIndex.SameId(o, src.OptionId));
                if (at >= 0) chosen[own] = new List<int> { at };
            }
            else
            {
                int at = options.FindIndex(o => MetaIndex.SameId(o, src.OptionId));
                if (at >= 0 && !chosen[own].Contains(at)) chosen[own].Add(at);
            }
        }
        selected.Add(src.OptionId);

        // what applies: (priority, index, option)
        var applied = new List<(int Priority, int Index, JsonObject Option)>
        {
            (own != null ? Priority(own) : 0, src.OptionGroupIndex, src.Option),
        };
        var choices = new List<string>();
        foreach (var g in src.Groups)
        {
            var value = g.Value;
            if (MetaIndex.SameId(value, src.GroupId) || !Conditions.Evaluate(value["Condition"], selected)) continue;
            var options = MetaIndex.Options(value).ToList();
            var picks = PicksOf(value);
            bool menu = options.Count > 1 && !MetaIndex.HasContent(value);
            foreach (int i in picks)
            {
                if (i >= options.Count || !Conditions.Evaluate(options[i]["Condition"], selected)) continue;
                if (menu) choices.Add(MetaIndex.Text(options[i]["Name"]));
                else applied.Add((Priority(value), g.Index, options[i]));
            }
        }

        var serve = new Dictionary<string, string>(StringComparer.Ordinal);
        var game = new SortedSet<string>(StringComparer.Ordinal);
        int skipped = 0, manipulations = 0;
        foreach (var (_, _, option) in applied.OrderByDescending(a => a.Priority).ThenBy(a => a.Index))
        {
            if (option["Files"] is JsonObject files)
                foreach (var (key, v) in files)
                {
                    string k = ModPaths.Norm(key);
                    if (serve.ContainsKey(k) || MetaIndex.Text(v) is not { Length: > 0 } rel) continue;
                    if (src.FileFor(rel) is { } file) serve[k] = file;
                    else skipped++;
                }
            if (option["FileSwaps"] is JsonObject swaps)
                foreach (var (key, v) in swaps)
                {
                    string k = ModPaths.Norm(key);
                    // a swap to a file this try serves is served too; one to a game .avfx is played from the game
                    string target = ModPaths.Norm(MetaIndex.Text(v));
                    if (serve.ContainsKey(k)) continue;
                    if (serve.TryGetValue(target, out var to)) serve[k] = to;
                    else if (target.EndsWith(".avfx", StringComparison.Ordinal)) game.Add(target);
                }
            if (option["Manipulations"] is JsonArray m) manipulations += m.Count;
        }
        var spawn = serve.Keys.Where(k => k.EndsWith(".avfx", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Take(MaxSpawns).ToList();
        var gameSpawn = game.Where(g => !serve.ContainsKey(g)).Take(MaxSpawns - spawn.Count).ToList();
        return new TryMap(serve, spawn, choices, skipped, manipulations, gameSpawn);
    }

    // The player's setting for a group, by name (any case, first match).
    private static IReadOnlyList<string>? SettingFor(IReadOnlyDictionary<string, IReadOnlyList<string>>? settings, string name)
    {
        if (settings == null) return null;
        foreach (var (k, v) in settings)
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    // The chosen option indexes: the named options, else the group's DefaultSettings (an index, or a Multi bit mask).
    private static List<int> Chosen(JsonObject g, IReadOnlyList<string>? names)
    {
        var options = MetaIndex.Options(g).ToList();
        if (names != null)
            return options.Select((o, i) => (o, i)).Where(x => names.Contains(MetaIndex.Text(x.o["Name"]), StringComparer.Ordinal)).Select(x => x.i).ToList();
        long d = g["DefaultSettings"] is JsonValue v && v.TryGetValue(out long n) ? n : 0;
        if (MetaIndex.Text(g["Type"]) == "Multi")
            return Enumerable.Range(0, Math.Min(options.Count, 63)).Where(i => (d & (1L << i)) != 0).ToList();
        return options.Count == 0 ? new List<int>() : new List<int> { (int)Math.Clamp(d, 0, options.Count - 1) };
    }

    private static int Priority(JsonObject g) => g["Priority"] is JsonValue v && v.TryGetValue(out int p) ? p : 0;
}
