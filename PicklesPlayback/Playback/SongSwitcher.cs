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
}

/// <summary>Turns "play this song" into Penumbra calls, in the one order the plan fixes (Decision 6, steps 1-7).</summary>
internal sealed class SongSwitcher(IPenumbraControl penumbra)
{
    public SwitchResult Select(Song song, SongLibrary library)
    {
        var key = song.Key;
        var coll = penumbra.PlayerCollection();                                              // 1
        if (!coll.Ok) return CollectionFailure(coll);

        var read = penumbra.CurrentSettings(coll.Id, key.ModDirectory, song.ModName);         // 2
        if (!read.Result.Ok) return SwitchResult.Fail(read.Result.Message, read.Result.IsEntryProblem);
        var own = read.State;
        if (own is not { Enabled: true })
        {
            var enabled = penumbra.SetModEnabled(coll.Id, key.ModDirectory, song.ModName);   // 3
            if (!enabled.Ok) return SwitchResult.Fail(enabled.Message, enabled.IsEntryProblem);
            read = penumbra.CurrentSettings(coll.Id, key.ModDirectory, song.ModName);         // 4
            if (!read.Result.Ok) return SwitchResult.Fail(read.Result.Message, read.Result.IsEntryProblem);
            own = read.State;
        }

        var warnings = new List<string>();
        var conflicts = library.ConflictingGroups(song, dir =>                                // 5
            dir == key.ModDirectory ? own : penumbra.CurrentSettings(coll.Id, dir, ModNameOf(library, dir)).State); // a failed read counts as no settings
        foreach (var c in conflicts)                                                          // 6
        {
            if (c.OffOption == null) { warnings.Add(Messages.GroupHasNoOff(c.Group.Name)); continue; }
            var off = penumbra.SetOption(coll.Id, c.Group.ModDirectory, ModNameOf(library, c.Group.ModDirectory), c.Group.Name, c.OffOption);
            if (off.Ok) continue;
            if (c.Group.ModDirectory == key.ModDirectory) return SwitchResult.Fail(off.Message, off.IsEntryProblem);
            warnings.Add(string.Format(Strings.Queue.TurnOffFailedFmt, c.Group.Name, off.Message));
        }

        var set = penumbra.SetOption(coll.Id, key.ModDirectory, song.ModName, key.GroupName, key.OptionName); // 7
        return set.Ok ? SwitchResult.Success(warnings) : SwitchResult.Fail(set.Message, set.IsEntryProblem);
    }

    /// <summary>Sets the song's group to its Off option (steps 1, 2, then the Off call).</summary>
    public SwitchResult Silence(Song song, SongLibrary library)
    {
        string? off = library.GroupOf(song.Key)?.OffOption;
        if (off == null) return SwitchResult.Fail(Messages.NoOffOption, false);

        var coll = penumbra.PlayerCollection();
        if (!coll.Ok) return CollectionFailure(coll);
        var own = penumbra.CurrentSettings(coll.Id, song.Key.ModDirectory, song.ModName);
        if (own.Result.Ok && own.State is not { Enabled: true }) return SwitchResult.Success(Array.Empty<string>()); // already silent
        var r = penumbra.SetOption(coll.Id, song.Key.ModDirectory, song.ModName, song.Key.GroupName, off);
        return r.Ok ? SwitchResult.Success(Array.Empty<string>()) : SwitchResult.Fail(r.Message, false);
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
