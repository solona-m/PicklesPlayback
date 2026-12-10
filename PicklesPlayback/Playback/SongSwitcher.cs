using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Playback;

/// <param name="EntryProblem">The song itself failed (missing mod, group or option), so another song may still work.</param>
/// <param name="Collection">Set when the attempt stopped at the collection lookup.</param>
public sealed record SwitchResult(bool Ok, string? Error, IReadOnlyList<string> Warnings, bool EntryProblem,
                                  CollectionProblem Collection = CollectionProblem.None)
{
    public static SwitchResult Success(IReadOnlyList<string> warnings) => new(true, null, warnings, false);
    public static SwitchResult Fail(string error, bool entryProblem) => new(false, error, Array.Empty<string>(), entryProblem);

    /// <summary>Every Penumbra write this attempt made, in call order, with Penumbra's answer (for the change log).</summary>
    public IReadOnlyList<PenumbraWrite> Writes { get; init; } = [];

    /// <summary>Conflicting groups left on in step 6 because they have no Off option.</summary>
    public IReadOnlyList<(string ModDirectory, string Group)> NoOffGroups { get; init; } = [];

    /// <summary>Where a failed attempt stopped, and Penumbra's answer there.</summary>
    public SwitchStage FailedAt { get; init; }
    public IpcResult FailedResult { get; init; }
}

public enum PenumbraWriteKind { EnableMod, SetOption, SetOptions, RemoveTemporary }

/// <param name="Collection">For tests only: the change log never writes a collection ID.</param>
public sealed record PenumbraWrite(PenumbraWriteKind Kind, Guid Collection, string ModDirectory, string? Group, string? Option, IpcResult Result)
{
    /// <summary>SetOptions: the groups written (a null value drops the key: the group goes back to its default).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>?>? Groups { get; init; }

    /// <summary>SetOptions: the enabled state written, or null when left as it was.</summary>
    public bool? Enabled { get; init; }

    /// <summary>SetOptions: a restore that writes the values back because removing the setting failed.</summary>
    public bool Fallback { get; init; }

    /// <summary>SetOptions: a restore of the values from before Play.</summary>
    public bool Restore { get; init; }

    /// <summary>RemoveTemporary: what the remove found.</summary>
    public TempRemoval Removal { get; init; }
}

public enum SwitchStage { None, NoOffOption, Collection, SettingsRead, Write }

/// <summary>Turns "play this song" into Penumbra calls, in the one order the plan fixes (Decision 6, steps 1-7).</summary>
internal sealed class SongSwitcher(IPenumbraControl penumbra)
{
    public SwitchResult Select(Song song, SongLibrary library)
    {
        var key = song.Key;
        var writes = new List<PenumbraWrite>();
        var noOff = new List<(string, string)>();
        SwitchResult Done(SwitchResult r, SwitchStage stage = SwitchStage.None, IpcResult failed = default) =>
            r with { Writes = writes, NoOffGroups = noOff, FailedAt = stage, FailedResult = failed };

        var coll = penumbra.PlayerCollection();                                              // 1
        if (!coll.Ok) return Done(CollectionFailure(coll), SwitchStage.Collection);

        var read = penumbra.CurrentSettings(coll.Id, key.ModDirectory, song.ModName);         // 2
        if (!read.Result.Ok) return Done(SwitchResult.Fail(read.Result.Message, read.Result.IsEntryProblem), SwitchStage.SettingsRead, read.Result);
        var own = read.State;
        if (own is not { Enabled: true })
        {
            var enabled = penumbra.SetModEnabled(coll.Id, key.ModDirectory, song.ModName);   // 3
            writes.Add(new PenumbraWrite(PenumbraWriteKind.EnableMod, coll.Id, key.ModDirectory, null, null, enabled));
            if (!enabled.Ok) return Done(SwitchResult.Fail(enabled.Message, enabled.IsEntryProblem), SwitchStage.Write, enabled);
            read = penumbra.CurrentSettings(coll.Id, key.ModDirectory, song.ModName);         // 4
            if (!read.Result.Ok) return Done(SwitchResult.Fail(read.Result.Message, read.Result.IsEntryProblem), SwitchStage.SettingsRead, read.Result);
            own = read.State;
        }

        var warnings = new List<string>();
        var conflicts = library.ConflictingGroups(song, dir =>                                // 5
            dir == key.ModDirectory ? own : penumbra.CurrentSettings(coll.Id, dir, ModNameOf(library, dir)).State); // a failed read counts as no settings
        foreach (var c in conflicts)                                                          // 6
        {
            if (c.OffOption == null)
            {
                warnings.Add(Messages.GroupHasNoOff(c.Group.Name));
                noOff.Add((c.Group.ModDirectory, c.Group.Name));
                continue;
            }
            var off = penumbra.SetOption(coll.Id, c.Group.ModDirectory, ModNameOf(library, c.Group.ModDirectory), c.Group.Name, c.OffOption);
            writes.Add(new PenumbraWrite(PenumbraWriteKind.SetOption, coll.Id, c.Group.ModDirectory, c.Group.Name, c.OffOption, off));
            if (off.Ok) continue;
            if (c.Group.ModDirectory == key.ModDirectory) return Done(SwitchResult.Fail(off.Message, off.IsEntryProblem), SwitchStage.Write, off);
            warnings.Add(string.Format(Strings.Queue.TurnOffFailedFmt, c.Group.Name, off.Message));
        }

        var set = penumbra.SetOption(coll.Id, key.ModDirectory, song.ModName, key.GroupName, key.OptionName); // 7
        writes.Add(new PenumbraWrite(PenumbraWriteKind.SetOption, coll.Id, key.ModDirectory, key.GroupName, key.OptionName, set));
        return set.Ok ? Done(SwitchResult.Success(warnings)) : Done(SwitchResult.Fail(set.Message, set.IsEntryProblem), SwitchStage.Write, set);
    }

    /// <summary>Sets the song's group to its Off option (steps 1, 2, then the Off call).</summary>
    public SwitchResult Silence(Song song, SongLibrary library)
    {
        string? off = library.GroupOf(song.Key)?.OffOption;
        if (off == null) return SwitchResult.Fail(Messages.NoOffOption, false) with { FailedAt = SwitchStage.NoOffOption };

        var coll = penumbra.PlayerCollection();
        if (!coll.Ok) return CollectionFailure(coll) with { FailedAt = SwitchStage.Collection };
        var own = penumbra.CurrentSettings(coll.Id, song.Key.ModDirectory, song.ModName);
        if (own.Result.Ok && own.State is not { Enabled: true }) return SwitchResult.Success(Array.Empty<string>()); // already silent
        var r = penumbra.SetOption(coll.Id, song.Key.ModDirectory, song.ModName, song.Key.GroupName, off);
        PenumbraWrite[] writes = [new(PenumbraWriteKind.SetOption, coll.Id, song.Key.ModDirectory, song.Key.GroupName, off, r)];
        return r.Ok ? SwitchResult.Success(Array.Empty<string>()) with { Writes = writes }
                    : SwitchResult.Fail(r.Message, false) with { Writes = writes, FailedAt = SwitchStage.Write, FailedResult = r };
    }

    private static SwitchResult CollectionFailure(CollectionLookup coll) => coll.Problem switch
    {
        CollectionProblem.NoCharacter => new(false, Messages.NoCharacter, Array.Empty<string>(), false, CollectionProblem.NoCharacter),
        CollectionProblem.NoCollection => new(false, Messages.NoCollection, Array.Empty<string>(), false, CollectionProblem.NoCollection),
        _ => new(false, IpcResult.Failed.Message, Array.Empty<string>(), false, CollectionProblem.Failed),
    };

    private static string ModNameOf(SongLibrary library, string dir) =>
        library.Mods.FirstOrDefault(m => m.ModDirectory == dir)?.ModName ?? dir;
}
