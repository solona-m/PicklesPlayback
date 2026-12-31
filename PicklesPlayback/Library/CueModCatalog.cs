using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Library;

/// <summary>What a group of a dance &amp; VFX mod is to Cue-cumber.</summary>
public enum CueRole { LeaveAlone, Dance, Vfx }

/// <summary>One option of a dance or VFX group: its dance game paths (conflicts) and whether it changes anything.</summary>
/// <param name="Refreshable">Only dance and VFX files (<see cref="OptionInfo.DanceVfxOnly"/>): a change to it can be shown by running the
/// dance emote again instead of a redraw (docs/design/dance-vfx-swap.md).</param>
/// <param name="Companions">Choices other groups must have for it to show (an event jar's show needs its jar): a cue that picks
/// it sets them too (docs/design/dances-and-vfx.md, "Jar gates").</param>
internal sealed record CueOption(string Name, IReadOnlyList<string> DancePaths, bool HasFiles, bool Refreshable = false,
                                 IReadOnlyList<OptionCompanion>? Companions = null)
{
    /// <summary>It brings dance files, its own or a route's, even one it shares with other selectors (then <see cref="DancePaths"/>
    /// is empty and its group may be VFX): changing it restarts the dance emote.</summary>
    public bool MovesDance { get; init; }

    /// <summary>Its own dance files (<see cref="OptionInfo.DanceFiles"/>): what the dance redirect maps.</summary>
    public IReadOnlyDictionary<string, string>? DanceFiles { get; init; }
}

/// <summary>
/// A group of a ticked dance &amp; VFX mod. <see cref="Role"/> is the DJ's override, else <see cref="Guess"/>; a
/// <see cref="Locked"/> group (songs, or one option) is always Leave alone. <see cref="OffOption"/> (Single groups):
/// "Off", else the first option that changes nothing, else none. <see cref="DefaultOptions"/>: what Penumbra selects
/// when no setting names the group.
/// </summary>
internal sealed record CueGroup(string Mod, string Name, GroupType Type, CueRole Role, bool Locked, bool Guessed,
                                IReadOnlyList<CueOption> Options, string? OffOption, IReadOnlyList<string> DefaultOptions,
                                CueRole Guess)
{
    /// <summary>A Multi group's Off is choosing nothing; a Single group needs an Off option.</summary>
    public bool HasOff => Type == GroupType.Multi || OffOption != null;

    /// <summary>The value meaning Off: an empty list (Multi), the Off option (Single), or null when there is none.</summary>
    public IReadOnlyList<string>? OffValue => Type == GroupType.Multi ? Array.Empty<string>() : OffOption is { } off ? new[] { off } : null;

    public CueOption? Option(string name)
    {
        foreach (var o in Options)
            if (string.Equals(o.Name, name, StringComparison.Ordinal)) return o;
        return null;
    }

    /// <summary>True when any of these options changes something (an Off value changes nothing).</summary>
    public bool SelectsFiles(IReadOnlyList<string> options) => options.Any(n => Option(n)?.HasFiles == true);

    /// <summary>The dance game paths these options replace.</summary>
    public IEnumerable<string> DancePathsOf(IReadOnlyList<string> options) => options.SelectMany(n => Option(n)?.DancePaths ?? Array.Empty<string>());

    /// <summary>The companions these options need, in option order.</summary>
    public IEnumerable<OptionCompanion> CompanionsOf(IReadOnlyList<string> options) =>
        options.SelectMany(n => Option(n)?.Companions ?? (IReadOnlyList<OptionCompanion>)Array.Empty<OptionCompanion>());
}

/// <summary>A ticked dance &amp; VFX mod. <see cref="IsSongMod"/>: it has songs in the current library.</summary>
internal sealed record CueMod(string Directory, string Name, bool IsSongMod, IReadOnlyList<CueGroup> Groups)
{
    /// <summary>The .scd game paths (lower case) any of its options brings a file for, left-alone groups too (<see cref="DanceMusic.Pick"/>).</summary>
    public IReadOnlySet<string> Sounds { get; init; } = new HashSet<string>();

    public CueGroup? Group(string name)
    {
        foreach (var g in Groups)
            if (string.Equals(g.Name, name, StringComparison.Ordinal)) return g;
        return null;
    }
}

/// <summary>The ticked dance &amp; VFX mods with each group's role. Immutable; rebuilt after scans and role edits.</summary>
internal sealed class CueModCatalog
{
    public static readonly CueModCatalog Empty = new(Array.Empty<CueMod>(), Array.Empty<string>());

    public IReadOnlyList<CueMod> Mods { get; }

    /// <summary>Ticked mod folders, read or not (a missing one keeps its cues; they are skipped).</summary>
    public IReadOnlyList<string> Ticked { get; }

    public IReadOnlyList<CueGroup> DanceGroups { get; }
    public IReadOnlyList<CueGroup> VfxGroups { get; }

    /// <summary>Mods with at least one Dance group: read at every switch for conflicts.</summary>
    public IReadOnlyList<CueMod> DanceMods { get; }

    public bool IsEmpty => Mods.Count == 0;

    public CueModCatalog(IReadOnlyList<CueMod> mods, IReadOnlyList<string> ticked)
    {
        Mods = mods;
        Ticked = ticked;
        DanceGroups = mods.SelectMany(m => m.Groups).Where(g => g.Role == CueRole.Dance).ToList();
        VfxGroups = mods.SelectMany(m => m.Groups).Where(g => g.Role == CueRole.Vfx).ToList();
        DanceMods = mods.Where(m => m.Groups.Any(g => g.Role == CueRole.Dance)).ToList();
    }

    public CueMod? Mod(string directory)
    {
        foreach (var m in Mods)
            if (string.Equals(m.Directory, directory, StringComparison.Ordinal)) return m;
        return null;
    }

    public CueGroup? Find(string mod, string group) => Mod(mod)?.Group(group);

    public bool IsTicked(string mod) => Ticked.Contains(mod, StringComparer.Ordinal);

    /// <summary>
    /// The catalog for the ticked mods, in tick order. Mods that weren't read (not installed) are left out. Overrides
    /// apply to unlocked groups only; a repeated group name keeps the first (Penumbra's rule). Layout routes are left out
    /// but keep their names (any case).
    /// </summary>
    public static CueModCatalog Build(IReadOnlyDictionary<string, ModReadResult> reads, IReadOnlyList<CueModData> ticked, Func<string, bool> isSongMod)
    {
        var mods = new List<CueMod>();
        foreach (var t in ticked)
        {
            if (string.IsNullOrEmpty(t.ModDirectory) || !reads.TryGetValue(t.ModDirectory, out var read) || !read.Found) continue;
            var overrides = new Dictionary<string, CueRole>(StringComparer.Ordinal);
            foreach (var r in t.Roles ?? [])
                if (!string.IsNullOrEmpty(r.GroupName)) overrides.TryAdd(r.GroupName, r.Role);
            var groups = new List<CueGroup>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var routeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in read.Groups)
            {
                // A Layout route is never a cue group, but it keeps its name: Penumbra finds a group by name, any case,
                // first match, so a later group of that name couldn't be set.
                if (routeNames.Contains(g.Name) || !names.Add(g.Name)) continue;
                if (g.Route)
                {
                    routeNames.Add(g.Name);
                    continue;
                }
                var (guess, locked) = Guess(g);
                // A mod added from the panel (not ticked in Settings) gives only its dances; its overrides wait for a tick.
                if (t.AutoTicked && guess != CueRole.Dance) (guess, locked) = (CueRole.LeaveAlone, true);
                bool hasOverride = !locked && !t.AutoTicked && overrides.ContainsKey(g.Name);
                var role = hasOverride ? overrides[g.Name] : guess;
                var options = g.Options.Select(o => new CueOption(o.Name, o.Dances, o.HasFiles, o.DanceVfxOnly, o.Companions)
                {
                    MovesDance = (o.Kinds & FileKinds.Dance) != 0,
                    DanceFiles = o.DanceFiles,
                }).ToList();
                groups.Add(new CueGroup(t.ModDirectory, g.Name, g.Type, role, locked, !hasOverride, options, OffOf(g.Type, options),
                                        g.DefaultOptions ?? DefaultFirst(g.Type, options), guess));
            }
            mods.Add(new CueMod(t.ModDirectory, read.ModName, isSongMod(t.ModDirectory), groups)
            {
                Sounds = read.Groups.SelectMany(g => g.Options).SelectMany(o => o.SongFiles?.Keys ?? Enumerable.Empty<string>())
                             .Select(p => p.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal),
            });
        }
        return new CueModCatalog(mods, ticked.Select(t => t.ModDirectory).Where(d => !string.IsNullOrEmpty(d)).ToList());
    }

    private static IReadOnlyList<string> DefaultFirst(GroupType type, List<CueOption> options) =>
        type == GroupType.Single && options.Count > 0 ? new[] { options[0].Name } : Array.Empty<string>();

    /// <summary>
    /// The role guessed from a group's files, in this order: songs → Leave alone (locked); one option or fewer → Leave
    /// alone (locked); .pap/.tmb → Dance; .avfx/.atex/.atch → VFX; anything else → Leave alone. In a Layout mod, dance files that
    /// only come from routes shared with other selectors (a booth switch or wing height that refits the dance) make it VFX.
    /// </summary>
    public static (CueRole Role, bool Locked) Guess(SongGroup g)
    {
        if (g.Options.Any(o => (o.Kinds & FileKinds.Song) != 0)) return (CueRole.LeaveAlone, true);
        if (g.Options.Count <= 1) return (CueRole.LeaveAlone, true);
        if (g.Options.Any(o => o.Dances.Count > 0)) return (CueRole.Dance, false);
        if (g.Options.Any(o => (o.Kinds & (FileKinds.Dance | FileKinds.Vfx)) != 0)) return (CueRole.Vfx, false);
        return (CueRole.LeaveAlone, false);
    }

    /// <summary>A Single group's Off: "Off" (trimmed, any case), else the first option that changes nothing, else none.</summary>
    public static string? OffOf(GroupType type, IReadOnlyList<CueOption> options)
    {
        if (type != GroupType.Single) return null;
        foreach (var o in options)
            if (string.Equals(o.Name.Trim(), SongGroup.OffName, StringComparison.OrdinalIgnoreCase)) return o.Name;
        foreach (var o in options)
            if (!o.HasFiles) return o.Name;
        return null;
    }

    /// <summary>
    /// Suggested in Settings (never ticked there automatically): song mods with a dance or VFX group, and any mod with two
    /// or more. A mod whose dance is picked in the Dances &amp; VFX panel is added without a tick (docs/design/installed-dances.md).
    /// </summary>
    public static bool Suggested(ModReadResult m) => m.CueGroupCount >= 2 || (m.HasSongs && m.CueGroupCount >= 1);
}

/// <summary>Display helpers for dance names like "PA: Run It Down" or "[Nyameru] Shuffle Slow".</summary>
internal static class CueNames
{
    public const int MaxCreatorLength = 24;

    /// <summary>A dance option named just "On" says nothing: its mod's name is shown instead.</summary>
    public static bool IsGenericOn(string option) => option.Trim().Equals(SongGroup.OnName, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a dance group's "On" is called: its mod's name, or the group's own when the mod has several such dance groups.</summary>
    public static string OnName(string modName, string group, IEnumerable<IEnumerable<string>> danceGroups) =>
        danceGroups.Count(o => o.Any(IsGenericOn)) > 1 ? group.Trim() : Split(modName).Short;

    /// <summary>The creator prefix (when there is one) and the rest of the name.</summary>
    public static (string? Creator, string Short) Split(string name)
    {
        string n = name.Trim();
        if (n.StartsWith('['))
        {
            int close = n.IndexOf(']');
            if (close > 1 && close - 1 <= MaxCreatorLength)
            {
                string rest = n[(close + 1)..].Trim();
                if (rest.Length > 0) return (n[1..close].Trim(), rest);
            }
        }
        int colon = n.IndexOf(':');
        if (colon > 0 && colon <= MaxCreatorLength)
        {
            string creator = n[..colon].Trim();
            string rest = n[(colon + 1)..].Trim();
            if (creator.Length > 0 && rest.Length > 0 && !creator.Contains('[')) return (creator, rest);
        }
        return (null, n);
    }
}
