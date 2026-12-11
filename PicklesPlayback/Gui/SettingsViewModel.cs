using System.Collections.Generic;
using PicklesPlayback.Library;
using System;
using System.Linq;
using PicklesPlayback.Emotes;
using PicklesPlayback.Playback;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

/// <summary>Settings window state. The sliders post once, when the drag ends, so a drag doesn't save every frame.</summary>
internal sealed class SettingsViewModel(Action<EditCommand> post)
{
    private bool editing;
    private bool editingRange;

    public float Delay { get; private set; } = Configuration.DefaultDelaySeconds;
    public int EnergyRange { get; private set; } = Configuration.DefaultCompatibleEnergyRange;

    /// <summary>Follows the saved value while the slider isn't being dragged.</summary>
    public void Sync(ControllerSnapshot s)
    {
        if (!editing) Delay = s.DelaySeconds;
        if (!editingRange) EnergyRange = s.CompatibleEnergyRange;
    }

    public void DelayChanged(float value)
    {
        editing = true;
        Delay = Configuration.ClampDelay(value);
    }

    public void DelayDeactivated(ControllerSnapshot s)
    {
        if (!editing) return;
        editing = false;
        if (Delay != s.DelaySeconds) post(new EditCommand.SetDelay(Delay));
    }

    /// <summary>A drag the window closed on never posted; drop it so the sliders show the saved values again.</summary>
    public void WindowClosed() => (editing, editingRange) = (false, false);

    public void EnergyRangeChanged(int value)
    {
        editingRange = true;
        EnergyRange = Configuration.ClampEnergyRange(value);
    }

    public void EnergyRangeDeactivated(ControllerSnapshot s)
    {
        if (!editingRange) return;
        editingRange = false;
        if (EnergyRange != s.CompatibleEnergyRange) post(new EditCommand.SetCompatibleEnergyRange(EnergyRange));
    }

    public void ToggleSongMod(ControllerSnapshot s, string directory)
    {
        var chosen = s.SongMods.Where(m => m.Selected).Select(m => m.Directory).ToList();
        if (!chosen.Remove(directory)) chosen.Add(directory);
        post(new EditCommand.SetSongMods(chosen));
    }

    public void Rescan(bool full) => post(new EditCommand.Rescan(full));

    // ------------------------------------------------------------------ dances & VFX

    /// <summary>The Dances &amp; VFX list shows every found mod, not just ticked and suggested ones.</summary>
    public bool ShowAllCueMods { get; set; }

    public void ToggleCueMod(ControllerSnapshot s, string directory)
    {
        var ticked = s.Cues.Choices.Where(m => m.Ticked).Select(m => m.Directory).ToList();
        if (!ticked.Remove(directory)) ticked.Add(directory);
        post(new EditCommand.SetCueMods(ticked));
    }

    /// <summary>Picking the guessed role clears the override, so a later better guess still applies.</summary>
    public void PickRole(CueGroup g, CueRole role) =>
        post(new EditCommand.SetCueRole(g.Mod, g.Name, role == g.Guess ? null : role));

    /// <summary>Settings just opened (by any route): the Dances &amp; VFX notice is retired.</summary>
    public void WindowOpened() => post(new EditCommand.MarkCueNoticeSeen());

    public void ToggleCueRerun(ControllerSnapshot s) => post(new EditCommand.SetCueRerunEmote(!s.Cues.RerunEmote));

    /// <summary>Ticked mods in tick order, then suggested ones (by name), then, with <paramref name="showAll"/>, the rest.</summary>
    public static (IReadOnlyList<CueModChoice> Shown, int Hidden) CueChecklist(IReadOnlyList<CueModChoice> choices, bool showAll)
    {
        var ticked = choices.Where(c => c.Ticked).ToList();
        var others = choices.Where(c => !c.Ticked)
            .OrderByDescending(c => c.Suggested).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Directory, StringComparer.Ordinal).ToList();
        var shown = ticked.Concat(others.Where(c => showAll || c.Suggested)).ToList();
        return (shown, choices.Count - shown.Count);
    }

    /// <summary>The note after a mod's name: "song mod · 30 songs" or "21 groups", plus "suggested" or "not found".</summary>
    public static string CueModNote(CueModChoice m)
    {
        var parts = new List<string>();
        if (m.Missing) parts.Add(Strings.Cue.NotInstalled);
        else if (m.IsSongMod) parts.Add(string.Format(Strings.Cue.SongModFmt, m.Songs));
        else parts.Add(string.Format(Strings.Cue.GroupsFmt, m.Groups.Count > 0 ? m.Groups.Count : m.CueGroups));
        if (m.Suggested && !m.Ticked) parts.Add(Strings.Cue.Suggested);
        return string.Join(" · ", parts);
    }

    /// <summary>A group row's info: "1 option, always on", "37 options · no Off", "4 options · pick any number".</summary>
    public static string CueGroupInfo(CueGroup g)
    {
        if (g.Locked) return g.Options.Count <= 1 ? Strings.Cue.OneOption : Strings.Cue.HasSongs;
        var parts = new List<string> { string.Format(Strings.Cue.OptionsFmt, g.Options.Count) };
        if (g.Type == GroupType.Multi) parts.Add(Strings.Cue.PickAny);
        else if (g.Role != CueRole.LeaveAlone && !g.HasOff) parts.Add(Strings.Cue.NoOff);
        return string.Join(" · ", parts);
    }

    public static string RoleName(CueRole r) => r switch
    {
        CueRole.Dance => Strings.Cue.RoleDance,
        CueRole.Vfx => Strings.Cue.RoleVfx,
        _ => Strings.Cue.RoleLeave,
    };

    /// <summary>The song-mod cap refusal, shown in settings where the tick was made (it also shows in the queue panel).</summary>
    public static string? SongModMessage(ControllerSnapshot s) =>
        s.EditMessage == Messages.TooManySongMods(Configuration.MaxSongMods) ? s.EditMessage : null;

    /// <summary>A Dances &amp; VFX cap refusal, shown under the list where it was made.</summary>
    public static string? CueModMessage(ControllerSnapshot s) =>
        s.EditMessage == Messages.TooManyCueMods(Configuration.MaxCueMods) || s.EditMessage == Messages.TooManyCueRoles(Configuration.MaxCueRoleOverrides)
            ? s.EditMessage : null;

    /// <summary>Ticked mods first, then most songs, then by name.</summary>
    public static IReadOnlyList<SongModChoice> OrderSongMods(IReadOnlyList<SongModChoice> mods) =>
        mods.OrderByDescending(m => m.Selected).ThenByDescending(m => m.Songs)
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.Directory, StringComparer.Ordinal).ToList();

    public string EmoteFilter { get; set; } = "";

    public void ToggleEmote(ControllerSnapshot s) => post(new EditCommand.SetPlayEmoteEnabled(!(s.PlayEmote ?? PlayEmoteView.Initial).Enabled));

    public void ToggleAutoFilterCompatible(ControllerSnapshot s) => post(new EditCommand.SetAutoFilterCompatible(!s.AutoFilterCompatible));

    public void PickEmote(ushort id)
    {
        post(new EditCommand.SetPlayEmoteId(id));
        EmoteFilter = "";
    }

    public string StopEmoteFilter { get; set; } = "";

    public void ToggleStopEmote(ControllerSnapshot s) => post(new EditCommand.SetStopEmoteEnabled(!(s.StopEmote ?? PlayEmoteView.Initial).Enabled));

    public void PickStopEmote(ushort id)
    {
        post(new EditCommand.SetStopEmoteId(id));
        StopEmoteFilter = "";
    }

    public string ExpressionFilter { get; set; } = "";

    public void ToggleExpression(ControllerSnapshot s) => post(new EditCommand.SetExpressionEmoteEnabled(!(s.ExpressionEmote ?? PlayEmoteView.Initial).Enabled));

    public void PickExpression(ushort id)
    {
        post(new EditCommand.SetExpressionEmoteId(id));
        ExpressionFilter = "";
    }

    public static IReadOnlyList<EmoteChoice> FilterEmotes(IReadOnlyList<EmoteChoice> choices, string filter) =>
        string.IsNullOrWhiteSpace(filter) ? choices
            : choices.Where(c => c.Name.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase)
                              || c.Command.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();

    /// <param name="expressionList">The Expression picker, where a wrong-list id is a non-expression.</param>
    public static string EmotePreview(PlayEmoteView e, bool expressionList = false) =>
        e.Effective != null ? LibraryViewModel.Safe(e.Effective.Label)
        : e.WrongList ? string.Format(expressionList ? Strings.Settings.PreviewNotExpressionFmt : Strings.Settings.PreviewIsExpressionFmt, e.ConfiguredId)
        : e.ConfiguredId != 0 ? string.Format(Strings.Settings.PreviewUnknownFmt, e.ConfiguredId)
        : expressionList ? Strings.Settings.ChooseExpression
        : Strings.Settings.ChooseEmote;

    /// <summary>Warnings under the emote picker, most important first.</summary>
    public static IEnumerable<string> EmoteHints(PlayEmoteView e)
    {
        if (!e.Enabled) yield break;
        if (e.EmotesOff) { yield return Messages.EmotesOff; yield break; }
        if (!e.ListLoaded) { yield return Messages.EmoteListUnreadable; yield break; }
        if (e.DefaultMissing) yield return Messages.EmoteDefaultMissing;
        else if (e.WrongList) yield return Messages.EmoteIsExpression(e.ConfiguredId);
        else if (e.Effective == null && e.ConfiguredId != 0) yield return Messages.EmoteNotInGame(e.ConfiguredId);
        if (e.Unlocked == false) yield return Messages.EmoteNotUnlocked;
    }

    /// <summary>Warnings under the Stop emote picker, most important first; <paramref name="onPlay"/> is the On Play emote's view.</summary>
    public static IEnumerable<string> StopEmoteHints(PlayEmoteView e, PlayEmoteView? onPlay = null)
    {
        if (!e.Enabled) yield break;
        if (e.EmotesOff) { yield return Messages.EmotesOff; yield break; }
        if (!e.ListLoaded) { yield return Messages.EmoteListUnreadable; yield break; }
        if (e.DefaultMissing) yield return Messages.StopEmoteDefaultMissing;
        else if (e.WrongList) yield return Messages.EmoteIsExpression(e.ConfiguredId);
        else if (e.Effective == null && e.ConfiguredId != 0) yield return Messages.EmoteNotInGame(e.ConfiguredId);
        if (e.Effective is { } stop && onPlay is { Enabled: true, Effective: { } play } && stop.Id == play.Id) yield return Messages.StopEmoteSameAsPlay;
        if (e.Unlocked == false) yield return Messages.StopEmoteNotUnlocked;
    }

    /// <summary>Warnings under the Expression picker, most important first.</summary>
    public static IEnumerable<string> ExpressionHints(PlayEmoteView e)
    {
        if (!e.Enabled) yield break;
        if (e.EmotesOff) { yield return Messages.EmotesOff; yield break; }
        if (!e.ListLoaded) { yield return Messages.EmoteListUnreadable; yield break; }
        if (e.Choices.Count == 0) { yield return Messages.ExpressionNoneFound; yield break; }
        if (e.DefaultMissing) yield return Messages.ExpressionDefaultMissing;
        else if (e.WrongList) yield return Messages.ExpressionNotExpression(e.ConfiguredId);
        else if (e.Effective == null && e.ConfiguredId != 0) yield return Messages.EmoteNotInGame(e.ConfiguredId);
        if (e.Unlocked == false) yield return Messages.ExpressionNotUnlocked;
    }

    /// <summary>Which song mod is followed for changes, and why; Warn lines are drawn in the warning colour.</summary>
    public static IReadOnlyList<(string Text, bool Warn)> FollowingText(ControllerSnapshot s)
    {
        var lines = new List<(string, bool)>
        {
            s.Following switch
            {
                { Origin: MainModOrigin.Registry } f => (string.Format(Strings.Settings.FollowingEditorFmt, f.Name), false),
                { } f => (string.Format(Strings.Settings.FollowingMostFmt, f.Name), false),
                null when s.SongMods.Any(m => m.Selected) => (Strings.Settings.NotFollowingNone, false),
                null => (Strings.Settings.NotFollowingNoMod, false),
            },
        };
        if (s.Following != null && s.SongMods.Count(m => m.Selected) > 1)
            lines.Add((Strings.Settings.OtherReRead, false));
        if (s.EditorNote != null) lines.Add((s.EditorNote, true));
        return lines;
    }
}
