using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>How the copy's jar menu looks: jars that are simply there, or a hand-made event copy Cue-cumber must not touch.</summary>
public sealed record EventCopyState(bool Manual, IReadOnlySet<string> PartOfMod, string? Reason)
{
    public static readonly EventCopyState Clean = new(false, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null);
}

/// <summary>
/// Finds hand-made event copies (Pickles' "replace meta.json" route). A jar option that is neither in the player's
/// release nor recorded by Cue-cumber is fine when it is a published jar and its groups and files are exactly what adding
/// it would have written (a renamed folder, a crash before the record was confirmed, Pickles' own event download on the
/// framework base): it shows as part of the mod. Anything else makes the whole copy a manual event copy.
/// </summary>
public static class EventCopy
{
    public static EventCopyState Classify(JsonObject local, JsonObject releaseBase, IReadOnlyDictionary<string, string> releaseFiles,
                                          IReadOnlySet<string> recorded, IReadOnlyDictionary<string, EffectManifest> catalogueJars,
                                          Func<string, bool> fileExists)
    {
        var jarMenu = MetaIndex.Find(local, JarRules.JarMenuGroupId);
        if (jarMenu == null) return EventCopyState.Clean;
        var releaseOptions = MetaIndex.AllOptionIds(releaseBase);
        var partOfMod = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in MetaIndex.OptionIds(jarMenu))
        {
            if (releaseOptions.Contains(id) || recorded.Contains(id)) continue;
            if (!catalogueJars.TryGetValue(id, out var m)) return new EventCopyState(true, partOfMod, "unpublished jar");
            var without = Without(local, m);
            var expected = EffectMerge.Expected(without, releaseBase, releaseFiles, m);
            if (expected == null) return new EventCopyState(true, partOfMod, "jar doesn't fit this mod");
            var option = MetaIndex.Options(jarMenu).First(o => MetaIndex.SameId(o, id));
            if (!MetaNormalizer.Same(option, expected.Option)) return new EventCopyState(true, partOfMod, "jar option differs");
            foreach (var g in expected.Groups)
            {
                var have = MetaIndex.Find(local, MetaIndex.Id(g));
                if (have == null || !MetaNormalizer.Same(have, g)) return new EventCopyState(true, partOfMod, "jar menus differ");
            }
            if (m.Files.Any(f => !fileExists(f.Path))) return new EventCopyState(true, partOfMod, "jar files missing");
            partOfMod.Add(id);
        }
        return new EventCopyState(false, partOfMod, null);
    }

    /// <summary>The meta without the jar's option and groups.</summary>
    private static JsonObject Without(JsonObject local, EffectManifest m)
    {
        var copy = (JsonObject)local.DeepClone();
        var ids = m.AllHelpers.Select(h => h.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = copy["Groups"] as JsonArray ?? [];
        for (int i = groups.Count - 1; i >= 0; i--)
            if (groups[i] is JsonObject g && ids.Contains(MetaIndex.Id(g))) groups.RemoveAt(i);
        if (MetaIndex.Find(copy, m.GroupId)?["Options"] is JsonArray opts)
        {
            var menu = MetaIndex.Find(copy, m.GroupId)!;
            string? defaultId = MetaNormalizer.Long(menu["DefaultSettings"]) is long d && d >= 0 && d < opts.Count && opts[(int)d] is JsonObject dj ? MetaIndex.Id(dj) : null;
            for (int i = opts.Count - 1; i >= 0; i--)
                if (opts[i] is JsonObject o && MetaIndex.SameId(o, m.OptionId)) opts.RemoveAt(i);
            if (defaultId != null)
            {
                int at = opts.Select((o, i) => (o, i)).FirstOrDefault(x => x.o is JsonObject jo && MetaIndex.SameId(jo, defaultId), (null, 0)).Item2;
                menu["DefaultSettings"] = at;
            }
        }
        return copy;
    }
}
