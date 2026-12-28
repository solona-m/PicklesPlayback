using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;

namespace PicklesPlayback.ModUpdate.Wings;

/// <summary>
/// Whether the DJ mod fires its wings from the shared Step Dance timeline (V6.588 and later), read from its ids and
/// conditions, never from its version or what is switched on. Only then can a dance do without its own.
/// </summary>
internal static class WingSupport
{
    public const string SharedTimeline = "chara/action/emote/dance_male_loop.tmb";
    public const string WingsGroup = "c1831c86-a91e-56a9-8268-5fce21283d08", WingsOff = "16530c14-24b4-5012-8515-5ce7ce5fcc5d";

    /// <summary>Height, depth and scale. Depth was the older Butterfly Offset menu, so it proves nothing alone.</summary>
    public static readonly string[] Sliders =
        ["c94ee3dd-672a-57c0-a4ec-36b2fa7e3cf4", "1adf04e8-7023-5442-a0b7-3c1783f6f380", "7d1ce326-1f03-5e15-997e-736c53794bed"];

    /// <param name="exists">Whether the mod has the file (path key).</param>
    /// <param name="problem">What is missing when the mod has shared wings but not all of them. Safe to log.</param>
    public static bool Shared(JsonObject meta, Func<string, bool> exists, out string problem)
    {
        problem = "";
        // one per group that maps the shared timeline while the wings are on: what else it needs on
        var fits = new List<HashSet<string>>();
        bool missing = false;
        foreach (var group in MetaIndex.Groups(meta))
        {
            var files = MetaIndex.Options(group).Select(o => Mapped(o, SharedTimeline)).OfType<string>().ToList();
            if (files.Count == 0) continue;
            var on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var off = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Needs(group["Condition"] as JsonObject, on, off);
            if (!off.Contains(WingsOff)) continue;
            fits.Add(on);
            missing |= !files.All(f => ModPaths.SafeRelative(f) && exists(ModPaths.Norm(f)));
        }
        if (fits.Count == 0) return false;

        problem = Missing(MetaIndex.ById(meta), fits) ?? (missing ? "a wing timeline is missing" : "");
        return problem.Length == 0;
    }

    private static string? Missing(Dictionary<string, JsonObject> groups, List<HashSet<string>> fits)
    {
        if (!groups.TryGetValue(WingsGroup, out var wings)) return "the wings menu is missing";
        var off = MetaIndex.Options(wings).FirstOrDefault(o => MetaIndex.SameId(o, WingsOff));
        if (off == null || Mapped(off, TmbWings.EffectPath) != null) return "the wings menu has no Off";
        if (MetaIndex.Options(wings).All(o => Mapped(o, TmbWings.EffectPath) == null)) return "the wings menu has no designs";

        var steps = Sliders.Select(id => groups.TryGetValue(id, out var g) ? MetaIndex.OptionIds(g).ToHashSet(StringComparer.OrdinalIgnoreCase) : []).ToList();
        if (steps.Any(s => s.Count == 0)) return "a wing height, depth or scale menu is missing";
        var covered = fits.Select(on => steps.Select(s => on.Where(s.Contains).ToList()).ToList()).Where(picks => picks.All(p => p.Count == 1))
                          .Select(picks => (picks[0][0], picks[1][0], picks[2][0])).ToHashSet();
        return covered.Count < (long)steps[0].Count * steps[1].Count * steps[2].Count ? "some wing height, depth and scale combinations are missing" : null;
    }

    /// <summary>The options an And needs on and off. Anything else proves nothing, so it adds nothing.</summary>
    private static void Needs(JsonObject? condition, HashSet<string> on, HashSet<string> off)
    {
        switch (MetaIndex.Text(condition?["Type"]))
        {
            case "And":
                foreach (var part in (condition!["Conditions"] as JsonArray ?? []).OfType<JsonObject>()) Needs(part, on, off);
                break;
            case "Setting":
                on.Add(MetaIndex.Text(condition!["Setting"]).ToLowerInvariant());
                break;
            case "Not" when condition!["Condition"] is JsonObject inner && MetaIndex.Text(inner["Type"]) == "Setting":
                off.Add(MetaIndex.Text(inner["Setting"]));
                break;
        }
    }

    private static string? Mapped(JsonObject option, string game) =>
        option["Files"] is JsonObject files && files.FirstOrDefault(f => ModPaths.Norm(f.Key) == game) is { Key: not null } hit ? MetaIndex.Text(hit.Value) : null;
}
