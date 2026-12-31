using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

internal enum CueLineKind { Dance, Vfx }

/// <summary>One indented line under a queue song: its text, the full list for the tooltip, and whether a change can't apply.</summary>
internal sealed record CueLine(CueLineKind Kind, string Text, string Tooltip, bool Warn);

/// <summary>Each queue song's lines, rebuilt only when its cue, the cue view or the language changes.</summary>
internal sealed class CueLineCache
{
    private readonly Dictionary<Guid, (Cue? Cue, int Version, int Generation, IReadOnlyList<CueLine> Lines)> lines = new();

    public IReadOnlyList<CueLine> For(Guid entryId, Cue? cue, CueView view)
    {
        if (lines.TryGetValue(entryId, out var c) && ReferenceEquals(c.Cue, cue) && c.Version == view.Version && c.Generation == Strings.Generation) return c.Lines;
        if (lines.Count > 4 * QueueModel.MaxEntries) lines.Clear();   // entries come and go: never grows without bound
        var built = CueText.Lines(cue, view.Catalog, view.Live, view.Installed);
        lines[entryId] = (cue, view.Version, Strings.Generation, built);
        return built;
    }
}

/// <summary>The words for cues: the queue's lines, Now playing, and Up next's dance. Names go through <see cref="LibraryViewModel.Safe"/>.</summary>
internal static class CueText
{
    /// <summary>A group's value as words: its options, or "none" for a Multi group with nothing on.</summary>
    public static string Value(IReadOnlyList<string> options) =>
        options.Count == 0 ? Strings.Cue.NoneValue : LibraryViewModel.Safe(string.Join(", ", options));

    /// <summary>
    /// A dance change as words. An option named just "On" reads as its mod's name ("Bibbidiba"; <see cref="CueNames.OnName"/>), and that group's Off as
    /// "Bibbidiba: Off"; anything else as <see cref="Value"/>. <paramref name="installed"/>: for a mod not in the catalog.
    /// </summary>
    public static string DanceValue(CueChange c, CueModCatalog catalog, IReadOnlyList<IndexedMod>? installed = null)
    {
        var indexed = catalog.Mod(c.Mod) == null ? installed?.FirstOrDefault(m => m.Directory == c.Mod) : null;
        var group = catalog.Find(c.Mod, c.Group);
        var options = group?.Options.Select(o => o.Name) ?? indexed?.Groups.FirstOrDefault(g => g.Name == c.Group)?.Options;
        if (c.Options.Count == 0 || options?.Any(CueNames.IsGenericOn) != true) return Value(c.Options);
        string mod = catalog.Mod(c.Mod) is { } m ? OnName(m, c.Group) : CueNames.OnName(indexed!.Name, c.Group, indexed.Groups.Select(g => g.Options));
        // The index lists only the options with files, so one it doesn't know is the Off.
        bool IsOff(string o) => group != null ? group.Option(o)?.HasFiles == false : indexed!.Groups.First(g => g.Name == c.Group).Options.Contains(o) == false;
        return LibraryViewModel.Safe(string.Join(", ", c.Options.Select(o => CueNames.IsGenericOn(o) ? mod : IsOff(o) ? string.Format(Strings.Cue.LineFmt, mod, o) : o)));
    }

    internal static string OnName(CueMod mod, string group) =>
        CueNames.OnName(mod.Name, group, mod.Groups.Where(g => g.Role == CueRole.Dance).Select(g => g.Options.Select(o => o.Name)));

    // The options of a dance group that are on and have files, as words.
    internal static string DancesOn(CueGroup g, IReadOnlyList<string> options, CueModCatalog catalog) =>
        DanceValue(new CueChange(g.Mod, g.Name, options.Where(o => g.Option(o)?.HasFiles == true).ToList()), catalog);

    /// <summary>
    /// The lines under a song: one for its dance changes, one for its VFX changes, in that order; none when it has no cue.
    /// A change whose group isn't a Dance group of a ticked mod (gone, left alone) goes on the VFX line, marked.
    /// <paramref name="live"/>: the values now, so a song mod that's off marks its changes.
    /// <paramref name="installed"/>: the panel's installed dances, so a dance from a mod not in the catalog (an old queue's, or
    /// one waiting for its read) still reads as a dance, not as VFX.
    /// </summary>
    public static IReadOnlyList<CueLine> Lines(Cue? cue, CueModCatalog catalog, CueValues? live, IReadOnlyList<IndexedMod>? installed = null)
    {
        if (cue == null || cue.IsEmpty) return Array.Empty<CueLine>();
        var parts = new Dictionary<CueLineKind, (List<string> Values, List<string> Tips, bool Warn)>
        {
            [CueLineKind.Dance] = (new List<string>(), new List<string>(), false),
            [CueLineKind.Vfx] = (new List<string>(), new List<string>(), false),
        };
        foreach (var c in cue.Changes)
        {
            var kind = PanelDances.IsDance(c, catalog, installed) ? CueLineKind.Dance : CueLineKind.Vfx;
            var problem = CueFolding.Validate(c, catalog, live);
            string value = Value(c.Options);
            string group = LibraryViewModel.Safe(c.Group);
            var (values, tips, warn) = parts[kind];
            values.Add(kind == CueLineKind.Dance ? DanceValue(c, catalog, installed) : value);   // the tip keeps the option itself
            tips.Add(problem == CueProblem.None ? string.Format(Strings.Cue.LineFmt, group, value)
                                                : string.Format(Strings.Cue.LineProblemFmt, group, value, CueFolding.Describe(problem)));
            bool companionWarn = false;
            if (problem == CueProblem.None)
                foreach (var comp in catalog.Find(c.Mod, c.Group)!.CompanionsOf(c.Options))
                {
                    if (cue.Get(c.Mod, comp.Group) != null) continue;   // the cue sets that group itself
                    string cg = LibraryViewModel.Safe(comp.Group), co = LibraryViewModel.Safe(comp.Option);
                    if (CueFolding.CheckCompanion(c.Mod, comp, catalog) is { } cp)
                    {
                        tips.Add("  " + string.Format(Strings.Cue.CompanionMissingFmt, cg, co, CueFolding.Describe(cp)));
                        companionWarn = true;
                    }
                    else tips.Add("  " + string.Format(Strings.Cue.CompanionTipFmt, cg, co));
                }
            parts[kind] = (values, tips, warn || problem != CueProblem.None || companionWarn);
        }
        var lines = new List<CueLine>();
        foreach (var kind in new[] { CueLineKind.Dance, CueLineKind.Vfx })
        {
            var (values, tips, warn) = parts[kind];
            if (values.Count == 0) continue;
            string word = kind == CueLineKind.Dance ? Strings.Cue.DanceWord : Strings.Cue.VfxWord;
            lines.Add(new CueLine(kind, string.Format(Strings.Cue.LineFmt, word, string.Join(" · ", values)), string.Join("\n", tips), warn));
        }
        return lines;
    }

    /// <summary>The companion a cue sets on a group because another of its changes needs it (the later change wins, as in the
    /// fold), or null: the cue sets the group itself, nothing needs it, or it can't be set.</summary>
    public static (string Option, string NeededBy)? CompanionIn(Cue cue, CueModCatalog catalog, string mod, string group)
    {
        if (cue.Get(mod, group) != null) return null;
        (string, string)? found = null;
        foreach (var c in cue.Changes)
        {
            if (c.Mod != mod || CueFolding.Validate(c, catalog) != CueProblem.None) continue;
            foreach (var comp in catalog.Find(c.Mod, c.Group)!.CompanionsOf(c.Options))
                if (comp.Group == group && CueFolding.CheckCompanion(mod, comp, catalog) == null) found = (comp.Option, c.Group);
        }
        return found;
    }

    /// <summary>The dance options on now (every enabled Dance group that selects files), or null when none.</summary>
    public static string? DanceOn(CueModCatalog catalog, CueValues live)
    {
        var on = new List<string>();
        foreach (var g in catalog.DanceGroups)
        {
            if (!live.IsEnabled(g.Mod) || live.Get(g.Mod, g.Name) is not { } v || !g.SelectsFiles(v)) continue;
            on.Add(DancesOn(g, v, catalog));
        }
        return on.Count == 0 ? null : string.Join(", ", on);
    }

    /// <summary>How many VFX groups have something on now.</summary>
    public static int VfxOn(CueModCatalog catalog, CueValues live) =>
        catalog.VfxGroups.Count(g => live.IsEnabled(g.Mod) && live.Get(g.Mod, g.Name) is { } v && g.SelectsFiles(v));

    /// <summary>"Dance: X · N VFX on" from the values on now; null with no ticked mods or nothing on at all.</summary>
    public static string? NowPlaying(CueModCatalog catalog, CueValues live)
    {
        if (catalog.IsEmpty) return null;
        string? dance = DanceOn(catalog, live);
        int vfx = VfxOn(catalog, live);
        if (dance == null && vfx == 0) return null;
        return string.Format(Strings.Cue.NowPlayingFmt, dance ?? Strings.Cue.NoneValue, vfx);
    }

    /// <summary>
    /// The dance a song's cue picks (a valid Dance change that selects files), when it differs from what's on now;
    /// null otherwise. For Up next's "· dance changes to …".
    /// </summary>
    public static string? DanceChangeTo(Cue? cue, CueModCatalog catalog, CueValues live)
    {
        if (cue == null || cue.IsEmpty || catalog.IsEmpty) return null;
        foreach (var c in cue.Changes)
        {
            var g = catalog.Find(c.Mod, c.Group);
            if (g?.Role != CueRole.Dance || CueFolding.Validate(c, catalog, live) != CueProblem.None || !g.SelectsFiles(c.Options)) continue;
            var now = live.IsEnabled(c.Mod) ? live.Get(c.Mod, c.Group) : null;
            if (now != null && CueValues.SameOptions(now, c.Options)) continue;
            return DancesOn(g, c.Options, catalog);
        }
        return null;
    }
}
