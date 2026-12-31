using System;
using System.Collections.Generic;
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
    public const int CollectionMissing = 2;

    public bool Ok => Code is 0 or 1;

    /// <summary>The song itself is the problem (mod, group or option missing), so trying another song makes sense.</summary>
    public bool IsEntryProblem => Code is 3 or 4 or 5;

    public string Message => Code switch
    {
        0 or 1 => "",
        CallFailed => Strings.Penumbra.NoAnswer,
        CollectionMissing => Strings.Penumbra.NoCollection,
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

/// <summary>What <see cref="IPenumbraControl.SetOptionsIfOurs"/> did.</summary>
public enum TempWrite
{
    /// <summary>Cue-cumber's setting was there and the values are written.</summary>
    Written,
    /// <summary>No temporary setting on the mod: nothing written, so none is created.</summary>
    NoneThere,
    /// <summary>The temporary setting there is someone else's: left alone.</summary>
    NotOurs,
    /// <summary>The ownership query failed: nothing written.</summary>
    QueryFailed,
    /// <summary>The query found Cue-cumber's setting but the write failed.</summary>
    WriteFailed,
}

/// <summary>What removing Cue-cumber's temporary setting on a mod found.</summary>
public enum TempRemoval
{
    /// <summary>Cue-cumber's setting was there and is gone.</summary>
    Removed,
    /// <summary>No temporary setting on the mod.</summary>
    NoneThere,
    /// <summary>The temporary setting there is someone else's: left alone.</summary>
    NotOurs,
    /// <summary>The query or the remove failed.</summary>
    Failed,
}

/// <summary>What <see cref="IPenumbraControl.SetSeekRedirect"/> did. It removes the earlier seek mod, then adds the new one.</summary>
public enum SeekRedirectOutcome
{
    /// <summary>The new seek mod is in place.</summary>
    Set,
    /// <summary>Removing the earlier one failed: nothing was added, and the earlier one (if any) is still there.</summary>
    RemoveFailed,
    /// <summary>Nothing was there, and adding failed: no seek mod.</summary>
    AddFailed,
    /// <summary>The earlier one was removed, then adding failed: no seek mod any more.</summary>
    AddFailedAfterRemove,
    /// <summary>The dance redirect only: the same files are mapped there already; no call was made.</summary>
    Unchanged,
}

/// <summary>A seek redirect's outcome, and Penumbra's answer to the call that decided it.</summary>
public readonly record struct SeekRedirect(SeekRedirectOutcome Outcome, IpcResult Result);

/// <summary>A title scroller mod's outcome (as a seek's), and Penumbra's answer to the call that decided it.</summary>
public readonly record struct TitleVfxSet(SeekRedirectOutcome Outcome, IpcResult Result);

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
    /// Sets several groups at once (and, when <paramref name="enabled"/> isn't null, the enabled state) as one Cue-cumber
    /// temporary setting that keeps the mod's other groups and priority. A null group value drops the key, so the group
    /// goes back to its default. The saved collection is never written.
    /// </summary>
    IpcResult SetOptions(Guid collection, string modDirectory, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>?> groups, bool? enabled);

    /// <summary>
    /// Removes the mod's temporary setting only when it's Cue-cumber's: queries first, and leaves another source's
    /// setting alone (a remove would also clear other unlocked settings). The saved collection is never written.
    /// </summary>
    (TempRemoval Outcome, IpcResult Result) RemoveOwnTemporary(Guid collection, string modDirectory, string modName);

    /// <summary>
    /// Writes values back as <see cref="SetOptions"/> does, only over Cue-cumber's own temporary setting: queries
    /// first; another source's setting, or none, is left as it is (nothing written).
    /// </summary>
    (TempWrite Outcome, IpcResult Result) SetOptionsIfOurs(Guid collection, string modDirectory, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>?> groups, bool? enabled);

    /// <summary>
    /// Removes every Cue-cumber temporary setting in the collection (Penumbra's RemoveAllTemporaryModSettings with
    /// Cue-cumber's key): the song mod's and any playlist it turned off. The player's and other plugins' temporary
    /// settings stay. The saved settings apply again at the next redraw. Code 1: there were none.
    /// </summary>
    IpcResult RestoreSavedSettings(Guid collection);

    /// <summary>
    /// As <see cref="RestoreSavedSettings"/>, for every collection Cue-cumber wrote to, so it needs no character. Code 1
    /// when there is none; otherwise the first failure (that collection stays tracked), or Success. A collection that no
    /// longer exists counts as done.
    /// </summary>
    IpcResult RestoreSavedSettingsEverywhere();

    /// <summary>RedrawObject(0, Redraw). False if the call failed.</summary>
    bool Redraw();

    /// <summary>
    /// Points game paths at files the plugin wrote (a seek's cut), as Cue-cumber's seek temporary mod in the collection:
    /// removes the earlier one (tag and priority), then adds the new one. A temporary mod is never saved. On Set the
    /// collection is tracked; on an add failure it isn't.
    /// </summary>
    SeekRedirect SetSeekRedirect(Guid collection, IReadOnlyDictionary<string, string> files);

    /// <summary>
    /// Removes the seek temporary mod from every collection it was added to this session (no character needed). Code 1
    /// when none is tracked; otherwise the first failure, or Success. A collection whose removal succeeds is untracked.
    /// </summary>
    IpcResult RemoveSeekRedirects();

    /// <summary>
    /// Points game paths at a cued dance's own files, as Cue-cumber's dance temporary mod in the collection
    /// (docs/design/dances-and-vfx.md, "Which dance wins"): above every real mod, below a seek's and a try's. Never saved.
    /// The same map in the same collection is <see cref="SeekRedirectOutcome.Unchanged"/>, without a call. This class alone
    /// knows what is mapped: a collection change or a Penumbra restart forgets it, so the next set maps it again.
    /// </summary>
    SeekRedirect SetDanceRedirect(Guid collection, IReadOnlyDictionary<string, string> files);

    /// <summary>
    /// Removes the dance temporary mod from every collection holding it (no character needed). Code 1, without a call,
    /// when none is tracked; otherwise the first failure, or Success. A refused removal stays tracked.
    /// </summary>
    IpcResult RemoveDanceRedirects();

    /// <summary>A dance temporary mod is tracked.</summary>
    bool HasDanceRedirect { get; }

    /// <summary>
    /// Points game paths at the title scroller's files as a new Cue-cumber title temporary mod named <paramref name="tag"/>
    /// in the collection (docs/design/title-scroller.md): removes the tracked one there first, then adds the new one, at
    /// the lowest priority, so any mod that maps the same path wins. A temporary mod is never saved. On Set the tag is
    /// tracked; title mods tracked in other collections are removed (a collection change).
    /// </summary>
    TitleVfxSet SetTitleVfx(Guid collection, string tag, IReadOnlyDictionary<string, string> files);

    /// <summary>
    /// Removes every tracked title temporary mod (no character needed). Code 1 when none is tracked; otherwise the first
    /// failure, or Success. A collection whose removal succeeds is untracked.
    /// </summary>
    IpcResult RemoveTitleVfx();

    /// <summary>
    /// Removes an untracked title temporary mod by its tag (a previous session's, found through
    /// <see cref="ResolvePlayerPath"/>). Changes no tracking. False if Penumbra refused or the call failed.
    /// </summary>
    bool RemoveTitleVfxTag(Guid collection, string tag);

    /// <summary>The file the game path resolves to for the local player (Penumbra.ResolvePlayerPath), or null if the call failed.</summary>
    string? ResolvePlayerPath(string gamePath);
}
