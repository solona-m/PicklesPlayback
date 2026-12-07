using System;
using PicklesPlayback.Library;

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
        CallFailed => "Penumbra didn't answer",
        2 => "Penumbra couldn't find the collection",
        3 => "Penumbra couldn't find the mod (reload it in Penumbra)",
        4 => "Penumbra couldn't find the playlist (reload the mod in Penumbra)",
        5 => "Penumbra couldn't find the song option (reload the mod in Penumbra)",
        17 => "Penumbra is shutting down",
        _ => $"Penumbra error {Code}",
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

    /// <summary>State is null when the mod has no settings in the collection (disabled, groups at defaults).</summary>
    SettingsRead CurrentSettings(Guid collection, string modDirectory, string modName);

    IpcResult SetModEnabled(Guid collection, string modDirectory, string modName);

    /// <summary>Names are passed verbatim: Penumbra matches them ordinally.</summary>
    IpcResult SetOption(Guid collection, string modDirectory, string modName, string group, string option);

    /// <summary>RedrawObject(0, Redraw). False if the call failed.</summary>
    bool Redraw();
}
