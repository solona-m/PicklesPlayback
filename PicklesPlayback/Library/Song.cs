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

/// <summary>One option of a Single group as read from disk.</summary>
internal sealed record OptionInfo(string Name, IReadOnlyList<string> GamePaths)
{
    public bool IsSong => GamePaths.Count > 0;
}

/// <summary>A Single group of a song mod. <see cref="OffOption"/> is "Off", else the first non-song option, else null.</summary>
internal sealed record SongGroup(string ModDirectory, string Name, IReadOnlyList<OptionInfo> Options, string? OffOption)
{
    public static string? FindOff(IReadOnlyList<OptionInfo> options)
    {
        foreach (var o in options)
            if (string.Equals(o.Name.Trim(), "Off", StringComparison.OrdinalIgnoreCase)) return o.Name;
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

internal sealed record Song(SongKey Key, string ModName, ParsedSongName Parsed, IReadOnlyList<string> GamePaths, SongFlag Flags)
{
    public bool IsPlayable => Flags == SongFlag.None;
}
