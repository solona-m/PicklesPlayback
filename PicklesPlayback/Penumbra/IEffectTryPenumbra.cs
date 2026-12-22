using System;
using System.Collections.Generic;

namespace PicklesPlayback.Penumbra;

/// <summary>What an effect try saw happen in Penumbra since it last asked.</summary>
[Flags]
public enum TryPenumbraEvents
{
    None = 0,
    /// <summary>Penumbra redrew the local player: anything spawned on the old draw object is gone.</summary>
    PlayerRedrawn = 1,
    /// <summary>Penumbra was disposed or initialized: its temporary mods are gone too.</summary>
    Reloaded = 2,
}

/// <summary>
/// The Penumbra calls an effect try makes (docs/design/effect-browser.md, "Trying an effect"): a hidden temporary mod
/// in every collection that serves the tried effect's files, as VFXEditor does. Temporary mods are never saved.
/// Framework thread only, except that the events are flagged from any thread.
/// </summary>
public interface IEffectTryPenumbra
{
    PenumbraStatus Status { get; }

    CollectionLookup PlayerCollection();

    SettingsRead CurrentSettings(Guid collection, string modDirectory, string modName);

    /// <summary>
    /// Serves the files (lower-case game path → rooted file) as Cue-cumber's try temporary mod in every collection: removes
    /// any earlier one first (<see cref="RemoveEffectTryAll"/>), then adds. The add's result.
    /// </summary>
    IpcResult SetEffectTry(IReadOnlyDictionary<string, string> files);

    /// <summary>Removes Cue-cumber's try temporary mod from every collection, whether or not one was added this session. NothingChanged is OK.</summary>
    IpcResult RemoveEffectTryAll();

    /// <summary>The file the game path resolves to for the local player, or null if the call failed.</summary>
    string? ResolvePlayerPath(string gamePath);

    TryPenumbraEvents TakeTryEvents();
}
