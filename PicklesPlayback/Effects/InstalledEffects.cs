using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

public enum EffectState { NotInstalled, Installed, FilesMissing, PartOfMod, PartOfModFilesMissing }

/// <summary>One catalogue entry against the player's copy: is it there, can it be added or taken out, and if not, why.</summary>
public sealed record EffectInfo(EffectState State, bool CanAdd, bool CanUninstall, EffectRefusal AddBlocked);

/// <summary>
/// The installed state of every catalogue entry, by presence only (AC-2): the option in meta.json and every file its
/// Files names on disk. Uninstall is offered only for what Cue-cumber recorded adding to this copy.
/// </summary>
public static class InstalledEffects
{
    public static Dictionary<string, EffectInfo> Classify(Catalogue catalogue, JsonObject meta, Func<string, bool> fileExists,
                                                         IReadOnlyDictionary<string, EffectRecord> records, string? installedVersion,
                                                         EventCopyState events)
    {
        var options = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in MetaIndex.Groups(meta))
            foreach (var o in MetaIndex.Options(g))
                if (MetaIndex.Id(o) is { Length: > 0 } id) options.TryAdd(id, o);
        EffectRefusal addBlocked = events.Manual ? EffectRefusal.ManualEventCopy
                                 : installedVersion == null ? EffectRefusal.NotMatched
                                 : !string.Equals(installedVersion, catalogue.Version, StringComparison.Ordinal) ? EffectRefusal.VersionMismatch
                                 : EffectRefusal.None;
        // a jar needs the event framework (found by its Id): said on the tile, before anything is downloaded
        bool framework = MetaIndex.Find(meta, JarRules.JarMenuGroupId) != null;
        var result = new Dictionary<string, EffectInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in catalogue.Effects)
        {
            bool recorded = records.TryGetValue(e.OptionId, out var r) && r.State == EffectRecord.Done && r.Action == EffectRecord.Add;
            if (!options.TryGetValue(e.OptionId, out var option))
            {
                var blocked = addBlocked == EffectRefusal.VersionMismatch && e.AnyRelease ? EffectRefusal.None : addBlocked;
                if (blocked == EffectRefusal.None && e.IsJar && !framework) blocked = EffectRefusal.NeedsMenus;
                result[e.OptionId] = new EffectInfo(EffectState.NotInstalled, blocked == EffectRefusal.None, false, blocked);
                continue;
            }
            bool files = MetaIndex.FilesValues(option).All(v => ModPaths.SafeRelative(v) && fileExists(v));
            var state = recorded ? files ? EffectState.Installed : EffectState.FilesMissing
                                 : files ? EffectState.PartOfMod : EffectState.PartOfModFilesMissing;
            result[e.OptionId] = new EffectInfo(state, false, recorded && !events.Manual, events.Manual ? EffectRefusal.ManualEventCopy : EffectRefusal.PartOfMod);
        }
        return result;
    }
}
