using System;

namespace PicklesPlayback.Honorific;

/// <summary>Missing: not installed or not loaded (any call throws). Incompatible: another API major. Available: usable.</summary>
public enum HonorificStatus { Missing, Incompatible, Available }

/// <summary>Honorific's lifecycle events since the last take.</summary>
[Flags]
public enum HonorificEvents { None = 0, Ready = 1, Disposing = 2 }

/// <summary>
/// The Honorific plugin, as Cue-cumber uses it: the local player's IPC title only (docs/design/honorific-title.md).
/// Framework thread only.
/// </summary>
internal interface IHonorificService
{
    HonorificStatus Status { get; }

    /// <summary>Asks Honorific's API version and sets <see cref="Status"/>.</summary>
    void Refresh();

    /// <summary>Honorific is unloading: Missing, without calling it.</summary>
    void MarkGone();

    HonorificEvents TakeEvents();

    /// <summary>Sets the local player's title; false when the call threw.</summary>
    bool SetLocalTitle(string title, bool above);

    /// <summary>Removes the local player's IPC title, so Honorific shows the player's own; false when the call threw.</summary>
    bool ClearLocalTitle();
}

/// <summary>No Honorific: always Missing, every call a no-op.</summary>
internal sealed class NullHonorific : IHonorificService
{
    public HonorificStatus Status => HonorificStatus.Missing;
    public void Refresh() { }
    public void MarkGone() { }
    public HonorificEvents TakeEvents() => HonorificEvents.None;
    public bool SetLocalTitle(string title, bool above) => false;
    public bool ClearLocalTitle() => false;
}
