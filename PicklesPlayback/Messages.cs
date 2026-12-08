namespace PicklesPlayback;

/// <summary>English UI text in one place, ready to translate later.</summary>
internal static class Messages
{
    public const string PlayingCantBeRemoved = "The playing song can't be removed. Use Next or Stop.";
    public const string NoBpmKeyOrEnergy = "This song has no BPM, key or energy.";
    public const string AutoFilterCompatibleLabel = "Filter compatible on right-click and when adding songs";
    public const string AutoFilterCompatibleHelp = "Right-click a queued song, or add songs to the end of the queue, and the library shows songs that mix well with it (the last one added, when you add several): within 10 BPM and the energy set below, in a compatible key. Name and artist stay. Songs missing any of these are hidden. Right-click still opens the menu.";
    public const string CompatibleEnergyRangeLabel = "Energy either side";
    public const string CompatibleEnergyRangeHelp = "How far energy can be from the song you filter by, on either side: 3 shows 2-8 for a song at 5. 0 shows only the same energy. If fewer than 20 songs show, the range goes one wider. Used by every Filter compatible, the queue menu item included, even with the box above off. A change applies the next time Filter compatible runs.";
    public const string PenumbraMissing = "Penumbra isn't running. Cue-cumber needs it to switch songs.";
    public const string PenumbraIncompatible = "This Penumbra version isn't supported (needs API 5).";
    public const string PenumbraModsDisabled = "Penumbra mods are turned off.";
    public const string NoCharacter = "Your character isn't loaded.";
    public const string NoCollection = "Your character has no Penumbra collection.";
    public const string Ready = "Ready.";

    public const string EntryStale = "This song is no longer in the mod.";
    public const string DuplicateName = "Duplicate name in playlist, only the first can play (rename in the editor).";
    public const string NotLoaded = "Not loaded in Penumbra, reload the mod.";
    public const string NoOffOption = "This playlist has no Off option, so the song can't be silenced from here.";
    public const string NothingPlayable = "Nothing in the queue can be played.";
    public const string AllFailed = "No song in the queue could be selected in Penumbra.";
    public const string PenumbraStopped = "Penumbra stopped. Press Play to restart the song.";
    public const string ZoneChange = "Zone change or logout. Press Play to restart the song.";
    public const string PenumbraNotAvailable = "Penumbra isn't available.";
    public const string WaitingForCharacter = "Waiting for your character to redraw.";

    public const string DelayHelp = "Only between songs during autoplay; Play, Next, Prev and Stop switch at once.";
    public const string EmoteHelp = "Done about a second after the song starts, when you press Play while nothing is playing; it replaces any emote you're doing. Skipped if it can't run (not unlocked, mounted, in combat, in a cutscene). Expressions are picked under Expression.";
    public const string EmoteNotUnlocked = "Not unlocked on this character, so it's skipped.";
    public const string EmoteDefaultMissing = "Step Dance wasn't found in the game data. Pick an emote.";
    public const string EmoteListUnreadable = "The emote list couldn't be read.";
    public const string EmotesOff = "Emotes are off until the plugin reloads (a game error).";
    public static string EmoteNotInGame(int id) => $"Emote #{id} isn't in this game version. Pick another.";
    public const string StopEmoteLabel = "Do an emote when I press Stop";
    public const string StopEmoteHelp = "Done about a second after Stop, only while you're still doing the On Play emote, so people synced to you see the dance end too. Pick a short emote: a looping one keeps you dancing. If it can't run (not unlocked, mounted, in combat, in a cutscene), Stop ends the dance on your screen only. Expressions are picked under Expression.";
    public const string StopEmoteDefaultMissing = "Bow wasn't found in the game data. Pick an emote.";
    public const string StopEmoteSameAsPlay = "This is also your On Play emote, so Stop ends the dance on your screen only. Pick another.";
    public const string ExpressionEmoteLabel = "Do an expression when each song starts";
    public const string ExpressionEmoteHelp = "Done about a second after each song starts (Play, Next, Prev, autoplay or a song's Play), since the redraw clears your expression; after the On Play emote when you press Play while stopped, and it doesn't stop the dance. It's a normal emote, so people near you see it and its chat text. Skipped if it can't run (not unlocked, mounted, in combat, in a cutscene). A change needs no redraw: the next song uses it. Expressions are picked here only.";
    public const string ExpressionDefaultMissing = "Smile wasn't found in the game data. Pick an expression.";
    public const string ExpressionNoneFound = "No expressions were found in the game data.";
    public static string ExpressionNotExpression(int id) => $"Emote #{id} isn't an expression. Pick one from the list.";
    public const string ExpressionNotUnlocked = "Not unlocked on this character, so it's skipped.";
    public static string EmoteIsExpression(int id) => $"Emote #{id} is an expression. Pick it under Expression.";
    public const string StopEmoteNotUnlocked = "Not unlocked on this character, so Stop ends the dance on your screen only.";

    public static string TooManySongMods(int max) => $"Pick at most {max} song mods.";

    public static string TooManyEnergyOverrides(int max, int clear) =>
        $"You can set your own energy on at most {max} songs. Clear at least {clear} first.";

    public const string TourNowPlayingTitle = "Now playing";
    public const string TourNowPlayingBody = "The song that's on, its key and BPM, and how far in it is. The round button plays, or stops while a song is on; the side buttons go to the previous or next song.";
    public const string TourFiltersTitle = "Find songs";
    public const string TourFiltersBody = "Filter by name, artist, BPM range and energy (0 means no limit). Keys opens the Camelot wheel: click keys, and tick Include compatible keys for the neighbours. Clear resets the filters.";
    public const string TourSongsTitle = "Library";
    public const string TourSongsBody = "Double-click a song to queue it, or a folder to queue every song shown in it. Ctrl- or Shift-click to select several, then press Add selected. Right-click for Queue next or to set your own energy. Drag songs into the queue to place them anywhere. With Filter compatible on (in Settings), adding songs shows the ones that mix well with the last.";
    public const string TourQueueTitle = "Queue";
    public const string TourQueueBody = "Plays top to bottom. Drag to reorder, double-click a song to play it now, right-click for Filter compatible. With Filter compatible on in Settings, one right-click shows the songs that mix well with it. Once queued songs have energy, a line above shows how the set rises and falls.";
    public const string TourSavedTitle = "Saved queues";
    public const string TourSavedBody = "Name the queue and press Save. Saved queues then appear here to Load (while stopped) or Append (any time).";
    public const string TourSettingsTitle = "Settings";
    public const string TourSettingsBody = "Autoplay delay, the emotes on Play and Stop, the expression after each song starts, Filter compatible on right-click and when adding songs, and which song mods to use. /pickles play, next, prev and stop work from chat. \"Show the tour again\" is at the bottom of Settings.";
    public const string TourBack = "Back";
    public const string TourNext = "Next";
    public const string TourDone = "Done";
    public const string TourSkip = "Skip tour";
    public const string TourHelpHeading = "Help";
    public const string TourReplay = "Show the tour again";
    public const string TourNeedsSongs = "The tour starts once your song mod's songs are loaded.";

    public static string GroupHasNoOff(string group) => $"Playlist '{group}' has no Off option and may override this song.";
}
