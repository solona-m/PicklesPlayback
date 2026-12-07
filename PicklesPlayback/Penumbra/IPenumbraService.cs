using System;
using System.Collections.Generic;

namespace PicklesPlayback.Penumbra;

[Flags]
public enum PenumbraEvents
{
    None = 0, Initialized = 1, Disposed = 2, EnabledChanged = 4,
    /// <summary>A mod was added, deleted or moved, or the mod folder changed.</summary>
    ModsChanged = 8,
}

public enum CollectionState { Unknown, Ok, NoCharacter, NoCollection }

/// <summary>The controller's view of Penumbra: control plus status refresh, mod discovery and events. Framework thread only.</summary>
public interface IPenumbraService : IPenumbraControl
{
    /// <summary>Re-classifies the status (ApiVersion, then enabled state).</summary>
    void Refresh();

    /// <summary>Events seen since the last call (set from any thread, read here).</summary>
    PenumbraEvents TakeEvents();

    /// <summary>Mod folders Penumbra reported as edited since the last call.</summary>
    IReadOnlyCollection<string> TakeEditedMods();

    string? ModDirectory();

    /// <summary>Mod folder name -> mod name, or null when the call failed.</summary>
    IReadOnlyDictionary<string, string>? ModList();

    /// <summary>Group -> (option names, group type), or null when the mod is unknown or the call failed.</summary>
    IReadOnlyDictionary<string, (string[] Options, int Type)>? AvailableSettings(string modDirectory, string modName);
}
