using System;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Penumbra;

public enum PenumbraStatus { Missing, Incompatible, ModsDisabled, Available }

public enum CollectionProblem { None, NoCharacter, NoCollection, Failed }

public readonly record struct CollectionLookup(Guid Id, CollectionProblem Problem)
{
    public bool Ok => Problem == CollectionProblem.None;

    public static CollectionLookup Found(Guid id) =>
        id == Guid.Empty ? new(Guid.Empty, CollectionProblem.NoCollection) : new(id, CollectionProblem.None);

    public static readonly CollectionLookup NoCharacter = new(Guid.Empty, CollectionProblem.NoCharacter);
    public static readonly CollectionLookup Failed = new(Guid.Empty, CollectionProblem.Failed);
}

/// <summary>A Penumbra call result: codes 0 (Success) and 1 (NothingChanged) are success; -1 means the call itself failed.</summary>
public readonly record struct IpcResult(int Code)
{
    public const int CallFailed = -1;

    public bool Ok => Code is 0 or 1;

    /// <summary>The song itself is the problem (mod, group or option missing), so trying another song makes sense.</summary>
    public bool IsEntryProblem => Code is 3 or 4 or 5;

    public string Message => Code switch
    {
        0 or 1 => "",
        CallFailed => Strings.Penumbra.NoAnswer,
        2 => Strings.Penumbra.NoCollection,
        3 => Strings.Penumbra.NoMod,
        4 => Strings.Penumbra.NoPlaylist,
        5 => Strings.Penumbra.NoOption,
        17 => Strings.Penumbra.ShuttingDown,
        19 => Strings.Penumbra.Locked,   // TemporarySettingDisallowed: another plugin's lock; not the song's fault
        _ => string.Format(Strings.Penumbra.ErrorFmt, Code),
    };

    public static readonly IpcResult Success = new(0);
    public static readonly IpcResult Failed = new(CallFailed);
}

/// <summary>A settings read: the call's result, and the state when it succeeded.</summary>
public readonly record struct SettingsRead(IpcResult Result, ModState? State)
{
    public static SettingsRead Of(ModState? state) => new(IpcResult.Success, state);
    public static readonly SettingsRead Failed = new(IpcResult.Failed, null);
}

/// <summary>Everything the engine asks of Penumbra. Framework thread only.</summary>
public interface IPenumbraControl
{
    PenumbraStatus Status { get; }

    CollectionLookup PlayerCollection();

    /// <summary>
    /// The settings in effect, temporary ones included (Cue-cumber's own and unlocked ones). State is null when the mod
    /// has no settings in the collection (disabled, groups at defaults). A successful read also removes Cue-cumber's
    /// temporary settings from any collection the character has left.
    /// </summary>
    SettingsRead CurrentSettings(Guid collection, string modDirectory, string modName);

    /// <summary>
    /// Enables the mod as a Cue-cumber temporary setting that keeps its other groups and priority. The saved collection
    /// is never written.
    /// </summary>
    IpcResult SetModEnabled(Guid collection, string modDirectory, string modName);

    /// <summary>
    /// Selects the option as a Cue-cumber temporary setting that keeps the mod's other groups, enabled state and
    /// priority; the saved collection is never written. Names are passed verbatim.
    /// </summary>
    IpcResult SetOption(Guid collection, string modDirectory, string modName, string group, string option);

    /// <summary>
    /// Removes every Cue-cumber temporary setting in the collection (Penumbra's RemoveAllTemporaryModSettings with
    /// Cue-cumber's key): the song mod's and any playlist it turned off. The player's and other plugins' temporary
    /// settings stay. The saved settings apply again at the next redraw. Code 1: there were none.
    /// </summary>
    IpcResult RestoreSavedSettings(Guid collection);

    /// <summary>RedrawObject(0, Redraw). False if the call failed.</summary>
    bool Redraw();
}
