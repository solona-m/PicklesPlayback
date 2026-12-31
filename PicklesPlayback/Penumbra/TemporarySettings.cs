using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Penumbra;

/// <summary>
/// A mod's full settings for Penumbra.SetTemporaryModSettings. Penumbra resets every group a temporary setting leaves
/// out to its default, so each write carries the whole map as read, with one change; a mod with very
/// many groups is written another way to the same result (PenumbraIpc.WriteMany). Never mutates what it was given.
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

    public TemporarySettings WithEnabled(bool enabled) => this with { Enabled = enabled };

    /// <summary>
    /// Several groups set at once: each key matches an existing group ignoring case (its spelling kept); a null value
    /// drops the key (the group goes back to its default); an empty list stays (a Multi group with nothing on).
    /// </summary>
    public TemporarySettings WithOptions(IReadOnlyDictionary<string, IReadOnlyList<string>?> groups)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(Options, StringComparer.Ordinal);
        foreach (var (group, options) in groups)
        {
            string key = group;
            foreach (var existing in map.Keys)
                if (string.Equals(existing, group, StringComparison.OrdinalIgnoreCase)) { key = existing; break; }
            if (options == null) map.Remove(key);
            else map[key] = options.ToArray();
        }
        return this with { Options = map };
    }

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

    /// <summary>Past this many groups a write names only the groups Penumbra wouldn't fill in right by itself.</summary>
    public const int ManyGroups = 500;

    /// <summary>These settings with only the groups that <paramref name="other"/> doesn't have at the same value.</summary>
    public TemporarySettings DifferentFrom(TemporarySettings other)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (group, options) in Options)
            if (!other.Options.TryGetValue(group, out var o) || !Same(options, o)) map[group] = options;
        return this with { Options = map };
    }

    /// <summary>These settings with only the groups named in either of the two.</summary>
    public TemporarySettings Only(TemporarySettings a, TemporarySettings b) =>
        this with { Options = Options.Where(o => a.Options.ContainsKey(o.Key) || b.Options.ContainsKey(o.Key)).ToDictionary(o => o.Key, o => o.Value, StringComparer.Ordinal) };

    // A multi-select's order says nothing.
    private static bool Same(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Count == 1 && b.Count == 1 ? string.Equals(a[0], b[0], StringComparison.Ordinal) : a.ToHashSet(StringComparer.Ordinal).SetEquals(b);

    /// <summary>Penumbra.Api's PseudoModSetting: (inherit, enabled, priority, settings). Inherit is always false: true would make Penumbra ignore the rest.</summary>
    public (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>) ToWire() => (false, Enabled, Priority, Options);
}
