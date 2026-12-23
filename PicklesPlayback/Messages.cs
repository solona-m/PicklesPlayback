using PicklesPlayback.Localization;

namespace PicklesPlayback;

/// <summary>The status, warning and help texts, read from the current language's holders (English by default).</summary>
internal static class Messages
{
    public static string PlayingCantBeRemoved => Strings.Msg.PlayingCantBeRemoved;
    public static string NoBpmKeyOrEnergy => Strings.Msg.NoBpmKeyOrEnergy;
    public static string AutoFilterCompatibleLabel => Strings.Msg.AutoFilterCompatibleLabel;
    public static string AutoFilterCompatibleHelp => Strings.Msg.AutoFilterCompatibleHelp;
    public static string CompatibleEnergyRangeLabel => Strings.Msg.CompatibleEnergyRangeLabel;
    public static string CompatibleEnergyRangeHelp => Strings.Msg.CompatibleEnergyRangeHelp;
    public static string PenumbraMissing => Strings.Msg.PenumbraMissing;
    public static string PenumbraIncompatible => Strings.Msg.PenumbraIncompatible;
    public static string PenumbraModsDisabled => Strings.Msg.PenumbraModsDisabled;
    public static string NoCharacter => Strings.Msg.NoCharacter;
    public static string NoCollection => Strings.Msg.NoCollection;
    public static string Ready => Strings.Msg.Ready;

    public static string EntryStale => Strings.Msg.EntryStale;
    public static string DuplicateName => Strings.Msg.DuplicateName;
    public static string NotLoaded => Strings.Msg.NotLoaded;
    public static string NothingPlayable => Strings.Msg.NothingPlayable;
    public static string AllFailed => Strings.Msg.AllFailed;
    public static string PenumbraStopped => Strings.Msg.PenumbraStopped;
    public static string ZoneChange => Strings.Msg.ZoneChange;
    public static string StoppedWhileClosed => Strings.Msg.StoppedWhileClosed;
    public static string PenumbraNotAvailable => Strings.Msg.PenumbraNotAvailable;
    public static string WaitingForCharacter => Strings.Msg.WaitingForCharacter;

    public static string DelayHelp => Strings.Msg.DelayHelp;
    public static string EmoteHelp => Strings.Msg.EmoteHelp;
    public static string EmoteNotUnlocked => Strings.Msg.EmoteNotUnlocked;
    public static string EmoteDefaultMissing => Strings.Msg.EmoteDefaultMissing;
    public static string EmoteListUnreadable => Strings.Msg.EmoteListUnreadable;
    public static string EmotesOff => Strings.Msg.EmotesOff;
    public static string EmoteNotInGame(int id) => string.Format(Strings.Msg.EmoteNotInGameFmt, id);
    public static string StopEmoteLabel => Strings.Msg.StopEmoteLabel;
    public static string StopEmoteHelp => Strings.Msg.StopEmoteHelp;
    public static string StopEmoteDefaultMissing => Strings.Msg.StopEmoteDefaultMissing;
    public static string StopEmoteSameAsPlay => Strings.Msg.StopEmoteSameAsPlay;
    public static string ExpressionEmoteLabel => Strings.Msg.ExpressionEmoteLabel;
    public static string ExpressionEmoteHelp => Strings.Msg.ExpressionEmoteHelp;
    public static string ExpressionDefaultMissing => Strings.Msg.ExpressionDefaultMissing;
    public static string ExpressionNoneFound => Strings.Msg.ExpressionNoneFound;
    public static string ExpressionNotExpression(int id) => string.Format(Strings.Msg.ExpressionNotExpressionFmt, id);
    public static string ExpressionNotUnlocked => Strings.Msg.ExpressionNotUnlocked;
    public static string EmoteIsExpression(int id) => string.Format(Strings.Msg.EmoteIsExpressionFmt, id);
    public static string StopEmoteNotUnlocked => Strings.Msg.StopEmoteNotUnlocked;

    public static string TooManySongMods(int max) => string.Format(Strings.Msg.TooManySongModsFmt, max);
    /// <summary>The DJ's song is silent on their side: where the log is saved, by the labels they see (docs/design/song-start-log.md).</summary>
    public static string SongSilent => string.Format(Strings.Msg.SongSilentFmt, Strings.Main.Settings, Strings.Tour.HelpHeading, Strings.Settings.SaveLogs);
    public static string NothingToApply => Strings.Cue.NothingToApply;
    public static string TooManyCueMods(int max) => string.Format(Strings.Cue.TooManyCueModsFmt, max);
    public static string TooManyCueRoles(int max) => string.Format(Strings.Cue.TooManyRolesFmt, max);

    public static string TooManyEnergyOverrides(int max, int clear) => string.Format(Strings.Msg.TooManyEnergyOverridesFmt, max, clear);

    public static string TourNowPlayingTitle => Strings.Tour.NowPlayingTitle;
    public static string TourNowPlayingBody => Strings.Tour.NowPlayingBody;
    public static string TourFiltersTitle => Strings.Tour.FiltersTitle;
    public static string TourFiltersBody => Strings.Tour.FiltersBody;
    public static string TourSongsTitle => Strings.Tour.SongsTitle;
    public static string TourSongsBody => Strings.Tour.SongsBody;
    public static string TourQueueTitle => Strings.Tour.QueueTitle;
    public static string TourQueueBody => Strings.Tour.QueueBody;
    public static string TourSavedTitle => Strings.Tour.SavedTitle;
    public static string TourSavedBody => Strings.Tour.SavedBody;
    public static string TourSettingsTitle => Strings.Tour.SettingsTitle;
    public static string TourSettingsBody => Strings.Tour.SettingsBody;
    public static string TourBack => Strings.Tour.Back;
    public static string TourNext => Strings.Tour.Next;
    public static string TourDone => Strings.Tour.Done;
    public static string TourSkip => Strings.Tour.Skip;
    public static string TourReplay => Strings.Tour.Replay;
    public static string TourNeedsSongs => Strings.Tour.NeedsSongs;

    public static string GroupHasNoOff(string group) => string.Format(Strings.Msg.GroupHasNoOffFmt, group);
}
