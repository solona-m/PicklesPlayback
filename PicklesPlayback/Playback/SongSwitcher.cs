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

    /// <summary>The switch changed sounds only: no mod enabled, and the options replaced and written (the song's and
    /// any conflict turned Off) are all <see cref="OptionInfo.SoundOnly"/>. Such a switch may swap the song without a
    /// redraw (docs/design/song-swap.md). False on a failure, and when a previous selection is unknown.</summary>
    public bool SoundOnly { get; init; }
}

public enum PenumbraWriteKind { EnableMod, SetOption, SetOptions, RemoveTemporary, RemoveOwnTemporary, SetDanceRedirect, RemoveDanceRedirect }

/// <param name="Collection">For tests only: the change log never writes a collection ID.</param>
/// <param name="ModDirectory">"" for <see cref="PenumbraWriteKind.RemoveTemporary"/>, which covers the whole collection.</param>
public sealed record PenumbraWrite(PenumbraWriteKind Kind, Guid Collection, string ModDirectory, string? Group, string? Option, IpcResult Result)
{
    /// <summary>SetOptions: the groups written (a null value drops the key: the group goes back to its default).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>?>? Groups { get; init; }

    /// <summary>SetOptions: the enabled state written, or null when left as it was.</summary>
    public bool? Enabled { get; init; }

    /// <summary>SetOptions: a restore that writes the values back because removing the setting failed.</summary>
    public bool Fallback { get; init; }

    /// <summary>SetDanceRedirect: the map also points the dance's own music at the song.</summary>
    public bool PlaysSong { get; init; }

    /// <summary>SetDanceRedirect: the map also has copies of the dance that call the DJ mod's effects.</summary>
    public bool ShowsEffects { get; init; }

    /// <summary>SetDanceRedirect: ...and one of them stands at a venue's booth.</summary>
    public bool MovesDance { get; init; }

    /// <summary>SetOptions: a restore of the values from before Play.</summary>
    public bool Restore { get; init; }

    /// <summary>RemoveOwnTemporary: what the remove found.</summary>
    public TempRemoval Removal { get; init; }
}

public enum SwitchStage { None, Collection, SettingsRead, Write }

/// <summary>Turns "play this song" into Penumbra calls, in one fixed order: the song's own mod first, so a refused one
/// (locked by another plugin, say) leaves every other mod, and the song still playing, as it was.</summary>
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
        bool soundOnly = true;
        if (own is not { Enabled: true })
        {
            soundOnly = false;   // enabling a mod changes everything it holds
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
        var others = new List<Conflict>();
        foreach (var c in conflicts)                                                          // 6
        {
            if (c.OffOption == null)
            {
                warnings.Add(Messages.GroupHasNoOff(c.Group.Name));
                noOff.Add((c.Group.ModDirectory, c.Group.Name));
                continue;
            }
            soundOnly &= IsSoundOnly(c.Group, c.Selected) && IsSoundOnly(c.Group, c.OffOption);
            if (c.Group.ModDirectory != key.ModDirectory) { others.Add(c); continue; }
            var off = TurnOff(c);
            if (!off.Ok) return Done(SwitchResult.Fail(off.Message, off.IsEntryProblem), SwitchStage.Write, off);
        }

        if (library.GroupOf(key) is { } group)
        {
            string? previous = own?.SelectedIn(key.GroupName) ?? group.DefaultOptions?.FirstOrDefault();
            soundOnly &= IsSoundOnly(group, previous) && IsSoundOnly(group, key.OptionName);
        }
        else soundOnly = false;
        var set = penumbra.SetOption(coll.Id, key.ModDirectory, song.ModName, key.GroupName, key.OptionName); // 7
        writes.Add(new PenumbraWrite(PenumbraWriteKind.SetOption, coll.Id, key.ModDirectory, key.GroupName, key.OptionName, set));
        if (!set.Ok) return Done(SwitchResult.Fail(set.Message, set.IsEntryProblem), SwitchStage.Write, set);

        foreach (var c in others)                                                             // 8: the song is on, so a refusal only warns
        {
            var off = TurnOff(c);
            if (!off.Ok) warnings.Add(string.Format(Strings.Queue.TurnOffFailedFmt, c.Group.Name, off.Message));
        }
        return Done(SwitchResult.Success(warnings)) with { SoundOnly = soundOnly };

        IpcResult TurnOff(Conflict c)
        {
            string dir = c.Group.ModDirectory, option = c.OffOption!;
            var off = penumbra.SetOption(coll.Id, dir, ModNameOf(library, dir), c.Group.Name, option);
            writes.Add(new PenumbraWrite(PenumbraWriteKind.SetOption, coll.Id, dir, c.Group.Name, option, off));
            return off;
        }
    }

    // The first option with this name (Penumbra's first-match rule); an unknown name is not sound-only.
    private static bool IsSoundOnly(SongGroup group, string? option)
    {
        if (option == null) return false;
        foreach (var o in group.Options)
            if (string.Equals(o.Name, option, StringComparison.Ordinal)) return o.SoundOnly;
        return false;
    }

    /// <summary>Removes Cue-cumber's temporary settings in the character's collection, so the saved settings apply at the
    /// next redraw. Without a character (a loading screen, a logout): in every collection it wrote to.</summary>
    public SwitchResult Silence()
    {
        var coll = penumbra.PlayerCollection();
        var r = coll.Ok ? penumbra.RestoreSavedSettings(coll.Id) : penumbra.RestoreSavedSettingsEverywhere();
        PenumbraWrite[] writes = [new(PenumbraWriteKind.RemoveTemporary, coll.Id, "", null, null, r)];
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
