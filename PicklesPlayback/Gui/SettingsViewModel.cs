using System.Collections.Generic;
using PicklesPlayback.Library;
using System;
using System.Linq;
using PicklesPlayback.Emotes;
using PicklesPlayback.Playback;
using PicklesPlayback.PlayerSync;
using PicklesPlayback.Localization;
using PicklesPlayback.TitleVfx;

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

    /// <summary>A drag the window closed on never posted; drop it so the sliders show the saved values again. The mod searches clear too.</summary>
    public void WindowClosed()
    {
        (editing, editingRange) = (false, false);
        CueModFilter = "";
        SongModFilter = "";
    }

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

    // ------------------------------------------------------------------ the mod dropdowns

    /// <summary>The Dances &amp; VFX dropdown's search; cleared when the dropdown or the window closes.</summary>
    public string CueModFilter { get; set; } = "";

    /// <summary>The Song mods dropdown's search; cleared when the dropdown or the window closes.</summary>
    public string SongModFilter { get; set; } = "";

    /// <summary>Rows a mod dropdown shows before its list scrolls.</summary>
    public const int PickerRowsShown = 12;

    public static float PickerListHeight(int rows, float rowHeight) => Math.Min(rows, PickerRowsShown) * rowHeight;

    /// <summary>The dropdown popup's height cap: every part, its padding and one row of slack, so only the list scrolls.</summary>
    public static float PickerPopupMaxHeight(float searchHeight, float textHeight, float buttonHeight, float listHeight, float paddingY, float rowHeight) =>
        searchHeight + textHeight + buttonHeight + listHeight + 2 * paddingY + rowHeight;

    /// <summary>Every choice, most dances and VFX first, then by name, then by folder. Ticking never moves a row.</summary>
    public static IReadOnlyList<CueModChoice> CuePickerOrder(IReadOnlyList<CueModChoice> choices) =>
        choices.OrderByDescending(c => c.CueOptions).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Directory, StringComparer.Ordinal).ToList();

    /// <summary>The ticked mods, in the dropdown's order (the saved tick order is untouched).</summary>
    public static IReadOnlyList<CueModChoice> TickedCueMods(IReadOnlyList<CueModChoice> choices) =>
        CuePickerOrder(choices.Where(c => c.Ticked).ToList());

    /// <summary>Most songs first, then by name, then by folder. Choosing never moves a row.</summary>
    public static IReadOnlyList<SongModChoice> SongPickerOrder(IReadOnlyList<SongModChoice> mods) =>
        mods.OrderByDescending(m => m.Songs).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => m.Directory, StringComparer.Ordinal).ToList();

    public static IReadOnlyList<CueModChoice> FilterCueMods(IReadOnlyList<CueModChoice> mods, string filter) =>
        Filter(mods, filter, m => m.Name, m => m.Directory);

    public static IReadOnlyList<SongModChoice> FilterSongMods(IReadOnlyList<SongModChoice> mods, string filter) =>
        Filter(mods, filter, m => m.Name, m => m.Directory);

    // Name or folder, ignoring case; a blank search keeps every row.
    private static IReadOnlyList<T> Filter<T>(IReadOnlyList<T> list, string filter, Func<T, string> name, Func<T, string> dir) =>
        string.IsNullOrWhiteSpace(filter) ? list
            : list.Where(x => name(x).Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase)
                           || dir(x).Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();

    /// <summary>A closed dropdown: "Ticked: 2 of 5".</summary>
    public static string PickerPreview(int ticked, int total) => string.Format(Strings.Settings.PickerCountFmt, ticked, total);

    /// <summary>The count before a Dances &amp; VFX row; null (blank) for a ticked mod not read yet, whose 0 would be wrong.</summary>
    public static int? CueCountCell(CueModChoice m) => m.Ticked && !m.Missing && m.Groups.Count == 0 ? null : m.CueOptions;

    // ------------------------------------------------------------------ dances & VFX

    public void ToggleCueMod(ControllerSnapshot s, string directory)
    {
        var ticked = s.Cues.Choices.Where(m => m.Ticked).Select(m => m.Directory).ToList();
        if (!ticked.Remove(directory)) ticked.Add(directory);
        post(new EditCommand.SetCueMods(ticked));
    }

    /// <summary>Picking the guessed role clears the override, so a later better guess still applies.</summary>
    public void PickRole(CueGroup g, CueRole role) =>
        post(new EditCommand.SetCueRole(g.Mod, g.Name, role == g.Guess ? null : role));

    /// <summary>Settings just opened (by any route): the Dances &amp; VFX notice is retired, and the Mods tab comes to the front.</summary>
    public void WindowOpened()
    {
        post(new EditCommand.MarkCueNoticeSeen());
        modsTabRequest = true;
    }

    /// <summary>An "Open settings" button while the window is already open: the Mods tab comes to the front.</summary>
    public void ShowModsTab() => modsTabRequest = true;

    private bool modsTabRequest;

    /// <summary>True once after each <see cref="WindowOpened"/> or <see cref="ShowModsTab"/>: the frame the Mods tab is brought to the front.</summary>
    public bool TakeModsTabRequest()
    {
        bool r = modsTabRequest;
        modsTabRequest = false;
        return r;
    }

    public void ToggleCueRerun(ControllerSnapshot s) => post(new EditCommand.SetCueRerunEmote(!s.Cues.RerunEmote));

    /// <summary>
    /// The note after a mod's name: "not found", or "song mod · 30 songs"; then, <paramref name="withCount"/>, "dances &amp; VFX: 7"
    /// (never for a ticked mod not read yet); then "suggested" for an unticked suggestion. May be empty.
    /// </summary>
    public static string CueModNote(CueModChoice m, bool withCount = true)
    {
        var parts = new List<string>();
        if (m.Missing) parts.Add(Strings.Cue.NotInstalled);
        else if (m.IsSongMod) parts.Add(string.Format(Strings.Cue.SongModFmt, m.Songs));
        if (withCount && CueCountCell(m) != null && !m.Missing) parts.Add(string.Format(Strings.Cue.DancesVfxFmt, m.CueOptions));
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

    public void ToggleHonorificTitle(ControllerSnapshot s) => post(new EditCommand.SetHonorificTitle(!s.HonorificTitleEnabled));

    public void ToggleHonorificAbove(ControllerSnapshot s) => post(new EditCommand.SetHonorificTitleAbove(!s.HonorificTitleAbove));

    public void ToggleTitleVfx(ControllerSnapshot s) => post(new EditCommand.SetTitleVfx(!s.TitleVfxEnabled));

    public void ToggleSongSwap(ControllerSnapshot s) => post(new EditCommand.SetSongSwap(!s.SongSwapEnabled));

    // Player Sync's token refresh (docs/design/player-sync-token-refresh.md). Not yet published (null) shows unticked, so
    // a click posts on, matching what was shown.
    public void ToggleRenewPlayerSyncToken(ControllerSnapshot s) => post(new EditCommand.SetRenewPlayerSyncToken(s.RenewPlayerSyncToken != true));

    /// <summary>Drawn ticked only when the runtime allows it: an unchecked runtime shows it off, whatever is saved.</summary>
    public static bool RenewPlayerSyncTicked(ControllerSnapshot s, bool available) => available && s.RenewPlayerSyncToken == true;

    public static string? RenewPlayerSyncHint(Version runtime) =>
        PlayerSyncTokenRefresh.RuntimeSupported(runtime) ? null : string.Format(Strings.Settings.RenewPlayerSyncUnavailableFmt, runtime);

    // Dances and VFX without a redraw (docs/design/dance-vfx-swap.md).
    public void ToggleCueSwap(ControllerSnapshot s) => post(new EditCommand.SetCueSwap(!s.CueSwapEnabled));

    public void PickCueSwapMode(DanceRerunMode mode) => post(new EditCommand.SetCueSwapMode(mode));

    public string CueSwapEmoteFilter { get; set; } = "";

    public void PickCueSwapEmote(ushort id)
    {
        post(new EditCommand.SetCueSwapEmoteId(id));
        CueSwapEmoteFilter = "";
    }

    /// <summary>Why the chosen emote won't run, under its picker (only in the chosen-emote mode). <paramref name="loops"/>:
    /// false when the chosen emote is known not to loop.</summary>
    public static IEnumerable<string> CueSwapEmoteHints(PlayEmoteView e, bool? loops)
    {
        if (!e.Enabled) yield break;
        if (e.EmotesOff) { yield return Messages.EmotesOff; yield break; }
        if (!e.ListLoaded) { yield return Messages.EmoteListUnreadable; yield break; }
        if (e.ConfiguredId == 0) { yield return Strings.Settings.CueSwapEmoteNone; yield break; }
        if (e.WrongList) { yield return Messages.EmoteIsExpression(e.ConfiguredId); yield break; }
        if (e.Effective == null) { yield return Messages.EmoteNotInGame(e.ConfiguredId); yield break; }
        if (loops == false) { yield return Strings.Settings.CueSwapEmoteNotLooping; yield break; }
        if (e.Unlocked == false) yield return Strings.Settings.CueSwapEmoteNotUnlocked;
    }

    /// <summary>Why the song swap won't happen, while it's on: its game functions weren't found, or the title scroller is on.</summary>
    public static string? SongSwapHint(ControllerSnapshot s) =>
        !s.SongSwapEnabled ? null
        : s.SongSwapStatus == SongEmitterStatus.Unavailable ? Strings.Settings.SongSwapUnavailable
        : s.TitleVfxEnabled ? Strings.Settings.SongSwapScroller
        : null;

    /// <summary>Why the ticked scroller isn't showing, or null (unticked, or nothing wrong; Penumbra missing shows elsewhere).</summary>
    public static string? TitleVfxHint(ControllerSnapshot s) => !s.TitleVfxEnabled ? null : s.TitleVfxProblem switch
    {
        TitleVfxProblem.NoFont => Strings.Settings.TitleVfxNoFont,
        TitleVfxProblem.FolderUnusable => Strings.Settings.TitleVfxFolder,
        TitleVfxProblem.PathTooLong => Strings.Settings.TitleVfxPathTooLong,
        TitleVfxProblem.WriteRefused => Strings.Settings.TitleVfxRefused,
        TitleVfxProblem.NotApplied => Strings.Settings.TitleVfxNotApplied,
        TitleVfxProblem.Conflict => Strings.Settings.TitleVfxConflict,
        _ => null,
    };

    /// <summary>The "needs Honorific" hint while it isn't available: in the warning colour when the title is ticked.</summary>
    public static (string Text, bool Warn)? HonorificHint(ControllerSnapshot s) =>
        s.HonorificAvailable ? null : (Strings.Settings.HonorificMissing, s.HonorificTitleEnabled);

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
