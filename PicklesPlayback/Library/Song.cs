using System;
using System.Collections.Generic;

namespace PicklesPlayback.Library;

/// <summary>A song's identity in Penumbra: mod folder, group name, option name, all compared ordinally.</summary>
public sealed record SongKey(string ModDirectory, string GroupName, string OptionName)
{
    public bool Equals(SongKey? other) =>
        other is not null
        && string.Equals(ModDirectory, other.ModDirectory, StringComparison.Ordinal)
        && string.Equals(GroupName, other.GroupName, StringComparison.Ordinal)
        && string.Equals(OptionName, other.OptionName, StringComparison.Ordinal);

    public override int GetHashCode() =>
        HashCode.Combine(StringComparer.Ordinal.GetHashCode(ModDirectory), StringComparer.Ordinal.GetHashCode(GroupName),
                         StringComparer.Ordinal.GetHashCode(OptionName));
}

[Flags]
public enum SongFlag
{
    None = 0,
    /// <summary>A later option with the same name in its group: Penumbra always picks the first.</summary>
    DuplicateName = 1,
    /// <summary>On disk but unknown to Penumbra (the mod wasn't reloaded).</summary>
    NotLoaded = 2,
}

/// <summary>Penumbra's group types this plugin reads; Combining, Imc and others are skipped.</summary>
public enum GroupType { Single, Multi }

/// <summary>What an option's files are, from their game-path extensions.</summary>
[Flags]
public enum FileKinds
{
    None = 0,
    Song = 1,    // .scd
    Dance = 2,   // .pap, .tmb
    Vfx = 4,     // .avfx, .atex, .atch
    Other = 8,
    Attach = 16, // .atch (set together with Vfx): attach data loads with the character, so a dance emote run doesn't show it
}

/// <summary>
/// One option of a group as read from disk. <see cref="GamePaths"/> holds the .scd paths only (songs);
/// <see cref="DancePaths"/> the .pap/.tmb ones (dance conflicts). <see cref="HasFiles"/>: the option changes anything
/// (a non-empty Files or FileSwaps object, or a non-empty Manipulations array). <see cref="SongFiles"/>: each .scd
/// game path in Files (lower-cased) → its file inside the mod folder as written (untrusted; for seeking).
/// In a Layout mod (docs/design/dances-and-vfx.md, "Layout mods") <see cref="Kinds"/>, <see cref="HasFiles"/> and
/// <see cref="DancePaths"/> also hold what the hidden route groups it selects bring. <see cref="GatedKinds"/> and
/// <see cref="GatedManipulations"/>: what any condition naming this option (either way) can switch on or off; only the
/// no-redraw checks read them. <see cref="DanceFiles"/>: each .pap/.tmb game path in its own Files (lower-cased) → its file
/// inside the mod folder as written (untrusted); no FileSwaps and nothing from routes.
/// </summary>
internal sealed record OptionInfo(string Name, IReadOnlyList<string> GamePaths, FileKinds Kinds = FileKinds.None,
                                  IReadOnlyList<string>? DancePaths = null, bool HasFiles = false,
                                  IReadOnlyDictionary<string, string>? SongFiles = null, bool HasManipulations = false,
                                  FileKinds GatedKinds = FileKinds.None, bool GatedManipulations = false,
                                  IReadOnlyList<OptionCompanion>? Companions = null)
{
    public bool IsSong => GamePaths.Count > 0;
    public IReadOnlyDictionary<string, string>? DanceFiles { get; init; }

    /// <summary>The option changes nothing but sounds: no dance, VFX or other file and no manipulation (an empty option
    /// counts). A switch between sound-only options can swap the song without a redraw (docs/design/song-swap.md).</summary>
    public bool SoundOnly => ((Kinds | GatedKinds) & ~FileKinds.Song) == 0 && !HasManipulations && !GatedManipulations;

    /// <summary>The option changes nothing but dance and VFX files (.pap/.tmb/.avfx/.atex; an empty option counts): running the
    /// dance emote again can show a change to it without a redraw (docs/design/dance-vfx-swap.md).</summary>
    public bool DanceVfxOnly => ((Kinds | GatedKinds) & ~(FileKinds.Dance | FileKinds.Vfx)) == 0 && !HasManipulations && !GatedManipulations;
    public IReadOnlyList<string> Dances => DancePaths ?? Array.Empty<string>();
}

/// <summary>
/// A Single or Multi group of a mod. <see cref="OffOption"/> is "Off", else the first non-song option, else null (the
/// song rule; dances and VFX use the cue catalog's own). <see cref="DefaultOptions"/>: what Penumbra selects when no
/// setting names the group. <see cref="Route"/>: a hidden one-option group of a Layout mod that a condition switches;
/// its files are credited to the options that select it, and it is never a cue group.
/// </summary>
internal sealed record SongGroup(string ModDirectory, string Name, IReadOnlyList<OptionInfo> Options, string? OffOption,
                                 GroupType Type = GroupType.Single, IReadOnlyList<string>? DefaultOptions = null, bool Route = false)
{
    /// <summary>The option name mods use for off (a mod's data, never shown as text of ours).</summary>
    public const string OffName = "Off";
    /// <summary>An option that only says the mod is on.</summary>
    public const string OnName = "On";

    public static string? FindOff(IReadOnlyList<OptionInfo> options)
    {
        foreach (var o in options)
            if (string.Equals(o.Name.Trim(), OffName, StringComparison.OrdinalIgnoreCase)) return o.Name;
        foreach (var o in options)
            if (!o.IsSong) return o.Name;
        return null;
    }

    public bool IsSongOption(string optionName)
    {
        foreach (var o in Options)
            if (string.Equals(o.Name, optionName, StringComparison.Ordinal)) return o.IsSong;
        return false;
    }

    /// <summary>The game paths of the first option with this name (Penumbra's first-match rule).</summary>
    public IReadOnlyList<string> PathsOf(string optionName)
    {
        foreach (var o in Options)
            if (string.Equals(o.Name, optionName, StringComparison.Ordinal)) return o.GamePaths;
        return Array.Empty<string>();
    }
}

/// <param name="SongFiles">Each .scd game path → its file inside the mod folder, as the mod's Files map writes it (for seeking).</param>
internal sealed record Song(SongKey Key, string ModName, ParsedSongName Parsed, IReadOnlyList<string> GamePaths, SongFlag Flags,
                            IReadOnlyDictionary<string, string>? SongFiles = null)
{
    public bool IsPlayable => Flags == SongFlag.None;
}

/// <summary>A choice another group must have for this option to show (an event jar's show needs its jar on in Event Jars):
/// a cue that picks the option sets it too, in the same temporary write (docs/design/dances-and-vfx.md, "Jar gates").</summary>
internal sealed record OptionCompanion(string Group, string Option);
