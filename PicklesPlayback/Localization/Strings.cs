using System;
using System.Collections.Generic;
using PicklesPlayback.Gui;

namespace PicklesPlayback.Localization;

// Change the English here and in en.json together: LocalizationTests.CodeKeysMatchEnglishJson checks they agree.

/// <summary>
/// Every user-facing string, read once per language into readonly fields instead of once per frame (CheapLoc builds an
/// AssemblyName on every lookup). <see cref="Reload"/> replaces the holders when the language changes, so nothing may
/// keep a holder instance across frames: read <c>Strings.Main.X</c> at the point of use. Both arguments to
/// <see cref="PicklesLoc.Localize"/> must be literals. Widget labels are derived fields ending in a stable <c>###id</c>
/// (named ...Button, ...Check, ...Slider, ...Combo, ...Menu, ...Item), and every format with fixed arguments runs in a
/// holder constructor, so a bad translated template fails inside Reload (which falls back to English), never in a draw.
/// </summary>
internal static class Strings
{
    public static MessageStrings Msg { get; private set; } = new();
    public static TourStrings Tour { get; private set; } = new();
    public static MainStrings Main { get; private set; } = new();
    public static LibraryStrings Library { get; private set; } = new();
    public static QueueStrings Queue { get; private set; } = new();
    public static NowPlayingStrings NowPlaying { get; private set; } = new();
    public static SettingsStrings Settings { get; private set; } = new();
    public static PenumbraStrings Penumbra { get; private set; } = new();
    public static CommandStrings Command { get; private set; } = new();
    public static CueStrings Cue { get; private set; } = new();
    public static ModUpdateStrings ModUpdate { get; private set; } = new();
    public static EffectsStrings Effects { get; private set; } = new();

    /// <summary>Goes up on every <see cref="Reload"/>: caches that hold text key on it.</summary>
    public static int Generation { get; private set; }

    /// <summary>Raised after the new holders are in place.</summary>
    public static event Action? Changed;

    /// <summary>Rebuilds every holder from the current table. Messages first: Settings derives labels from it.</summary>
    public static void Reload()
    {
        Msg = new();
        Tour = new();
        Main = new();
        Library = new();
        Queue = new();
        NowPlaying = new();
        Settings = new();
        Penumbra = new();
        Command = new();
        Cue = new();
        ModUpdate = new();
        Effects = new();
        Generation++;
        Changed?.Invoke();
    }
}

internal sealed class MessageStrings
{
    public readonly string PlayingCantBeRemoved = PicklesLoc.Localize("Messages.PlayingCantBeRemoved", "The playing song can't be removed. Use Next or Stop.");
    public readonly string NoBpmKeyOrEnergy = PicklesLoc.Localize("Messages.NoBpmKeyOrEnergy", "This song has no BPM, key or energy.");
    public readonly string AutoFilterCompatibleLabel = PicklesLoc.Localize("Messages.AutoFilterCompatibleLabel", "Filter compatible on right-click and when adding songs");
    public readonly string AutoFilterCompatibleHelp = PicklesLoc.Localize("Messages.AutoFilterCompatibleHelp", "Right-clicking a queued song, or adding songs to the end of the queue, shows songs that mix well with it: within 10 BPM, the energy range below and a compatible key. Songs missing any of these are hidden.");
    public readonly string CompatibleEnergyRangeLabel = PicklesLoc.Localize("Messages.CompatibleEnergyRangeLabel", "Energy either side");
    public readonly string CompatibleEnergyRangeHelp = PicklesLoc.Localize("Messages.CompatibleEnergyRangeHelp", "How far energy can be from the song, either side: 3 shows 2-8 for a song at 5. If fewer than 20 songs show, the range goes one wider. Also used by the queue menu's Filter compatible.");
    public readonly string PenumbraMissing = PicklesLoc.Localize("Messages.PenumbraMissing", "Penumbra isn't running. Cue-cumber needs it to switch songs.");
    public readonly string PenumbraIncompatible = PicklesLoc.Localize("Messages.PenumbraIncompatible", "This Penumbra version isn't supported (needs API 5).");
    public readonly string PenumbraModsDisabled = PicklesLoc.Localize("Messages.PenumbraModsDisabled", "Penumbra mods are turned off.");
    public readonly string NoCharacter = PicklesLoc.Localize("Messages.NoCharacter", "Your character isn't loaded.");
    public readonly string NoCollection = PicklesLoc.Localize("Messages.NoCollection", "Your character has no Penumbra collection.");
    public readonly string Ready = PicklesLoc.Localize("Messages.Ready", "Ready.");
    public readonly string EntryStale = PicklesLoc.Localize("Messages.EntryStale", "This song is no longer in the mod.");
    public readonly string DuplicateName = PicklesLoc.Localize("Messages.DuplicateName", "Duplicate name in playlist, only the first can play (rename in the editor).");
    public readonly string NotLoaded = PicklesLoc.Localize("Messages.NotLoaded", "Not loaded in Penumbra, reload the mod.");
    public readonly string NothingPlayable = PicklesLoc.Localize("Messages.NothingPlayable", "Nothing in the queue can be played.");
    public readonly string AllFailed = PicklesLoc.Localize("Messages.AllFailed", "No song in the queue could be selected in Penumbra.");
    public readonly string PenumbraStopped = PicklesLoc.Localize("Messages.PenumbraStopped", "Penumbra stopped. Press Play to restart the song.");
    public readonly string ZoneChange = PicklesLoc.Localize("Messages.ZoneChange", "Zone change or logout. Press Play to restart the song.");
    public readonly string StoppedWhileClosed = PicklesLoc.Localize("Messages.StoppedWhileClosed", "Window closed: queue stopped, song left on. Press Play.");
    public readonly string PenumbraNotAvailable = PicklesLoc.Localize("Messages.PenumbraNotAvailable", "Penumbra isn't available.");
    public readonly string WaitingForCharacter = PicklesLoc.Localize("Messages.WaitingForCharacter", "Waiting for your character to redraw.");
    public readonly string DelayHelp = PicklesLoc.Localize("Messages.DelayHelp", "Only between songs during autoplay; Play, Next, Prev and Stop switch at once.");
    public readonly string EmoteHelp = PicklesLoc.Localize("Messages.EmoteHelp", "About a second after you press Play from Stop; it replaces any emote you're doing. Skipped if it can't run. Expressions are picked under Expression.");
    public readonly string EmoteNotUnlocked = PicklesLoc.Localize("Messages.EmoteNotUnlocked", "Not unlocked on this character, so it's skipped.");
    public readonly string EmoteDefaultMissing = PicklesLoc.Localize("Messages.EmoteDefaultMissing", "Step Dance wasn't found in the game data. Pick an emote.");
    public readonly string EmoteListUnreadable = PicklesLoc.Localize("Messages.EmoteListUnreadable", "The emote list couldn't be read.");
    public readonly string EmotesOff = PicklesLoc.Localize("Messages.EmotesOff", "Emotes are off until the plugin reloads (a game error).");
    public readonly string EmoteNotInGameFmt = PicklesLoc.Localize("Messages.EmoteNotInGame.Fmt", "Emote #{0} isn't in this game version. Pick another.");
    public readonly string StopEmoteLabel = PicklesLoc.Localize("Messages.StopEmoteLabel", "Do an emote when I press Stop");
    public readonly string StopEmoteHelp = PicklesLoc.Localize("Messages.StopEmoteHelp", "Right when you press Stop, if you're still doing the On Play emote, so people synced to you see the dance end. Pick a short emote. If it can't run, the dance ends on your screen only. Expressions are picked under Expression.");
    public readonly string StopEmoteDefaultMissing = PicklesLoc.Localize("Messages.StopEmoteDefaultMissing", "Bow wasn't found in the game data. Pick an emote.");
    public readonly string StopEmoteSameAsPlay = PicklesLoc.Localize("Messages.StopEmoteSameAsPlay", "This is also your On Play emote, so Stop ends the dance on your screen only. Pick another.");
    public readonly string ExpressionEmoteLabel = PicklesLoc.Localize("Messages.ExpressionEmoteLabel", "Do an expression when each song starts");
    public readonly string ExpressionEmoteHelp = PicklesLoc.Localize("Messages.ExpressionEmoteHelp", "About a second after each song starts, since the redraw clears your expression. It's a normal emote: people near you see it and its chat text. Skipped if it can't run.");
    public readonly string ExpressionDefaultMissing = PicklesLoc.Localize("Messages.ExpressionDefaultMissing", "Smile wasn't found in the game data. Pick an expression.");
    public readonly string ExpressionNoneFound = PicklesLoc.Localize("Messages.ExpressionNoneFound", "No expressions were found in the game data.");
    public readonly string ExpressionNotExpressionFmt = PicklesLoc.Localize("Messages.ExpressionNotExpression.Fmt", "Emote #{0} isn't an expression. Pick one from the list.");
    public readonly string ExpressionNotUnlocked = PicklesLoc.Localize("Messages.ExpressionNotUnlocked", "Not unlocked on this character, so it's skipped.");
    public readonly string EmoteIsExpressionFmt = PicklesLoc.Localize("Messages.EmoteIsExpression.Fmt", "Emote #{0} is an expression. Pick it under Expression.");
    public readonly string StopEmoteNotUnlocked = PicklesLoc.Localize("Messages.StopEmoteNotUnlocked", "Not unlocked on this character, so Stop ends the dance on your screen only.");
    public readonly string TooManySongModsFmt = PicklesLoc.Localize("Messages.TooManySongMods.Fmt", "Pick at most {0} song mods.");
    public readonly string SongSilentFmt = PicklesLoc.Localize("Messages.SongSilent.Fmt", "Cue-cumber: your song or dance effects may not be playing on your side, though others may still get them. To help fix this, within the next hour open Cue-cumber's {0} > {1}, press \"{2}\", and send the file to Solona.");
    public readonly string TooManyEnergyOverridesFmt = PicklesLoc.Localize("Messages.TooManyEnergyOverrides.Fmt", "You can set your own energy on at most {0} songs. Clear at least {1} first.");
    public readonly string GroupHasNoOffFmt = PicklesLoc.Localize("Messages.GroupHasNoOff.Fmt", "Playlist '{0}' has no Off option and may override this song.");
}

internal sealed class TourStrings
{
    public readonly string NowPlayingTitle = PicklesLoc.Localize("Tour.NowPlayingTitle", "Now playing");
    public readonly string NowPlayingBody = PicklesLoc.Localize("Tour.NowPlayingBody", "The song that's on, its key and BPM, and how far in it is. The round button plays, or stops while a song is on; the side buttons go to the previous or next song.");
    public readonly string FiltersTitle = PicklesLoc.Localize("Tour.FiltersTitle", "Find songs");
    public readonly string FiltersBody = PicklesLoc.Localize("Tour.FiltersBody", "Filter by name, artist, BPM range and energy (0 means no limit). Keys opens the Camelot wheel: click keys, and tick Include compatible keys for the neighbours. Clear resets the filters.");
    public readonly string SongsTitle = PicklesLoc.Localize("Tour.SongsTitle", "Library");
    public readonly string SongsBody = PicklesLoc.Localize("Tour.SongsBody", "Double-click a song to queue it. To queue every song shown in a folder, right-click it and pick Queue at end. Ctrl-click to select several, or Shift-click to select every song from the last one you selected, then press Add selected. Right-click for Queue next or to set your own energy. Drag songs into the queue to place them anywhere. With Filter compatible on (in Settings), adding songs shows the ones that mix well with the last.");
    public readonly string QueueTitle = PicklesLoc.Localize("Tour.QueueTitle", "Queue");
    public readonly string QueueBody = PicklesLoc.Localize("Tour.QueueBody", "Plays top to bottom. Drag to reorder, double-click a song to play it now, right-click for Filter compatible. With Filter compatible on in Settings, one right-click shows the songs that mix well with it. Once queued songs have energy, a line above shows how the set rises and falls.");
    public readonly string SavedTitle = PicklesLoc.Localize("Tour.SavedTitle", "Saved queues");
    public readonly string SavedBody = PicklesLoc.Localize("Tour.SavedBody", "Name the queue and press Save. Saved queues then appear here to Load (while stopped) or Append (any time).");
    public readonly string SettingsTitle = PicklesLoc.Localize("Tour.SettingsTitle", "Settings");
    public readonly string SettingsBody = PicklesLoc.Localize("Tour.SettingsBody", "Your mods, the autoplay delay, the emotes on Play and Stop, the expression after each song starts, and Filter compatible on right-click and when adding songs, split into tabs. /pickles play, next, prev and stop work from chat. \"Show the tour again\" is on the Help tab.");
    public readonly string Back = PicklesLoc.Localize("Tour.Back", "Back");
    public readonly string Next = PicklesLoc.Localize("Tour.Next", "Next");
    public readonly string Done = PicklesLoc.Localize("Tour.Done", "Done");
    public readonly string Skip = PicklesLoc.Localize("Tour.Skip", "Skip tour");
    public readonly string HelpHeading = PicklesLoc.Localize("Tour.HelpHeading", "Help");
    public readonly string Replay = PicklesLoc.Localize("Tour.Replay", "Show the tour again");
    public readonly string NeedsSongs = PicklesLoc.Localize("Tour.NeedsSongs", "The tour starts once your song mod's songs are loaded.");
    public readonly string CounterFmt = PicklesLoc.Localize("Tour.Counter.Fmt", "Step {0} of {1}");

    public readonly string BackButton;
    public readonly string SkipButton;
    public readonly string ReplayButton;
    public readonly string HelpTabItem;
    public readonly IReadOnlyList<TourStep> Steps;
    public readonly string[] Counters;

    public TourStrings()
    {
        BackButton = Back + "###tourback";
        SkipButton = Skip + "###tourskip";
        ReplayButton = Replay + "###tourreplay";
        HelpTabItem = HelpHeading + "###settingshelp";   // the Settings Help tab
        Steps = new TourStep[]
        {
            new(TourTarget.NowPlaying, NowPlayingTitle, NowPlayingBody),
            new(TourTarget.Filters, FiltersTitle, FiltersBody),
            new(TourTarget.Songs, SongsTitle, SongsBody),
            new(TourTarget.Queue, QueueTitle, QueueBody),
            new(TourTarget.SavedQueues, SavedTitle, SavedBody),
            new(TourTarget.Settings, SettingsTitle, SettingsBody),
        };
        Counters = new string[Steps.Count];
        for (int i = 0; i < Counters.Length; i++) Counters[i] = string.Format(CounterFmt, i + 1, Steps.Count);
    }
}

internal sealed class MainStrings
{
    public readonly string TitleFmt = PicklesLoc.Localize("Main.Title.Fmt", "Cue-cumber (build {0})");
    public readonly string Settings = PicklesLoc.Localize("Main.Settings", "Settings");
    public readonly string Library = PicklesLoc.Localize("Main.Library", "Library");
    public readonly string ReadingSongMods = PicklesLoc.Localize("Main.ReadingSongMods", "Reading song mods…");
    public readonly string WaitingForPenumbra = PicklesLoc.Localize("Main.WaitingForPenumbra", "Waiting for Penumbra.");
    public readonly string NoSongs = PicklesLoc.Localize("Main.NoSongs", "No songs found. Pick your song mod in Settings.");
    public readonly string NoSongMod = PicklesLoc.Localize("Main.NoSongMod", "No song mod found. Install your DJ mod in Penumbra, then pick it in Settings.");
    public readonly string OpenSettings = PicklesLoc.Localize("Main.OpenSettings", "Open settings");
    public readonly string SongNameHint = PicklesLoc.Localize("Main.SongNameHint", "Song name");
    public readonly string ArtistHint = PicklesLoc.Localize("Main.ArtistHint", "Artist");
    public readonly string RangeTo = PicklesLoc.Localize("Main.RangeTo", "to");
    public readonly string FilterBpm = PicklesLoc.Localize("Main.FilterBpm", "BPM");
    public readonly string FilterEnergy = PicklesLoc.Localize("Main.FilterEnergy", "Energy");
    public readonly string EnergyMinTip = PicklesLoc.Localize("Main.EnergyMinTip", "Lowest energy (1-10). 0 means no limit.");
    public readonly string EnergyMaxTip = PicklesLoc.Localize("Main.EnergyMaxTip", "Highest energy (1-10). 0 means no limit.");
    public readonly string Keys = PicklesLoc.Localize("Main.Keys", "Keys");
    public readonly string KeysFmt = PicklesLoc.Localize("Main.Keys.Fmt", "Keys ({0})");
    public readonly string IncludeCompatibleKeys = PicklesLoc.Localize("Main.IncludeCompatibleKeys", "Include compatible keys");
    public readonly string ClearKeys = PicklesLoc.Localize("Main.ClearKeys", "Clear keys");
    public readonly string ClearFilters = PicklesLoc.Localize("Main.ClearFilters", "Clear");
    public readonly string SongCountFmt = PicklesLoc.Localize("Main.SongCount.Fmt", "{0} of {1} songs");
    public readonly string AddSelectedFmt = PicklesLoc.Localize("Main.AddSelected.Fmt", "Add selected ({0})");
    public readonly string AddAllShown = PicklesLoc.Localize("Main.AddAllShown", "Add all shown");
    public readonly string ColSong = PicklesLoc.Localize("Main.ColSong", "Song");
    public readonly string ColKey = PicklesLoc.Localize("Main.ColKey", "Key");
    public readonly string ColBpm = PicklesLoc.Localize("Main.ColBpm", "BPM");
    public readonly string ColEnergy = PicklesLoc.Localize("Main.ColEnergy", "Energy");
    public readonly string ColLength = PicklesLoc.Localize("Main.ColLength", "Length");
    public readonly string ClearMyEnergy = PicklesLoc.Localize("Main.ClearMyEnergy", "Clear my energy");
    public readonly string FolderRowTip = PicklesLoc.Localize("Main.FolderRowTip", "Click to open or close. Drag into the queue to place every song shown in it. Right-click for more, including Queue at end.");
    public readonly string SongRowTip = PicklesLoc.Localize("Main.SongRowTip", "Double-click to add to the queue. Drag into the queue to place it anywhere. Ctrl-click to select several, Shift-click to select every song from the last one you selected. Right-click for more.");
    public readonly string MiniTip = PicklesLoc.Localize("Main.MiniTip", "Mini player: the song, its progress, the play buttons and the next song.");
    public readonly string MaximizeTip = PicklesLoc.Localize("Main.MaximizeTip", "Back to the full window.");
    public readonly string UpNextFmt = PicklesLoc.Localize("Main.UpNext.Fmt", "Up next: {0}");
    public readonly string CloseTip = PicklesLoc.Localize("Main.CloseTip", "Close. /pickles opens it again.");
    public readonly string CollapseFoldersTip = PicklesLoc.Localize("Main.CollapseFoldersTip", "Close every folder. Changing a filter yourself opens the ones with matches again.");
    public readonly string PenumbraOrderTip = PicklesLoc.Localize("Main.PenumbraOrderTip", "Sort the songs in Penumbra's order again (as the mod lists them).");
    public readonly string BpmValueFmt = PicklesLoc.Localize("Main.BpmValue.Fmt", "{0} BPM");
    public readonly string QueueTitleFmt = PicklesLoc.Localize("Main.QueueTitle.Fmt", "Queue ({0})");
    public readonly string ReallyClear = PicklesLoc.Localize("Main.ReallyClear", "Really clear?");
    public readonly string ClearQueue = PicklesLoc.Localize("Main.ClearQueue", "Clear");
    public readonly string ClearTipActive = PicklesLoc.Localize("Main.ClearTipActive", "Click twice to clear everything but the playing song.");
    public readonly string ClearTip = PicklesLoc.Localize("Main.ClearTip", "Click twice to clear the queue.");
    public readonly string AutoMix = PicklesLoc.Localize("Main.AutoMix", "Auto mix");
    public readonly string ReallyMix = PicklesLoc.Localize("Main.ReallyMix", "Really mix?");
    public readonly string AutoMixTip = PicklesLoc.Localize("Main.AutoMixTip", "Click twice to reorder the songs still to play so each one mixes into the next: compatible keys first, then BPM, with energy following the shape picked with the arrow beside this button. It avoids more than 2 songs in a row in one key when another good match is left. A few jumps may remain. The playing song and the rows above it stay put. Once every song has played, it mixes the whole queue. Can't be undone: save the queue first to keep this order.");
    public readonly string AutoMixNeedsSongs = PicklesLoc.Localize("Main.AutoMixNeedsSongs", "Needs at least 2 playable songs still to play that have a key, BPM or energy.");
    public readonly string ShapeMountain = PicklesLoc.Localize("Main.ShapeMountain", "Mountain");
    public readonly string ShapeExplosive = PicklesLoc.Localize("Main.ShapeExplosive", "Explosive start");
    public readonly string ShapeBigFinish = PicklesLoc.Localize("Main.ShapeBigFinish", "Big finish");
    public readonly string ShapeWaves = PicklesLoc.Localize("Main.ShapeWaves", "Waves");
    public readonly string ShapeMountainTip = PicklesLoc.Localize("Main.ShapeMountainTip", "Builds to a peak about two thirds through, then eases off.");
    public readonly string ShapeExplosiveTip = PicklesLoc.Localize("Main.ShapeExplosiveTip", "Opens with the highest energy and eases down.");
    public readonly string ShapeBigFinishTip = PicklesLoc.Localize("Main.ShapeBigFinishTip", "Saves the highest energy for the end. Songs with no key, BPM or energy still play after that.");
    public readonly string ShapeWavesTip = PicklesLoc.Localize("Main.ShapeWavesTip", "Rises and falls about every 6 to 8 songs. With fewer than 12 songs that have energy, it makes one plain mountain.");
    public readonly string MixShapeFmt = PicklesLoc.Localize("Main.MixShape.Fmt", "Energy shape: {0}");
    public readonly string Delete = PicklesLoc.Localize("Main.Delete", "Delete");
    public readonly string FilterCompatible = PicklesLoc.Localize("Main.FilterCompatible", "Filter compatible");
    public readonly string QueueEnergy = PicklesLoc.Localize("Main.QueueEnergy", "Energy");
    public readonly string PlayNowTip = PicklesLoc.Localize("Main.PlayNowTip", "Play this now");
    public readonly string QueueNameHint = PicklesLoc.Localize("Main.QueueNameHint", "Queue name");
    public readonly string Save = PicklesLoc.Localize("Main.Save", "Save");
    public readonly string ReplaceFmt = PicklesLoc.Localize("Main.Replace.Fmt", "Replace '{0}'?");
    public readonly string Replace = PicklesLoc.Localize("Main.Replace", "Replace");
    public readonly string Cancel = PicklesLoc.Localize("Main.Cancel", "Cancel");
    public readonly string SavedQueues = PicklesLoc.Localize("Main.SavedQueues", "Saved queues");
    public readonly string Load = PicklesLoc.Localize("Main.Load", "Load");
    public readonly string Append = PicklesLoc.Localize("Main.Append", "Append");
    public readonly string DeleteSavedFmt = PicklesLoc.Localize("Main.DeleteSaved.Fmt", "Delete '{0}'?");
    public readonly string Keep = PicklesLoc.Localize("Main.Keep", "Keep");

    public readonly string OpenSettingsButton;
    public readonly string IncludeCompatibleKeysCheck;
    public readonly string ClearKeysButton;
    public readonly string ClearFiltersButton;
    public readonly string AddAllShownButton;
    public readonly string ClearMyEnergyItem;
    public readonly string DeleteItem;
    public readonly string ShapeMountainItem;
    public readonly string ShapeExplosiveItem;
    public readonly string ShapeBigFinishItem;
    public readonly string ShapeWavesItem;
    public readonly string DeleteButton;
    public readonly string FilterCompatibleItem;
    public readonly string SaveButton;
    public readonly string ReplaceButton;
    public readonly string CancelButton;
    public readonly string LoadButton;
    public readonly string AppendButton;
    public readonly string KeepButton;
    public readonly string TitleText;

    public MainStrings()
    {
        OpenSettingsButton = OpenSettings + "###opensettings";
        IncludeCompatibleKeysCheck = IncludeCompatibleKeys + "###compatkeys";
        ClearKeysButton = ClearKeys + "###clearkeys";
        ClearFiltersButton = ClearFilters + "###clearfilters";
        AddAllShownButton = AddAllShown + "###addall";
        ClearMyEnergyItem = ClearMyEnergy + "###clearenergy";
        DeleteItem = Delete + "###qdelete";
        ShapeMountainItem = ShapeMountain + "###mixmountain";
        ShapeExplosiveItem = ShapeExplosive + "###mixexplosive";
        ShapeBigFinishItem = ShapeBigFinish + "###mixbigfinish";
        ShapeWavesItem = ShapeWaves + "###mixwaves";
        DeleteButton = Delete + "###delsavedask";
        FilterCompatibleItem = FilterCompatible + "###qfilter";
        SaveButton = Save + "###savequeue";
        ReplaceButton = Replace + "###replace";
        CancelButton = Cancel + "###cancelow";
        LoadButton = Load + "###load";
        AppendButton = Append + "###append";
        KeepButton = Keep + "###keep";
        TitleText = string.Format(TitleFmt, Plugin.BuildNumber);
    }
}

internal sealed class LibraryStrings
{
    public readonly string QueueAtEnd = PicklesLoc.Localize("Library.QueueAtEnd", "Queue at end");
    public readonly string QueueNext = PicklesLoc.Localize("Library.QueueNext", "Queue next");
    public readonly string EnergyVerb = PicklesLoc.Localize("Library.EnergyVerb", "Energy");
    public readonly string MenuLabelFmt = PicklesLoc.Localize("Library.MenuLabel.Fmt", "{0} ({1} songs)");
    public readonly string DragLabelFmt = PicklesLoc.Localize("Library.DragLabel.Fmt", "{0} songs");
    public readonly string EnergyTipNone = PicklesLoc.Localize("Library.EnergyTipNone", "No energy yet. Right-click to set your own.");
    public readonly string EnergyTipOwnFmt = PicklesLoc.Localize("Library.EnergyTipOwn.Fmt", "Your energy: {0}. Right-click to change or clear it.");
    public readonly string EnergyTipNameFmt = PicklesLoc.Localize("Library.EnergyTipName.Fmt", "Energy {0}, from the song name. Right-click to set your own.");
    public readonly string NotLoadedOne = PicklesLoc.Localize("Library.NotLoadedOne", "1 song isn't loaded in Penumbra yet. Reload the mod in Penumbra (or turn on the editor's auto-reload).");
    public readonly string NotLoadedManyFmt = PicklesLoc.Localize("Library.NotLoadedMany.Fmt", "{0} songs aren't loaded in Penumbra yet. Reload the mod in Penumbra (or turn on the editor's auto-reload).");
    public readonly string HintSetsBpmFmt = PicklesLoc.Localize("Library.HintSetsBpm.Fmt", "BPM to {0}-{1}");
    public readonly string HintSetsEnergyFmt = PicklesLoc.Localize("Library.HintSetsEnergy.Fmt", "energy to {0}");
    public readonly string HintSetsEnergyWideFmt = PicklesLoc.Localize("Library.HintSetsEnergyWide.Fmt", "energy to {0} ({1}-{2} if that shows fewer than {3} songs)");
    public readonly string HintSetsKeysFmt = PicklesLoc.Localize("Library.HintSetsKeys.Fmt", "keys to {0} plus compatible keys");
    public readonly string HintHiddenBpm = PicklesLoc.Localize("Library.HintHiddenBpm", "BPM");
    public readonly string HintHiddenKey = PicklesLoc.Localize("Library.HintHiddenKey", "key");
    public readonly string HintHiddenEnergy = PicklesLoc.Localize("Library.HintHiddenEnergy", "energy");
    public readonly string HintJoinAndFmt = PicklesLoc.Localize("Library.HintJoinAnd.Fmt", "{0} and {1}");
    public readonly string HintJoinOrFmt = PicklesLoc.Localize("Library.HintJoinOr.Fmt", "{0} or {1}");
    public readonly string HintListSeparator = PicklesLoc.Localize("Library.HintListSeparator", ", ");
    public readonly string HintSetsFmt = PicklesLoc.Localize("Library.HintSets.Fmt", "Sets {0}.");
    public readonly string HintNoEnergy = PicklesLoc.Localize("Library.HintNoEnergy", " This song has no energy, so the energy range is cleared.");
    public readonly string HintNoBpm = PicklesLoc.Localize("Library.HintNoBpm", " This song has no BPM, so the BPM range is cleared.");
    public readonly string HintNoKey = PicklesLoc.Localize("Library.HintNoKey", " This song has no key, so the key filter is cleared.");
    public readonly string HintHiddenFmt = PicklesLoc.Localize("Library.HintHidden.Fmt", " Songs with no {0} are hidden.");
    public readonly string HintStay = PicklesLoc.Localize("Library.HintStay", " Name and artist stay.");
    // Headphone mode (docs/design/headphone-mode.md).
    public readonly string PreviewPlayTip = PicklesLoc.Localize("Library.Preview.PlayTip", "Headphone mode: play this song on your own computer. Other players don't hear it, and the queue keeps playing.");
    public readonly string PreviewSeekTip = PicklesLoc.Localize("Library.Preview.SeekTip", "Click or drag to jump in the song playing in your headphones.");
    public readonly string PreviewStopTip = PicklesLoc.Localize("Library.Preview.StopTip", "Stop the headphone preview.");
    public readonly string PreviewNoFileTip = PicklesLoc.Localize("Library.Preview.NoFileTip", "This song has no sound file to preview.");
    public readonly string PreviewNoRootTip = PicklesLoc.Localize("Library.Preview.NoRootTip", "Headphone mode is waiting for Penumbra's mod folder.");
    public readonly string PreviewIdle = PicklesLoc.Localize("Library.Preview.Idle", "Headphone mode: press a song's play button to hear it yourself.");
    public readonly string PreviewLoadingFmt = PicklesLoc.Localize("Library.Preview.Loading.Fmt", "Loading {0}...");
    public readonly string PreviewPlayingFmt = PicklesLoc.Localize("Library.Preview.Playing.Fmt", "In your headphones: {0}");
    public readonly string PreviewFailedFmt = PicklesLoc.Localize("Library.Preview.Failed.Fmt", "Couldn't play {0}. {1}");
    public readonly string PreviewReasonNoSongFile = PicklesLoc.Localize("Library.Preview.Reason.NoSongFile", "It has no sound file.");
    public readonly string PreviewReasonUnsafeSource = PicklesLoc.Localize("Library.Preview.Reason.UnsafeSource", "Its file is outside its mod folder or behind a link.");
    public readonly string PreviewReasonTooBig = PicklesLoc.Localize("Library.Preview.Reason.TooBig", "Its file is too big.");
    public readonly string PreviewReasonReadFailed = PicklesLoc.Localize("Library.Preview.Reason.ReadFailed", "Its file couldn't be read.");
    public readonly string PreviewReasonUnsupported = PicklesLoc.Localize("Library.Preview.Reason.Unsupported", "Its file isn't a sound headphone mode can play.");
    public readonly string PreviewReasonNoDevice = PicklesLoc.Localize("Library.Preview.Reason.NoDevice", "No sound output is available.");
    public readonly string PreviewReasonPlaybackFailed = PicklesLoc.Localize("Library.Preview.Reason.PlaybackFailed", "Playback stopped with an error.");
    public readonly string PreviewReasonFault = PicklesLoc.Localize("Library.Preview.Reason.Fault", "Something went wrong.");
    public readonly string PreviewVolume = PicklesLoc.Localize("Library.Preview.Volume", "Volume");
    public readonly string PreviewVolumeTip = PicklesLoc.Localize("Library.Preview.VolumeTip", "Headphone mode's volume. The FFXIV entry in the Windows volume mixer changes it too.");
    public readonly string PreviewVolumeSlider;

    public LibraryStrings()
    {
        PreviewVolumeSlider = PreviewVolume + "###previewvolume";
    }
}

internal sealed class QueueStrings
{
    public readonly string StopFirst = PicklesLoc.Localize("Queue.StopFirst", "Stop first, or use Append.");
    public readonly string HintOn = PicklesLoc.Localize("Queue.HintOn", "Double-click to play it now. Drag to reorder. Right-click to see songs that mix well with it and open the menu.");
    public readonly string HintOff = PicklesLoc.Localize("Queue.HintOff", "Double-click to play it now. Drag to reorder. Right-click for more.");
    public readonly string CapFmt = PicklesLoc.Localize("Queue.Cap.Fmt", "The queue holds at most {0} songs.");
    public readonly string MixedFmt = PicklesLoc.Localize("Queue.Mixed.Fmt", "Auto mix: songs ordered {0}, known key or BPM jumps left {1}.");
    public readonly string SavedFmt = PicklesLoc.Localize("Queue.Saved.Fmt", "Saved '{0}'.");
    public readonly string LoadedFmt = PicklesLoc.Localize("Queue.Loaded.Fmt", "Loaded '{0}'.");
    public readonly string DeletedFmt = PicklesLoc.Localize("Queue.Deleted.Fmt", "Deleted '{0}'.");
    public readonly string NoSavedFmt = PicklesLoc.Localize("Queue.NoSaved.Fmt", "No saved queue named '{0}'.");
    public readonly string NameEmpty = PicklesLoc.Localize("Queue.NameEmpty", "Give the queue a name.");
    public readonly string NameTooLongFmt = PicklesLoc.Localize("Queue.NameTooLong.Fmt", "Names can be at most {0} characters.");
    public readonly string ExistsFmt = PicklesLoc.Localize("Queue.Exists.Fmt", "A queue named '{0}' already exists.");
    public readonly string TooManyFmt = PicklesLoc.Localize("Queue.TooMany.Fmt", "You can keep at most {0} saved queues. Delete one first.");
    public readonly string TooManySongsFmt = PicklesLoc.Localize("Queue.TooManySongs.Fmt", "Saved queues can hold at most {0} songs in total. Delete one first.");
    public readonly string TurnOffFailedFmt = PicklesLoc.Localize("Queue.TurnOffFailed.Fmt", "Couldn't turn off playlist '{0}': {1}");
    public readonly string TotalFmt = PicklesLoc.Localize("Queue.Total.Fmt", "Total {0}");
    public readonly string TotalUnknownFmt = PicklesLoc.Localize("Queue.TotalUnknown.Fmt", "Total {0} + {1} unknown");
    public readonly string TotalTipOne = PicklesLoc.Localize("Queue.TotalTipOne", "1 song has no length in its name, so it isn't counted.");
    public readonly string TotalTipManyFmt = PicklesLoc.Localize("Queue.TotalTipMany.Fmt", "{0} songs have no length in their names, so they aren't counted.");
    public readonly string LeftFmt = PicklesLoc.Localize("Queue.Left.Fmt", "{0} left");
    public readonly string LeftMoreFmt = PicklesLoc.Localize("Queue.LeftMore.Fmt", "{0}+ left");
    public readonly string EnergyLineTip = PicklesLoc.Localize("Queue.EnergyLineTip", "Energy across the queue, in play order. Gaps are songs with no energy yet.");
}

internal sealed class NowPlayingStrings
{
    public readonly string Stopping = PicklesLoc.Localize("NowPlaying.Stopping", "Stopping");
    public readonly string StoppingRedrawFmt = PicklesLoc.Localize("NowPlaying.StoppingRedraw.Fmt", "Stopping, redraw in {0} s");
    public readonly string SwitchingRedrawFmt = PicklesLoc.Localize("NowPlaying.SwitchingRedraw.Fmt", "Switching, redraw in {0} s");
    public readonly string Swapping = PicklesLoc.Localize("NowPlaying.Swapping", "Switching songs");
    public readonly string PlayingUnknown = PicklesLoc.Localize("NowPlaying.PlayingUnknown", "Playing (length unknown, use Next)");
    public readonly string Playing = PicklesLoc.Localize("NowPlaying.Playing", "Playing");
    public readonly string Interrupted = PicklesLoc.Localize("NowPlaying.Interrupted", "Interrupted");
    public readonly string CheckingPenumbra = PicklesLoc.Localize("NowPlaying.CheckingPenumbra", "Checking Penumbra…");
    public readonly string PrevTip = PicklesLoc.Localize("NowPlaying.PrevTip", "Previous song");
    public readonly string NextTip = PicklesLoc.Localize("NowPlaying.NextTip", "Next song");
    public readonly string StopTip = PicklesLoc.Localize("NowPlaying.StopTip", "Stop");
    public readonly string PlayTip = PicklesLoc.Localize("NowPlaying.PlayTip", "Play");
    public readonly string SeekTipFmt = PicklesLoc.Localize("NowPlaying.SeekTip.Fmt", "Click or drag to jump to {0}");
    public readonly string SeekUnsupported = PicklesLoc.Localize("NowPlaying.SeekUnsupported", "Can't jump in this song: its audio file isn't a kind Cue-cumber can cut.");
    public readonly string SeekReadFailed = PicklesLoc.Localize("NowPlaying.SeekReadFailed", "Couldn't jump: the song's audio file couldn't be read.");
    public readonly string SeekPastEnd = PicklesLoc.Localize("NowPlaying.SeekPastEnd", "Couldn't jump: that point is past the end of the song's audio.");
    public readonly string SeekRefusedFmt = PicklesLoc.Localize("NowPlaying.SeekRefused.Fmt", "Couldn't jump: {0}");
    public readonly string SeekRefusedUndoneFmt = PicklesLoc.Localize("NowPlaying.SeekRefusedUndone.Fmt", "Couldn't jump: {0}. The earlier jump was undone, so the next redraw plays the song from the beginning.");
    public readonly string SeekCleanupFailedFmt = PicklesLoc.Localize("NowPlaying.SeekCleanupFailed.Fmt", "Couldn't remove the jump's temporary mod: {0}. Cue-cumber tries again at the next song, Stop or unload.");
}

internal sealed class SettingsStrings
{
    public readonly string Title = PicklesLoc.Localize("Settings.Title", "Cue-cumber settings");
    public readonly string Header = PicklesLoc.Localize("Settings.Header", "Settings");
    public readonly string HeadSongSwitch = PicklesLoc.Localize("Settings.HeadSongSwitch", "Song switch");
    public readonly string HeadOnPlay = PicklesLoc.Localize("Settings.HeadOnPlay", "On Play");
    public readonly string HeadOnStop = PicklesLoc.Localize("Settings.HeadOnStop", "On Stop");
    public readonly string HeadExpression = PicklesLoc.Localize("Settings.HeadExpression", "Expression");
    public readonly string HeadHonorific = PicklesLoc.Localize("Settings.HeadHonorific", "Honorific title");
    public readonly string HeadFilterCompatible = PicklesLoc.Localize("Settings.HeadFilterCompatible", "Filter compatible");
    public readonly string HonorificTitle = PicklesLoc.Localize("Settings.HonorificTitle", "Show the playing song as my title");
    public readonly string HonorificAbove = PicklesLoc.Localize("Settings.HonorificAbove", "Show it above my name");
    public readonly string HonorificHelp = PicklesLoc.Localize("Settings.HonorificHelp", "While a song plays, your Honorific title shows its name and artist (up to 32 characters). People synced to you see it too.");
    public readonly string HonorificMissing = PicklesLoc.Localize("Settings.HonorificMissing", "Needs the Honorific plugin (installed and up to date); without it no title is set.");
    public readonly string HeadTitleVfx = PicklesLoc.Localize("Settings.HeadTitleVfx", "Song title scroller");
    public readonly string TitleVfx = PicklesLoc.Localize("Settings.TitleVfx", "Scroll the playing song's title above my head");
    public readonly string TitleVfxHelp = PicklesLoc.Localize("Settings.TitleVfxHelp", "While you dance a DJ Pickles dance, a panel above your head scrolls the song's name and artist from the dance's loop on. People synced to you see it too. Not in TMP: BPM Breakdown or TMP: BeatzBunny. Your DJ mod isn't changed.");
    public readonly string TitleVfxNoFont = PicklesLoc.Localize("Settings.TitleVfxNoFont", "The font for the scroller couldn't be loaded, so no title is shown.");
    public readonly string TitleVfxFolder = PicklesLoc.Localize("Settings.TitleVfxFolder", "The scroller's folder in your Penumbra mod folder can't be used (a link or a mod is in the way), so no title is shown.");
    public readonly string TitleVfxPathTooLong = PicklesLoc.Localize("Settings.TitleVfxPathTooLong", "Your Penumbra mod folder's path is too long for the scroller's files, so no title is shown.");
    public readonly string TitleVfxRefused = PicklesLoc.Localize("Settings.TitleVfxRefused", "The scroller's files couldn't be written, or Penumbra refused its temporary mod. The next song tries again.");
    public readonly string TitleVfxNotApplied = PicklesLoc.Localize("Settings.TitleVfxNotApplied", "The scroller's mod is set, but your character doesn't use it. Check that Penumbra gives your character the collection Cue-cumber plays songs in.");
    public readonly string HeadExperimental = PicklesLoc.Localize("Settings.HeadExperimental", "Experimental");
    public readonly string SongSwap = PicklesLoc.Localize("Settings.SongSwap", "Switch songs without redrawing me");
    public readonly string SongSwapHelp = PicklesLoc.Localize("Settings.SongSwapHelp", "When only the song changes, it switches without a redraw, so your dance keeps going. It hooks game functions, and is off while the title scroller is on. People synced to you hear the new song only if their sync plugin re-sends your files; PlayerSync doesn't yet. Based on Suterusu's PlayerSync music code and Ottermandias' Penumbra sound hook.");
    public readonly string SongSwapUnavailable = PicklesLoc.Localize("Settings.SongSwapUnavailable", "The song swap is off for this session: the game functions it needs weren't found or stopped working (a game update may have moved them). Songs switch with a redraw; restarting the game tries again.");
    public readonly string HeadPlayerSync = PicklesLoc.Localize("Settings.HeadPlayerSync", "PlayerSync reconnects");
    public readonly string RenewPlayerSync = PicklesLoc.Localize("Settings.RenewPlayerSync", "Renew PlayerSync's token when I open this window");
    public readonly string RenewPlayerSyncHelp = PicklesLoc.Localize("Settings.RenewPlayerSyncHelp", "PlayerSync reconnects about every 6 hours, and people synced to you lose your song then. With this on, opening Cue-cumber's window while no song plays renews its token early (under 2 h 15 min left), so the reconnect comes first. Open it at least a minute before your set. Cue-cumber reaches into PlayerSync for this; untick it if you'd rather not.");
    public readonly string RenewPlayerSyncUnavailableFmt = PicklesLoc.Localize("Settings.RenewPlayerSyncUnavailable.Fmt", "Not available on .NET {0}: it reaches into Dalamud and PlayerSync, and has only been checked on .NET 10.");
    public readonly string SongSwapScroller = PicklesLoc.Localize("Settings.SongSwapScroller", "The song title scroller is on, so songs switch with a redraw.");
    public readonly string CueSwap = PicklesLoc.Localize("Settings.CueSwap", "Change dances and VFX without redrawing me");
    public readonly string CueSwapLoop = PicklesLoc.Localize("Settings.CueSwapLoop", "Restart the dance loop quietly (your screen only)");
    public readonly string CueSwapChosen = PicklesLoc.Localize("Settings.CueSwapChosen", "Play a chosen emote (others see it)");
    public readonly string CueSwapEmote = PicklesLoc.Localize("Settings.CueSwapEmoteCombo", "Emote to play");
    public readonly string CueSwapEmoteNone = PicklesLoc.Localize("Settings.CueSwapEmoteNone", "No emote chosen, so dance and VFX changes redraw you.");
    public readonly string CueSwapEmoteNotUnlocked = PicklesLoc.Localize("Settings.CueSwapEmoteNotUnlocked", "Not unlocked on this character, so dance and VFX changes redraw you.");
    public readonly string CueSwapEmoteNotLooping = PicklesLoc.Localize("Settings.CueSwapEmoteNotLooping", "This emote doesn't loop, so dance and VFX changes redraw you. Pick a looping dance emote your DJ mod replaces.");
    public readonly string CueSwapHelp = PicklesLoc.Localize("Settings.CueSwapHelp", "If only dances and VFX change, Cue-cumber redoes the dance emote without a redraw. Needs Switch songs without redrawing me. For Play a chosen emote, pick a looping dance emote your DJ mod replaces, with no start part. If nothing changes, try the other mode. People synced to you see it when PlayerSync loads a new file and redraws you on their side.");
    public readonly string TitleVfxConflict = PicklesLoc.Localize("Settings.TitleVfxConflict", "Another mod you have enabled fills the same slot (vfx/pickles20.avfx) and wins over the scroller. Turn that option off to see the scroller.");
    public readonly string HeadSongMods = PicklesLoc.Localize("Settings.HeadSongMods", "Song mods");
    public readonly string TabMods = PicklesLoc.Localize("Settings.TabMods", "Mods");
    public readonly string TabPlayback = PicklesLoc.Localize("Settings.TabPlayback", "Playback");
    public readonly string TabCharacter = PicklesLoc.Localize("Settings.TabCharacter", "Character");
    public readonly string TabAdvanced = PicklesLoc.Localize("Settings.TabAdvanced", "Advanced");
    public readonly string EmoteOnPlay = PicklesLoc.Localize("Settings.EmoteOnPlay", "Do an emote when I press Play");
    public readonly string Emote = PicklesLoc.Localize("Settings.Emote", "Emote");
    public readonly string Expression = PicklesLoc.Localize("Settings.Expression", "Expression");
    public readonly string Search = PicklesLoc.Localize("Settings.Search", "Search");
    public readonly string NoExpressionMatches = PicklesLoc.Localize("Settings.NoExpressionMatches", "No expression matches.");
    public readonly string NoEmoteMatches = PicklesLoc.Localize("Settings.NoEmoteMatches", "No emote matches.");
    public readonly string NoModMatches = PicklesLoc.Localize("Settings.NoModMatches", "No mod matches.");
    public readonly string PickerCountFmt = PicklesLoc.Localize("Settings.PickerCount.Fmt", "Ticked: {0} of {1}");
    public readonly string Delay = PicklesLoc.Localize("Settings.Delay", "Autoplay delay between songs (seconds)");
    public readonly string YourChoice = PicklesLoc.Localize("Settings.YourChoice", "Your choice.");
    public readonly string PickedAuto = PicklesLoc.Localize("Settings.PickedAuto", "Picked automatically. Tick to choose yourself.");
    public readonly string LookingForSongMods = PicklesLoc.Localize("Settings.LookingForSongMods", "Looking for song mods…");
    public readonly string NoSongModFound = PicklesLoc.Localize("Settings.NoSongModFound", "No mod with songs found.");
    public readonly string NotFoundFmt = PicklesLoc.Localize("Settings.NotFound.Fmt", "{0} (not found)");
    public readonly string SongsFmt = PicklesLoc.Localize("Settings.Songs.Fmt", "{0} ({1} songs)");
    public readonly string Rescan = PicklesLoc.Localize("Settings.Rescan", "Look for song mods again");
    public readonly string ScanProblemsFmt = PicklesLoc.Localize("Settings.ScanProblems.Fmt", "{0} file(s) couldn't be read (see /xllog).");
    public readonly string PreviewIsExpressionFmt = PicklesLoc.Localize("Settings.PreviewIsExpression.Fmt", "Emote #{0} (an expression)");
    public readonly string PreviewNotExpressionFmt = PicklesLoc.Localize("Settings.PreviewNotExpression.Fmt", "Emote #{0} (not an expression)");
    public readonly string PreviewUnknownFmt = PicklesLoc.Localize("Settings.PreviewUnknown.Fmt", "Unknown emote #{0}");
    public readonly string ChooseExpression = PicklesLoc.Localize("Settings.ChooseExpression", "Choose an expression");
    public readonly string ChooseEmote = PicklesLoc.Localize("Settings.ChooseEmote", "Choose an emote");
    public readonly string FollowingEditorFmt = PicklesLoc.Localize("Settings.FollowingEditor.Fmt", "Following changes to: {0} (from Pickles Playlist Editor)");
    public readonly string FollowingMostFmt = PicklesLoc.Localize("Settings.FollowingMost.Fmt", "Following changes to: {0} (your song mod with the most songs)");
    public readonly string NotFollowingNone = PicklesLoc.Localize("Settings.NotFollowingNone", "Not following changes: none of your song mods has songs right now.");
    public readonly string NotFollowingNoMod = PicklesLoc.Localize("Settings.NotFollowingNoMod", "Not following changes: no song mod chosen yet.");
    public readonly string OtherReRead = PicklesLoc.Localize("Settings.OtherReRead", "Other song mods are re-read along with it, or when you press Look for song mods again.");
    public readonly string SaveLogs = PicklesLoc.Localize("Settings.SaveLogs", "Save the last hour of logs");
    public readonly string SaveLogsHelp = PicklesLoc.Localize("Settings.SaveLogsHelp", "Saves the last hour of Cue-cumber's lines from dalamud.log as Cue-cumber <date>.log, for a bug report. Folder paths are shortened, and nothing is sent anywhere. For detailed lines, set Dalamud's log level to Debug in /xldev.");
    public readonly string LogFolderTitle = PicklesLoc.Localize("Settings.LogFolderTitle", "Choose a folder for the log");
    public readonly string SavingLogs = PicklesLoc.Localize("Settings.SavingLogs", "Saving the log…");
    public readonly string LogSavedFmt = PicklesLoc.Localize("Settings.LogSaved.Fmt", "Saved {0} ({1} lines).");
    public readonly string LogNotFound = PicklesLoc.Localize("Settings.LogNotFound", "Couldn't find dalamud.log, so no log was saved.");
    public readonly string LogSaveFailedFmt = PicklesLoc.Localize("Settings.LogSaveFailed.Fmt", "Couldn't save the log: {0}");

    public readonly string EmoteOnPlayCheck;
    public readonly string EmoteCombo;
    public readonly string StopEmoteCombo;
    public readonly string ExpressionCombo;
    public readonly string DelaySlider;
    public readonly string RescanButton;
    public readonly string StopEmoteCheck;
    public readonly string ExpressionEmoteCheck;
    public readonly string AutoFilterCompatibleCheck;
    public readonly string HonorificTitleCheck;
    public readonly string HonorificAboveCheck;
    public readonly string TitleVfxCheck;
    public readonly string SongSwapCheck;
    public readonly string RenewPlayerSyncCheck;
    public readonly string CueSwapCheck;
    public readonly string CueSwapLoopRadio;
    public readonly string CueSwapChosenRadio;
    public readonly string CueSwapEmoteCombo;
    public readonly string EnergyRangeSlider;
    public readonly string SaveLogsButton;
    public readonly string ModsTabItem;
    public readonly string PlaybackTabItem;
    public readonly string CharacterTabItem;
    public readonly string AdvancedTabItem;

    public SettingsStrings()
    {
        ModsTabItem = TabMods + "###settingsmods";
        PlaybackTabItem = TabPlayback + "###settingsplayback";
        CharacterTabItem = TabCharacter + "###settingscharacter";
        AdvancedTabItem = TabAdvanced + "###settingsadvanced";
        EmoteOnPlayCheck = EmoteOnPlay + "###emoteonplay";
        EmoteCombo = Emote + "###emote";
        StopEmoteCombo = Emote + "###stopemote";
        ExpressionCombo = Expression + "###expressionemote";
        DelaySlider = Delay + "###delay";
        RescanButton = Rescan + "###rescan";
        StopEmoteCheck = Strings.Msg.StopEmoteLabel + "###stopemotecheck";
        ExpressionEmoteCheck = Strings.Msg.ExpressionEmoteLabel + "###expressionemotecheck";
        AutoFilterCompatibleCheck = Strings.Msg.AutoFilterCompatibleLabel + "###autofiltercompatible";
        HonorificTitleCheck = HonorificTitle + "###honorifictitle";
        HonorificAboveCheck = HonorificAbove + "###honorificabove";
        TitleVfxCheck = TitleVfx + "###titlevfx";
        SongSwapCheck = SongSwap + "###songswap";
        RenewPlayerSyncCheck = RenewPlayerSync + "###renewplayersync";
        CueSwapCheck = CueSwap + "###cueswap";
        CueSwapLoopRadio = CueSwapLoop + "###cueswaploop";
        CueSwapChosenRadio = CueSwapChosen + "###cueswapchosen";
        CueSwapEmoteCombo = CueSwapEmote + "###cueswapemote";
        EnergyRangeSlider = Strings.Msg.CompatibleEnergyRangeLabel + "###energyrange";
        SaveLogsButton = SaveLogs + "###savelogs";
    }
}

internal sealed class PenumbraStrings
{
    public readonly string NoAnswer = PicklesLoc.Localize("Penumbra.NoAnswer", "Penumbra didn't answer");
    public readonly string NoCollection = PicklesLoc.Localize("Penumbra.NoCollection", "Penumbra couldn't find the collection");
    public readonly string NoMod = PicklesLoc.Localize("Penumbra.NoMod", "Penumbra couldn't find the mod (reload it in Penumbra)");
    public readonly string NoPlaylist = PicklesLoc.Localize("Penumbra.NoPlaylist", "Penumbra couldn't find the playlist (reload the mod in Penumbra)");
    public readonly string NoOption = PicklesLoc.Localize("Penumbra.NoOption", "Penumbra couldn't find the song option (reload the mod in Penumbra)");
    public readonly string ShuttingDown = PicklesLoc.Localize("Penumbra.ShuttingDown", "Penumbra is shutting down");
    public readonly string Locked = PicklesLoc.Localize("Penumbra.Locked", "Another plugin has locked this mod's settings in Penumbra");
    public readonly string ErrorFmt = PicklesLoc.Localize("Penumbra.Error.Fmt", "Penumbra error {0}");
    public readonly string EditorNotInstalledFmt = PicklesLoc.Localize("Penumbra.EditorNotInstalled.Fmt", "Pickles Playlist Editor's DJ mod '{0}' isn't installed in Penumbra.");
    public readonly string EditorNotSongModFmt = PicklesLoc.Localize("Penumbra.EditorNotSongMod.Fmt", "Pickles Playlist Editor's DJ mod '{0}' isn't one of your song mods.");
}

internal sealed class CommandStrings
{
    public readonly string Help = PicklesLoc.Localize("Command.Help", "/pickles: open or close the window · /pickles play | next | prev | stop: control the queue · /pickles effects: Effects · /pickles config: settings");
    public readonly string XlHelp = PicklesLoc.Localize("Command.XlHelp", "Open Cue-cumber. '/pickles play|next|prev|stop' control the queue, '/pickles config' opens settings. '/pickles effects' opens Effects.");
}

/// <summary>Dances &amp; VFX: the panel, the queue's cue lines, the settings section and the cue messages.</summary>
internal sealed class CueStrings
{
    // Settings
    public readonly string Head = PicklesLoc.Localize("Cue.Head", "Dances & VFX");
    public readonly string SettingsHelp = PicklesLoc.Localize("Cue.SettingsHelp", "The panel under the library lists every installed dance. Tick a mod here for its VFX too, or to change a group's role (guessed from its files); each queued song can change them when it starts.");
    public readonly string NoneTicked = PicklesLoc.Localize("Cue.NoneTicked", "No dance & VFX mod ticked yet.");
    public readonly string NoneFound = PicklesLoc.Localize("Cue.NoneFound", "No mod with dance or VFX groups found.");
    public readonly string NoFullScan = PicklesLoc.Localize("Cue.NoFullScan", "Only your ticked mods have been read so far. Press the button below to look through every mod.");
    public readonly string SuggestHint = PicklesLoc.Localize("Cue.SuggestHint", "Suggested: song mods with a dance or VFX group, and mods with two or more.");
    public readonly string Suggested = PicklesLoc.Localize("Cue.Suggested", "suggested");
    public readonly string DancesVfxFmt = PicklesLoc.Localize("Cue.DancesVfx.Fmt", "dances & VFX: {0}");
    public readonly string SongModFmt = PicklesLoc.Localize("Cue.SongMod.Fmt", "song mod · {0} songs");
    public readonly string NotInstalled = PicklesLoc.Localize("Cue.NotInstalled", "not found");
    public readonly string RoleDance = PicklesLoc.Localize("Cue.RoleDance", "Dance");
    public readonly string RoleVfx = PicklesLoc.Localize("Cue.RoleVfx", "VFX");
    public readonly string RoleLeave = PicklesLoc.Localize("Cue.RoleLeave", "Leave alone");
    public readonly string Guessed = PicklesLoc.Localize("Cue.Guessed", "(guessed)");
    public readonly string OneOption = PicklesLoc.Localize("Cue.OneOption", "1 option, always on");
    public readonly string HasSongs = PicklesLoc.Localize("Cue.HasSongs", "songs, never changed");
    public readonly string OptionsFmt = PicklesLoc.Localize("Cue.Options.Fmt", "{0} options");
    public readonly string NoOff = PicklesLoc.Localize("Cue.NoOff", "no Off");
    public readonly string PickAny = PicklesLoc.Localize("Cue.PickAny", "pick any number");
    public readonly string Rescan = PicklesLoc.Localize("Cue.Rescan", "Look for dance & VFX mods again");
    public readonly string RerunEmote = PicklesLoc.Localize("Cue.RerunEmote", "When the dance changes, do the On Play emote again after the redraw");
    public readonly string TooManyCueModsFmt = PicklesLoc.Localize("Cue.TooManyCueMods.Fmt", "Pick at most {0} dance & VFX mods.");
    public readonly string TooManyRolesFmt = PicklesLoc.Localize("Cue.TooManyRoles.Fmt", "You can change at most {0} group roles.");
    public readonly string TooManyChangesFmt = PicklesLoc.Localize("Cue.TooManyChanges.Fmt", "A song can change at most {0} dance and VFX groups.");
    public readonly string TooManyOptionsFmt = PicklesLoc.Localize("Cue.TooManyOptions.Fmt", "A group can have at most {0} options picked.");
    public readonly string TotalCapFmt = PicklesLoc.Localize("Cue.TotalCap.Fmt", "The queue and your saved queues can hold at most {0} dance and VFX changes in total. Clear some first.");

    // Problems with a change (warnings and tooltips)
    public readonly string ProblemModMissing = PicklesLoc.Localize("Cue.ProblemModMissing", "its mod isn't a ticked dance & VFX mod, or isn't installed");
    public readonly string ProblemGroupGone = PicklesLoc.Localize("Cue.ProblemGroupGone", "its group is gone from the mod");
    public readonly string ProblemLeftAlone = PicklesLoc.Localize("Cue.ProblemLeftAlone", "its group is set to Leave alone");
    public readonly string ProblemOptionGone = PicklesLoc.Localize("Cue.ProblemOptionGone", "its option is gone from the group");
    public readonly string ProblemModOff = PicklesLoc.Localize("Cue.ProblemModOff", "its mod is off");

    // Song switch warnings
    public readonly string DanceCleanupFailedFmt = PicklesLoc.Localize("Cue.DanceCleanupFailed.Fmt", "Couldn't remove the dance's temporary mod: {0}. Cue-cumber tries again at the next song, Stop or unload.");
    public readonly string ReadFailedFmt = PicklesLoc.Localize("Cue.ReadFailed.Fmt", "Dances & VFX in {0} not changed: {1}.");
    public readonly string WriteFailedFmt = PicklesLoc.Localize("Cue.WriteFailed.Fmt", "Dances & VFX in {0} not changed: {1}.");
    public readonly string ModOffFmt = PicklesLoc.Localize("Cue.ModOff.Fmt", "Dances & VFX in {0} not changed: its mod is off.");
    public readonly string SkippedFmt = PicklesLoc.Localize("Cue.Skipped.Fmt", "{0} not changed: {1}.");
    public readonly string CompanionTipFmt = PicklesLoc.Localize("Cue.CompanionTip.Fmt", "also sets {0}: {1}");
    public readonly string CompanionMissingFmt = PicklesLoc.Localize("Cue.CompanionMissing.Fmt", "needs {0}: {1}, which Cue-cumber can't set ({2})");
    public readonly string CompanionConflictFmt = PicklesLoc.Localize("Cue.CompanionConflict.Fmt", "{0} and {1} need different choices in {2}; the later one is used");
    public readonly string NeededByFmt = PicklesLoc.Localize("Cue.NeededBy.Fmt", "{0} (needed by {1})");
    public readonly string NeededTag = PicklesLoc.Localize("Cue.NeededTag", "needed");
    public readonly string NothingToApply = PicklesLoc.Localize("Cue.NothingToApply", "Nothing to change for this song.");

    // Dances & VFX panel, queue lines, now playing
    public readonly string BarTitle = PicklesLoc.Localize("Cue.BarTitle", "Dances & VFX");
    public readonly string BarForFmt = PicklesLoc.Localize("Cue.BarFor.Fmt", "for #{0} {1}");
    public readonly string BarSeveralFmt = PicklesLoc.Localize("Cue.BarSeveral.Fmt", "for {0} songs");
    public readonly string BarDanceFmt = PicklesLoc.Localize("Cue.BarDance.Fmt", "dance: {0}");
    public readonly string BarVfxFmt = PicklesLoc.Localize("Cue.BarVfx.Fmt", "{0} VFX changes");
    public readonly string BarNoChanges = PicklesLoc.Localize("Cue.BarNoChanges", "no changes (inherits from earlier songs)");
    public readonly string BarNoTarget = PicklesLoc.Localize("Cue.BarNoTarget", "pick a song in the queue");
    public readonly string BarTip = PicklesLoc.Localize("Cue.BarTip", "Click to edit the dances and VFX each song changes.");
    public readonly string HeaderFmt = PicklesLoc.Localize("Cue.Header.Fmt", "Dances & VFX for #{0} · {1}");
    public readonly string HeaderSeveralFmt = PicklesLoc.Localize("Cue.HeaderSeveral.Fmt", "Dances & VFX for {0} songs");
    public readonly string HeaderNone = PicklesLoc.Localize("Cue.HeaderNone", "Dances & VFX");
    public readonly string PrevTip = PicklesLoc.Localize("Cue.PrevTip", "Previous song in the queue");
    public readonly string NextTip = PicklesLoc.Localize("Cue.NextTip", "Next song in the queue");
    public readonly string CollapseTip = PicklesLoc.Localize("Cue.CollapseTip", "Close the panel (Esc)");
    public readonly string DanceTabFmt = PicklesLoc.Localize("Cue.DanceTab.Fmt", "Dance · {0}");
    public readonly string VfxTabFmt = PicklesLoc.Localize("Cue.VfxTab.Fmt", "VFX · {0} changes");
    public readonly string SearchHint = PicklesLoc.Localize("Cue.SearchHint", "Search dances, creators or mods");
    public readonly string NoChange = PicklesLoc.Localize("Cue.NoChange", "No change");
    public readonly string KeepsFmt = PicklesLoc.Localize("Cue.Keeps.Fmt", "keeps {0}, set at #{1}");
    public readonly string KeepsAtPlayFmt = PicklesLoc.Localize("Cue.KeepsAtPlay.Fmt", "keeps {0} (what is on at Play)");
    public readonly string Mixed = PicklesLoc.Localize("Cue.Mixed", "Mixed");
    public readonly string NoneValue = PicklesLoc.Localize("Cue.NoneValue", "none");
    public readonly string OffValue = PicklesLoc.Localize("Cue.OffValue", "Off");
    public readonly string ModOffValue = PicklesLoc.Localize("Cue.ModOffValue", "mod off");
    public readonly string NoOffNote = PicklesLoc.Localize("Cue.NoOffNote", "no Off option");
    public readonly string DragNote = PicklesLoc.Localize("Cue.DragNote", "drag one onto a song");
    public readonly string PickAnyNote = PicklesLoc.Localize("Cue.PickAnyNote", "pick any number");
    public readonly string NoMatches = PicklesLoc.Localize("Cue.NoMatches", "No dance matches your search.");
    public readonly string RecentHeading = PicklesLoc.Localize("Cue.RecentHeading", "Recently used");
    public readonly string AllDancesHeading = PicklesLoc.Localize("Cue.AllDancesHeading", "All dances");
    public readonly string TurnOffHeading = PicklesLoc.Localize("Cue.TurnOffHeading", "Turn off");
    public readonly string LookingForDances = PicklesLoc.Localize("Cue.LookingForDances", "Looking for installed dances…");
    public readonly string NoDancesFound = PicklesLoc.Localize("Cue.NoDancesFound", "No dances found in your Penumbra mods.");
    public readonly string RescanDancesTip = PicklesLoc.Localize("Cue.RescanDancesTip", "Look for installed dances again");
    public readonly string WholeModHint = PicklesLoc.Localize("Cue.WholeModHint", "Dances that are a mod's always-on content (with no options to pick) aren't listed.");
    public readonly string DanceModCapFmt = PicklesLoc.Localize("Cue.DanceModCap.Fmt", "Your queued songs already use dances from {0} added mods. Remove dances from some of those songs first.");
    public readonly string LoadDanceCapFmt = PicklesLoc.Localize("Cue.LoadDanceCap.Fmt", "Dances from {0} more mods couldn't be added; those songs keep their other changes.");
    public readonly string AddingDanceModFmt = PicklesLoc.Localize("Cue.AddingDanceMod.Fmt", "Adding {0}'s dances…");
    public readonly string DanceGoneFmt = PicklesLoc.Localize("Cue.DanceGone.Fmt", "{0} doesn't have that dance any more, so it wasn't set.");
    public readonly string DanceSourceFmt = PicklesLoc.Localize("Cue.DanceSource.Fmt", "{0} › {1}");
    public readonly string DanceRowTipFmt = PicklesLoc.Localize("Cue.DanceRowTip.Fmt", "{0} / {1} · {2}");
    public readonly string NoVfxGroups = PicklesLoc.Localize("Cue.NoVfxGroups", "Your ticked mods have no VFX groups.");
    public readonly string ChipAllFmt = PicklesLoc.Localize("Cue.ChipAll.Fmt", "All {0}");
    public readonly string ChipChangedFmt = PicklesLoc.Localize("Cue.ChipChanged.Fmt", "Changed here {0}");
    public readonly string ChipOnFmt = PicklesLoc.Localize("Cue.ChipOn.Fmt", "On at this song {0}");
    public readonly string NoChangeInheritedFmt = PicklesLoc.Localize("Cue.NoChangeInherited.Fmt", "No change · {0}");
    public readonly string SetHere = PicklesLoc.Localize("Cue.SetHere", "set here");
    public readonly string FromFmt = PicklesLoc.Localize("Cue.From.Fmt", "from #{0}");
    public readonly string ClearOneTip = PicklesLoc.Localize("Cue.ClearOneTip", "Back to No change for this song");
    public readonly string GripTip = PicklesLoc.Localize("Cue.GripTip", "Drag onto a song in the queue");
    public readonly string Copy = PicklesLoc.Localize("Cue.CopyButton", "Copy");
    public readonly string Paste = PicklesLoc.Localize("Cue.PasteButton", "Paste");
    public readonly string ClearSong = PicklesLoc.Localize("Cue.ClearSongButton", "Clear this song");
    public readonly string ApplyNow = PicklesLoc.Localize("Cue.ApplyNowButton", "Apply now");
    public readonly string CopyTip = PicklesLoc.Localize("Cue.CopyTip", "Copy this song's changes.");
    public readonly string CopyNeedsOne = PicklesLoc.Localize("Cue.CopyNeedsOne", "Pick one song to copy.");
    public readonly string PasteTip = PicklesLoc.Localize("Cue.PasteTip", "Replace the changes of every song you picked with the copied ones.");
    public readonly string PasteEmpty = PicklesLoc.Localize("Cue.PasteEmpty", "Nothing copied yet.");
    public readonly string ApplyNowTip = PicklesLoc.Localize("Cue.ApplyNowTip", "Writes the changes now and redraws. The song starts again.");
    public readonly string ApplyNowTipMaybeNoRedraw = PicklesLoc.Localize("Cue.ApplyNowTipMaybeNoRedraw", "Writes the changes now. It redraws you and the song starts again, unless Change dances and VFX without redrawing me can do your dance emote again instead.");
    public readonly string ApplyNowPlayingOnly = PicklesLoc.Localize("Cue.ApplyNowPlayingOnly", "playing song only");
    public readonly string EmptyQueue = PicklesLoc.Localize("Cue.EmptyQueue", "Add songs to the queue, then pick one to give it dances and VFX.");
    public readonly string EmptyNoMods = PicklesLoc.Localize("Cue.EmptyNoMods", "No dances or VFX found in your Penumbra mods.");
    public readonly string OpenSettings = PicklesLoc.Localize("Cue.OpenSettingsButton", "Open settings");
    public readonly string Notice = PicklesLoc.Localize("Cue.Notice", "New: the Dances & VFX panel under the library lists every dance you have installed. Pick one for each song.");
    public readonly string NoticeCloseTip = PicklesLoc.Localize("Cue.NoticeCloseTip", "Close. This notice won't show again.");
    public readonly string QueueHint = PicklesLoc.Localize("Cue.QueueHint", "Click a song to edit it, or drag a dance onto a song. Ctrl or Shift edits several.");
    public readonly string QueueDragHint = PicklesLoc.Localize("Cue.QueueDragHint", "Drop on a song to make it change to this dance.");
    public readonly string PreviewReplacesFmt = PicklesLoc.Localize("Cue.PreviewReplaces.Fmt", "{0}: {1} (replaces {2}) · drop to set");
    public readonly string PreviewFmt = PicklesLoc.Localize("Cue.Preview.Fmt", "{0}: {1} · drop to set");
    public readonly string DanceWord = PicklesLoc.Localize("Cue.DanceWord", "Dance");
    public readonly string VfxWord = PicklesLoc.Localize("Cue.VfxWord", "VFX");
    public readonly string LineFmt = PicklesLoc.Localize("Cue.Line.Fmt", "{0}: {1}");
    public readonly string LineProblemFmt = PicklesLoc.Localize("Cue.LineProblem.Fmt", "{0}: {1} ({2})");
    public readonly string LineTip = PicklesLoc.Localize("Cue.LineTip", "Click to edit this song's dances and VFX.");
    public readonly string ClearLineTip = PicklesLoc.Localize("Cue.ClearLineTip", "Clear this change");
    public readonly string ShowChanges = PicklesLoc.Localize("Cue.ShowChangesCheck", "Show changes");
    public readonly string ShowChangesTip = PicklesLoc.Localize("Cue.ShowChangesTip", "Show each song's dance and VFX changes on lines under it.");
    public readonly string Edit = PicklesLoc.Localize("Cue.EditItem", "Edit dances & VFX…");
    public readonly string CopyCue = PicklesLoc.Localize("Cue.CopyCueItem", "Copy cue");
    public readonly string PasteCue = PicklesLoc.Localize("Cue.PasteCueItem", "Paste cue");
    public readonly string NowPlayingFmt = PicklesLoc.Localize("Cue.NowPlaying.Fmt", "Dance: {0} · {1} VFX on");
    public readonly string UpNextDanceFmt = PicklesLoc.Localize("Cue.UpNextDance.Fmt", "{0} · dance changes to {1}");

    public readonly string RescanButton;
    public readonly string RerunEmoteCheck;
    public readonly string NoChangeRadio;
    public readonly string NoChangeItem;
    public readonly string CopyButton;
    public readonly string PasteButton;
    public readonly string ClearSongButton;
    public readonly string ApplyNowButton;
    public readonly string OpenSettingsButton;
    public readonly string ShowChangesCheck;
    public readonly string EditItem;
    public readonly string CopyCueItem;
    public readonly string PasteCueItem;
    public readonly string NoticeOpenSettingsButton;

    public CueStrings()
    {
        RescanButton = Rescan + "###cuerescan";
        RerunEmoteCheck = RerunEmote + "###cuererun";
        NoChangeRadio = NoChange + "###cuenochange";
        NoChangeItem = NoChange + "###cuenochangeitem";
        CopyButton = Copy + "###cuecopy";
        PasteButton = Paste + "###cuepaste";
        ClearSongButton = ClearSong + "###cueclear";
        ApplyNowButton = ApplyNow + "###cueapply";
        OpenSettingsButton = OpenSettings + "###cueopensettings";
        NoticeOpenSettingsButton = OpenSettings + "###cuenoticeopen";
        ShowChangesCheck = ShowChanges + "###cueshow";
        EditItem = Edit + "###qcueedit";
        CopyCueItem = CopyCue + "###qcuecopy";
        PasteCueItem = PasteCue + "###qcuepaste";
    }
}

internal sealed class ModUpdateStrings
{
    public readonly string Head = PicklesLoc.Localize("ModUpdate.Head", "DJ mod updates");
    public readonly string Help = PicklesLoc.Localize("ModUpdate.Help", "Keeps your DJ Pickles mod up to date. Only changed files download; your own songs, dances, pictures and menu choices are kept. Updates apply when no song is playing.");
    public readonly string Auto = PicklesLoc.Localize("ModUpdate.Auto", "Update automatically");
    public readonly string CheckNow = PicklesLoc.Localize("ModUpdate.CheckNow", "Check now");
    public readonly string UpdateNow = PicklesLoc.Localize("ModUpdate.UpdateNow", "Update now");
    public readonly string LinkInvalid = PicklesLoc.Localize("ModUpdate.LinkInvalid", "This link isn't a DJ mod update link.");
    public readonly string CopyPrompt = PicklesLoc.Localize("ModUpdate.CopyPrompt", "More than one installed copy of the DJ mod can be updated. Pick the one to keep up to date:");
    public readonly string StatusIdle = PicklesLoc.Localize("ModUpdate.Status.Idle", "Not checked yet.");
    public readonly string StatusNotEnrolled = PicklesLoc.Localize("ModUpdate.Status.NotEnrolled", "No DJ mod with updates found.");
    public readonly string StatusChecking = PicklesLoc.Localize("ModUpdate.Status.Checking", "Checking for updates…");
    public readonly string StatusDownloadingFmt = PicklesLoc.Localize("ModUpdate.Status.Downloading.Fmt", "Downloading update {0}…");
    public readonly string StatusUpToDateFmt = PicklesLoc.Localize("ModUpdate.Status.UpToDate.Fmt", "Up to date ({0}).");
    public readonly string StatusReadyFmt = PicklesLoc.Localize("ModUpdate.Status.Ready.Fmt", "Update {0} is ready.");
    public readonly string StatusAppliedFmt = PicklesLoc.Localize("ModUpdate.Status.Applied.Fmt", "Updated to {0}.");
    public readonly string StatusAmbiguous = PicklesLoc.Localize("ModUpdate.Status.Ambiguous", "Pick which copy to update.");
    public readonly string StatusUnsupported = PicklesLoc.Localize("ModUpdate.Status.Unsupported", "This copy can't be updated automatically; reinstall the full pack.");
    public readonly string StatusNoMatch = PicklesLoc.Localize("ModUpdate.Status.NoMatch", "Couldn't tell which version you have; reinstall the full pack once.");
    public readonly string WaitSong = PicklesLoc.Localize("ModUpdate.Wait.Song", "Waiting until no song is playing.");
    public readonly string WaitEditor = PicklesLoc.Localize("ModUpdate.Wait.Editor", "Close Pickles Playlist Editor to finish the DJ mod update.");
    public readonly string WaitTryMod = PicklesLoc.Localize("ModUpdate.Wait.TryMod", "Waiting for Penumbra to drop the effect you were trying.");
    public readonly string WaitPenumbra = PicklesLoc.Localize("ModUpdate.Wait.Penumbra", "Waiting for Penumbra.");
    public readonly string WaitOtherTempFmt = PicklesLoc.Localize("ModUpdate.Wait.OtherTemp.Fmt", "A temporary setting from {0} on the DJ mod is holding the update.");
    public readonly string OverrideWarningFmt = PicklesLoc.Localize("ModUpdate.OverrideWarning.Fmt", "Update now clears {0}'s temporary setting on this mod.");
    public readonly string ProblemNetwork = PicklesLoc.Localize("ModUpdate.Problem.Network", "Couldn't reach the update server.");
    public readonly string ProblemTimeout = PicklesLoc.Localize("ModUpdate.Problem.Timeout", "The update server didn't answer in time.");
    public readonly string ProblemNotFound = PicklesLoc.Localize("ModUpdate.Problem.NotFound", "The update wasn't found on the server.");
    public readonly string ProblemBadManifest = PicklesLoc.Localize("ModUpdate.Problem.BadManifest", "The update on the server is damaged.");
    public readonly string ProblemShaMismatch = PicklesLoc.Localize("ModUpdate.Problem.ShaMismatch", "A downloaded file was damaged; it will be downloaded again.");
    public readonly string ProblemDiskFullFmt = PicklesLoc.Localize("ModUpdate.Problem.DiskFull.Fmt", "Not enough free disk space: {0} MB needed.");
    public readonly string ProblemLocked = PicklesLoc.Localize("ModUpdate.Problem.Locked", "A DJ mod file was in use; trying again later.");
    public readonly string ProblemWrongMod = PicklesLoc.Localize("ModUpdate.Problem.WrongMod", "The update is for a different mod.");
    public readonly string ProblemUnsafePath = PicklesLoc.Localize("ModUpdate.Problem.UnsafePath", "The update has a file path that isn't allowed.");
    public readonly string ProblemMetaRewritten = PicklesLoc.Localize("ModUpdate.Problem.MetaRewritten", "Penumbra kept its own copy of the mod's settings file, so the update was undone.");
    public readonly string ProblemNotLoaded = PicklesLoc.Localize("ModUpdate.Problem.NotLoaded", "Penumbra stopped loading the DJ mod during the update, so the update was undone. Reload mods in Penumbra to get it back.");
    public readonly string ProblemFailed = PicklesLoc.Localize("ModUpdate.Problem.Failed", "The update failed; trying again later.");
    public readonly string NoticeTitleFmt = PicklesLoc.Localize("ModUpdate.Notice.Title.Fmt", "DJ mod updated to {0}");
    public readonly string NoticeSameVersionFmt = PicklesLoc.Localize("ModUpdate.Notice.SameVersion.Fmt", "{0} (update {1})");
    public readonly string NoticeKept = PicklesLoc.Localize("ModUpdate.Notice.Kept", "Kept your changes:");
    public readonly string NoticePictureFmt = PicklesLoc.Localize("ModUpdate.Notice.Picture.Fmt", "Your {0} picture may need redoing in the Playlist Editor.");
    public readonly string NoticeRepairedFmt = PicklesLoc.Localize("ModUpdate.Notice.Repaired.Fmt", "Repaired {0} files.");
    public readonly string NoticeBoothFmt = PicklesLoc.Localize("ModUpdate.Notice.Booth.Fmt", "Moved your booth pictures onto the current booth in {0} effects.");
    public readonly string BoothReviewFmt = PicklesLoc.Localize("ModUpdate.BoothReview.Fmt", "{0} booth effects changed by the Playlist Editor couldn't be moved to the current booth, so they were kept. If the booth looks out of place, reinstall the DJ mod and add the picture again.");
    public readonly string OldWingsFmt = PicklesLoc.Localize("ModUpdate.OldWings.Fmt", "{0} dances you added still have the old wings, which show as a second pair: {1}");
    public readonly string OldWingsKeptFmt = PicklesLoc.Localize("ModUpdate.OldWingsKept.Fmt", "{0} dances with the old wings can't be changed: {1}. To fix them, add the original dance again with the Playlist Editor.");
    public readonly string RemoveOldWings = PicklesLoc.Localize("ModUpdate.RemoveOldWings", "Remove the old wings");
    public readonly string RemoveOldWingsTip = PicklesLoc.Localize("ModUpdate.RemoveOldWingsTip", "Takes only the old wings out of these dances and keeps the originals in Cue-cumber's config folder, under mod-update/old-dances. Your DJ mod's own wings stay. Dances:");
    public readonly string NoticeOldWingsFmt = PicklesLoc.Localize("ModUpdate.Notice.OldWings.Fmt", "Removed the old wings from {0} dances.");
    public readonly string OldWingsChatFmt = PicklesLoc.Localize("ModUpdate.OldWingsChat.Fmt", "{0} dances you added still have the old wings. You can remove them in Settings → {1}.");
    public readonly string NoticeStayedDeletedFmt = PicklesLoc.Localize("ModUpdate.Notice.StayedDeleted.Fmt", "Stays deleted: {0}");
    public readonly string NoticeRenamedFmt = PicklesLoc.Localize("ModUpdate.Notice.Renamed.Fmt", "Renamed: {0}");
    public readonly string PanelTable = PicklesLoc.Localize("ModUpdate.Panel.Table", "table");
    public readonly string PanelLaptop = PicklesLoc.Localize("ModUpdate.Panel.Laptop", "laptop");
    public readonly string NoticeCloseTip = PicklesLoc.Localize("ModUpdate.NoticeCloseTip", "Close");
    public readonly string ChatFmt = PicklesLoc.Localize("ModUpdate.ChatLine.Fmt", "DJ mod updated to {0}.");

    // Widget labels with stable ids.
    public readonly string AutoCheck;
    public readonly string CheckNowButton;
    public readonly string UpdateNowButton;
    public readonly string OldWingsButton;

    public ModUpdateStrings()
    {
        AutoCheck = Auto + "###modupdate-auto";
        CheckNowButton = CheckNow + "###modupdate-check";
        UpdateNowButton = UpdateNow + "###modupdate-now";
        OldWingsButton = RemoveOldWings + "###modupdate-oldwings";
        _ = string.Format(StatusDownloadingFmt, "6.46") + string.Format(NoticeSameVersionFmt, "6.46", 2) + string.Format(ChatFmt, "6.46");
    }

    /// <summary>The chat line after an update; <paramref name="seq"/> above 0 adds the update number (same Version).</summary>
    public string ChatAppliedLine(string version, int seq) =>
        string.Format(ChatFmt, seq > 0 ? string.Format(NoticeSameVersionFmt, version, seq) : version);
}

internal sealed class EffectsStrings
{
    public readonly string Title = PicklesLoc.Localize("Effects.Title", "Effects");
    public readonly string Open = PicklesLoc.Localize("Effects.Open", "Add Effects");
    public readonly string OpenTip = PicklesLoc.Localize("Effects.OpenTip", "Browse DJ Pickles effects and add them to your DJ mod.");
    public readonly string Search = PicklesLoc.Localize("Effects.Search", "Search effects");
    public readonly string AllMenus = PicklesLoc.Localize("Effects.AllMenus", "All menus");
    public readonly string SectionPickles = PicklesLoc.Localize("Effects.SectionPickles", "DJ Pickles effects");
    public readonly string SectionEvents = PicklesLoc.Localize("Effects.SectionEvents", "Event jars");
    public readonly string SectionUntested = PicklesLoc.Localize("Effects.SectionUntested", "Untested game effects");
    public readonly string SectionAdded = PicklesLoc.Localize("Effects.SectionAdded", "Added before");
    public readonly string BadgeUntested = PicklesLoc.Localize("Effects.BadgeUntested", "Untested");
    public readonly string BadgeEvent = PicklesLoc.Localize("Effects.BadgeEvent", "Event jar");
    public readonly string UntestedWarning = PicklesLoc.Localize("Effects.UntestedWarning", "Pickles hasn't checked game effects: one may look odd on the stage or not show at all.");
    public readonly string Add = PicklesLoc.Localize("Effects.Add", "Add");
    public readonly string Uninstall = PicklesLoc.Localize("Effects.Uninstall", "Uninstall");
    public readonly string Cancel = PicklesLoc.Localize("Effects.Cancel", "Cancel");
    public readonly string Retry = PicklesLoc.Localize("Effects.Retry", "Retry");
    public readonly string ApplyAnyway = PicklesLoc.Localize("Effects.ApplyAnyway", "Apply anyway");
    public readonly string Close = PicklesLoc.Localize("Effects.Close", "Close");
    public readonly string Keep = PicklesLoc.Localize("Effects.Keep", "Keep");
    public readonly string StateInstalled = PicklesLoc.Localize("Effects.StateInstalled", "Installed");
    public readonly string StateFilesMissing = PicklesLoc.Localize("Effects.StateFilesMissing", "Installed (files missing)");
    public readonly string StatePartOfMod = PicklesLoc.Localize("Effects.StatePartOfMod", "Part of your DJ mod");
    public readonly string StatePartOfModMissing = PicklesLoc.Localize("Effects.StatePartOfModMissing", "Part of your DJ mod (files missing)");
    public readonly string ConfirmUninstallFmt = PicklesLoc.Localize("Effects.ConfirmUninstall.Fmt", "Uninstall {0}? Its files come out of the DJ mod; files you changed stay.");
    public readonly string Loading = PicklesLoc.Localize("Effects.Loading", "Loading the effect list…");
    public readonly string Offline = PicklesLoc.Localize("Effects.Offline", "Offline: this is the effect list from last time.");
    public readonly string LoadFailed = PicklesLoc.Localize("Effects.LoadFailed", "Couldn't load the effect list.");
    public readonly string NoMod = PicklesLoc.Localize("Effects.NoMod", "No DJ Pickles mod found in Penumbra. Install it first to add effects.");
    public readonly string SeveralCopies = PicklesLoc.Localize("Effects.SeveralCopies", "There's more than one copy of the DJ mod: pick one in Settings, Mods, DJ mod updates.");
    public readonly string OpenSettings = PicklesLoc.Localize("Effects.OpenSettings", "Open settings");
    public readonly string QueuedFmt = PicklesLoc.Localize("Effects.Queued.Fmt", "{0}: waiting its turn…");
    public readonly string PreparingFmt = PicklesLoc.Localize("Effects.Preparing.Fmt", "{0}: downloading…");
    public readonly string ReadyFmt = PicklesLoc.Localize("Effects.Ready.Fmt", "{0}: putting it in…");
    public readonly string AddedFmt = PicklesLoc.Localize("Effects.Added.Fmt", "Added {0}. It's off until you choose it in Penumbra.");
    public readonly string RemovedFmt = PicklesLoc.Localize("Effects.Removed.Fmt", "Uninstalled {0}.");
    public readonly string Cancelled = PicklesLoc.Localize("Effects.Cancelled", "Cancelled; nothing changed.");
    public readonly string TryTipFmt = PicklesLoc.Localize("Effects.TryTip.Fmt", "Click to play it on your character ({0} download). Nothing is added to your DJ mod.");
    public readonly string TryLocalTip = PicklesLoc.Localize("Effects.TryLocalTip", "Click to play it on your character, from your DJ mod's files.");
    public readonly string TryStopTip = PicklesLoc.Localize("Effects.TryStopTip", "Click to stop trying it.");
    public readonly string TryGameEffectNote = PicklesLoc.Localize("Effects.TryGameEffectNote", "Trying it changes this effect for every character on your screen while you try.");
    public readonly string TryPreparingFmt = PicklesLoc.Localize("Effects.TryPreparing.Fmt", "Getting {0}…");
    public readonly string TryingFmt = PicklesLoc.Localize("Effects.Trying.Fmt", "Trying {0}.");
    public readonly string TryingChoicesFmt = PicklesLoc.Localize("Effects.TryingChoices.Fmt", "Trying {0} ({1}).");
    public readonly string PlayAgainText = PicklesLoc.Localize("Effects.PlayAgain", "Play again");
    public readonly string StopTryingText = PicklesLoc.Localize("Effects.StopTrying", "Stop trying");
    public readonly string TryFailedFmt = PicklesLoc.Localize("Effects.TryFailed.Fmt", "{0} couldn't be tried: {1}");
    public readonly string TryNothing = PicklesLoc.Localize("Effects.TryNothing", "nothing in it can be played on its own");
    public readonly string TryUnsafe = PicklesLoc.Localize("Effects.TryUnsafe", "its files couldn't be loaded safely");
    public readonly string TryPenumbraRefused = PicklesLoc.Localize("Effects.TryPenumbraRefused", "Penumbra didn't take its files");
    public readonly string TryEndedSongFmt = PicklesLoc.Localize("Effects.TryEndedSong.Fmt", "Stopped trying {0}: a song started.");
    public readonly string TryEndedZoneFmt = PicklesLoc.Localize("Effects.TryEndedZone.Fmt", "Stopped trying {0}: you changed zones.");
    public readonly string TryEndedPenumbraFmt = PicklesLoc.Localize("Effects.TryEndedPenumbra.Fmt", "Stopped trying {0}: Penumbra reloaded.");
    public readonly string TryEndedApplyingFmt = PicklesLoc.Localize("Effects.TryEndedApplying.Fmt", "Stopped trying {0}: Cue-cumber is changing your DJ mod.");
    public readonly string TryBlockedPlaying = PicklesLoc.Localize("Effects.TryBlockedPlaying", "Stop the music to try an effect.");
    public readonly string TryBlockedPenumbra = PicklesLoc.Localize("Effects.TryBlockedPenumbra", "Penumbra isn't available.");
    public readonly string TryUnavailableGame = PicklesLoc.Localize("Effects.TryUnavailableGame", "Trying isn't available with this game version.");
    public readonly string TryBlockedNoCharacter = PicklesLoc.Localize("Effects.TryBlockedNoCharacter", "Your character isn't available.");
    public readonly string TryBlockedTextures = PicklesLoc.Localize("Effects.TryBlockedTextures", "This effect changes textures only; it shows on your DJ stage when you play.");
    public readonly string TryBlockedNotListed = PicklesLoc.Localize("Effects.TryBlockedNotListed", "This effect isn't in Pickles' list any more, so it can't be tried.");
    public readonly string TryConfirmFmt = PicklesLoc.Localize("Effects.TryConfirm.Fmt", "Download {0} to try {1}?");
    public readonly string TryConfirmButtonText = PicklesLoc.Localize("Effects.TryConfirmButton", "Download and try");
    public readonly string StateTrying = PicklesLoc.Localize("Effects.StateTrying", "Trying");
    public readonly string StateLeftover = PicklesLoc.Localize("Effects.StateLeftover", "Option deleted");
    public readonly string SizeMbFmt = PicklesLoc.Localize("Effects.SizeMb.Fmt", "{0} MB");
    public readonly string SizeKbFmt = PicklesLoc.Localize("Effects.SizeKb.Fmt", "{0} KB");
    public readonly string KeptFmt = PicklesLoc.Localize("Effects.Kept.Fmt", "Kept your changed files: {0}");
    public readonly string KeptMenusFmt = PicklesLoc.Localize("Effects.KeptMenus.Fmt", "Kept option groups you changed: {0}");
    public readonly string FailedFmt = PicklesLoc.Localize("Effects.Failed.Fmt", "{0} didn't go through: {1}");
    public readonly string WaitSong = PicklesLoc.Localize("Effects.WaitSong", "Waiting until no song is playing.");
    public readonly string WaitEditor = PicklesLoc.Localize("Effects.WaitEditor", "Close Pickles Playlist Editor to finish.");
    public readonly string WaitTryMod = PicklesLoc.Localize("Effects.WaitTryMod", "Waiting for Penumbra to drop the effect you were trying.");
    public readonly string WaitPenumbra = PicklesLoc.Localize("Effects.WaitPenumbra", "Waiting for Penumbra.");
    public readonly string WaitOtherTempFmt = PicklesLoc.Localize("Effects.WaitOtherTemp.Fmt", "A temporary setting from {0} on the DJ mod is holding the change.");
    public readonly string OverrideWarningFmt = PicklesLoc.Localize("Effects.OverrideWarning.Fmt", "Applying now reloads the DJ mod, which ends {0}'s temporary setting on it.");
    public readonly string RefusalNeedsMenus = PicklesLoc.Localize("Effects.RefusalNeedsMenus", "Your DJ mod is missing a menu this effect needs.");
    public readonly string RefusalNeedsFramework = PicklesLoc.Localize("Effects.RefusalNeedsFramework", "Update your DJ mod to use event jars.");
    public readonly string RefusalChangesBase = PicklesLoc.Localize("Effects.RefusalChangesBase", "This would change part of your DJ mod, so it wasn't added.");
    public readonly string RefusalHelperEdited = PicklesLoc.Localize("Effects.RefusalHelperEdited", "A hidden menu this effect shares was changed in your copy, so it wasn't added.");
    public readonly string RefusalHelperKeptFmt = PicklesLoc.Localize("Effects.RefusalHelperKept.Fmt", "The hidden menu \"{0}\" you changed no longer fits this effect. Delete it in Penumbra to add the effect.");
    public readonly string RefusalEventNotGated = PicklesLoc.Localize("Effects.RefusalEventNotGated", "This event jar isn't built to stay off until chosen, so it wasn't added.");
    public readonly string RefusalNameClash = PicklesLoc.Localize("Effects.RefusalNameClash", "That menu already has an option with this name.");
    public readonly string RefusalVersionMismatch = PicklesLoc.Localize("Effects.RefusalVersionMismatch", "The effect list is for another version of the DJ mod than yours. Update the DJ mod; if it is already up to date, Pickles hasn't published the list for it yet.");
    public readonly string RefusalManualEventCopy = PicklesLoc.Localize("Effects.RefusalManualEventCopy", "Your DJ mod has an event added by hand. Reinstall the DJ mod to add or remove effects here.");
    public readonly string RefusalNotRecorded = PicklesLoc.Localize("Effects.RefusalNotRecorded", "Only effects added here can be uninstalled here.");
    public readonly string RefusalPartOfMod = PicklesLoc.Localize("Effects.RefusalPartOfMod", "This is part of your DJ mod now.");
    public readonly string NoResults = PicklesLoc.Localize("Effects.NoResults", "No effects match.");
    public readonly string ChatStillOn = PicklesLoc.Localize("Effects.ChatStillOn", "Cue-cumber couldn't switch a newly added effect back off in one of your collections. Check the DJ mod's menus in Penumbra.");
    public readonly string RefusalNotMatched = PicklesLoc.Localize("Effects.RefusalNotMatched", "Cue-cumber hasn't recognised your DJ mod's version yet. Use Check now in Settings, Mods, DJ mod updates.");
    public readonly string Refresh = PicklesLoc.Localize("Effects.Refresh", "Refresh");

    // Widget labels with stable ids.
    public readonly string AddButton;
    public readonly string UninstallButton;
    public readonly string CancelButton;
    public readonly string RetryButton;
    public readonly string ApplyAnywayButton;
    public readonly string CloseButton;
    public readonly string KeepButton;
    public readonly string PlayAgainButton;
    public readonly string StopTryingButton;
    public readonly string TryConfirmButton;
    public readonly string OpenSettingsButton;
    public readonly string RefreshButton;
    public readonly string TitleText;

    public EffectsStrings()
    {
        AddButton = Add + "###fx-add";
        UninstallButton = Uninstall + "###fx-uninstall";
        CancelButton = Cancel + "###fx-cancel";
        RetryButton = Retry + "###fx-retry";
        ApplyAnywayButton = ApplyAnyway + "###fx-anyway";
        CloseButton = Close + "###fx-close";
        KeepButton = Keep + "###fx-keep";
        PlayAgainButton = PlayAgainText + "###fx-try-again";
        StopTryingButton = StopTryingText + "###fx-try-stop";
        TryConfirmButton = TryConfirmButtonText + "###fx-try-confirm";
        OpenSettingsButton = OpenSettings + "###fx-settings";
        RefreshButton = Refresh + "###fx-refresh";
        TitleText = Title + "###PicklesEffects";
        _ = string.Format(ConfirmUninstallFmt, "x", "y") + string.Format(QueuedFmt, "x", "y") + string.Format(PreparingFmt, "x", "y") + string.Format(ReadyFmt, "x", "y") + string.Format(AddedFmt, "x", "y") + string.Format(RemovedFmt, "x", "y") + string.Format(KeptFmt, "x", "y") + string.Format(FailedFmt, "x", "y") + string.Format(WaitOtherTempFmt, "x", "y") + string.Format(OverrideWarningFmt, "x", "y");
    }
}
