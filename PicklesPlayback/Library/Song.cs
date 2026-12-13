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
/// </summary>
internal sealed record OptionInfo(string Name, IReadOnlyList<string> GamePaths, FileKinds Kinds = FileKinds.None,
                                  IReadOnlyList<string>? DancePaths = null, bool HasFiles = false,
                                  IReadOnlyDictionary<string, string>? SongFiles = null, bool HasManipulations = false)
{
    public bool IsSong => GamePaths.Count > 0;

    /// <summary>The option changes nothing but sounds: no dance, VFX or other file and no manipulation (an empty option
    /// counts). A switch between sound-only options can swap the song without a redraw (docs/design/song-swap.md).</summary>
    public bool SoundOnly => (Kinds & ~FileKinds.Song) == 0 && !HasManipulations;

    /// <summary>The option changes nothing but dance and VFX files (.pap/.tmb/.avfx/.atex; an empty option counts): running the
    /// dance emote again can show a change to it without a redraw (docs/design/dance-vfx-swap.md).</summary>
    public bool DanceVfxOnly => (Kinds & ~(FileKinds.Dance | FileKinds.Vfx)) == 0 && !HasManipulations;
    public IReadOnlyList<string> Dances => DancePaths ?? Array.Empty<string>();
}

/// <summary>
/// A Single or Multi group of a mod. <see cref="OffOption"/> is "Off", else the first non-song option, else null (the
/// song rule; dances and VFX use the cue catalog's own). <see cref="DefaultOptions"/>: what Penumbra selects when no
/// setting names the group.
/// </summary>
internal sealed record SongGroup(string ModDirectory, string Name, IReadOnlyList<OptionInfo> Options, string? OffOption,
                                 GroupType Type = GroupType.Single, IReadOnlyList<string>? DefaultOptions = null)
{
    /// <summary>The option name mods use for off (a mod's data, never shown as text of ours).</summary>
    public const string OffName = "Off";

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
