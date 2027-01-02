using System;
using System.Collections.Generic;

namespace PicklesPlayback.Penumbra;

/// <summary>Who holds a temporary setting on a mod in a collection.</summary>
public readonly record struct TempHolder(bool Any, bool Ours, string Source)
{
    public static readonly TempHolder None = new(false, false, "");
}

/// <summary>
/// The DJ mod updater's Penumbra calls (docs/adr/0002-dj-mod-updates-write-the-mod.md). Unlike <see cref="IPenumbraControl"/>,
/// these change saved state: they reload a mod after its files changed and re-select a collection's saved choices
/// when an update moved options around. Nothing else in Cue-cumber may use them. Framework thread only.
/// </summary>
public interface IPenumbraModAdmin
{
    PenumbraStatus Status { get; }

    string? ModDirectory();

    IReadOnlyDictionary<string, string>? ModList();

    /// <summary>Every collection (Id → name), or null when the call failed.</summary>
    IReadOnlyDictionary<Guid, string>? Collections();

    /// <summary>
    /// The collection's own saved choices for the mod (group → option names), not inherited and not temporary. Null when
    /// the collection has none of its own (inherits) or the call failed (<paramref name="ok"/> false).
    /// </summary>
    Dictionary<string, List<string>>? OwnSettings(Guid collection, string modDirectory, string modName, out bool ok);

    /// <summary>Saves a choice (Penumbra's TrySetModSettings). False when Penumbra refused or the call failed.</summary>
    bool SaveChoice(Guid collection, string modDirectory, string modName, string group, IReadOnlyList<string> options);

    /// <summary>Re-reads the mod from disk (Penumbra's ReloadMod). False when Penumbra refused or the call failed.</summary>
    bool Reload(string modDirectory, string modName);

    /// <summary>
    /// Has Penumbra load a mod folder it doesn't list (its AddMod), after the updater put a missing meta.json back. Never for a
    /// listed mod: Penumbra would list it twice. True: the call worked; only <see cref="ModList"/> says whether the mod loaded.
    /// </summary>
    bool AddMod(string modDirectory);

    /// <summary>The temporary setting on the mod in the collection, if any, and whose.</summary>
    TempHolder TemporaryHolder(Guid collection, string modDirectory, string modName);

    /// <summary>Removes Cue-cumber's own temporary setting on the mod (another source's stays).</summary>
    bool RemoveOwnTemporary(Guid collection, string modDirectory, string modName);
}
