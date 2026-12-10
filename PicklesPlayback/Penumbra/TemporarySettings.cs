using System;
using System.Collections.Generic;

namespace PicklesPlayback.Penumbra;

/// <summary>
/// A mod's full settings for Penumbra.SetTemporaryModSettings. Penumbra resets every group a temporary setting leaves
/// out to its default, so each write carries the whole map as read, with one change. Never mutates what it was given.
/// </summary>
internal sealed record TemporarySettings(bool Enabled, int Priority, IReadOnlyDictionary<string, IReadOnlyList<string>> Options)
{
    /// <summary>From GetCurrentModSettingsWithTemp's settings; null (no settings in the collection) is disabled, priority 0, no groups.</summary>
    public static TemporarySettings From((bool Enabled, int Priority, Dictionary<string, List<string>> Options, bool Inherited, bool Temporary)? current)
    {
        if (current is not { } c) return new(false, 0, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (group, options) in c.Options ?? new Dictionary<string, List<string>>())
            map[group] = (options ?? new List<string>()).ToArray();   // an empty multi-select list stays: dropping it would reset the group
        return new(c.Enabled, c.Priority, map);
    }

    public TemporarySettings WithEnabled() => this with { Enabled = true };

    /// <summary>The group set to this one option. Penumbra matches group names ignoring case, so a key differing only in case is replaced, keeping its spelling.</summary>
    public TemporarySettings WithOption(string group, string option)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(Options, StringComparer.Ordinal);
        string key = group;
        foreach (var existing in Options.Keys)
            if (string.Equals(existing, group, StringComparison.OrdinalIgnoreCase)) { key = existing; break; }
        map[key] = new[] { option };
        return this with { Options = map };
    }

    /// <summary>Penumbra.Api's PseudoModSetting: (inherit, enabled, priority, settings). Inherit is always false: true would make Penumbra ignore the rest.</summary>
    public (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>) ToWire() => (false, Enabled, Priority, Options);
}
