# Cue-cumber

An in-game Dalamud plugin for sync DJs. It lists the songs in your DJ mod (like Pickles), lets you filter them, and
plays a queue for you through Penumbra. When a song ends it picks the next song's option, waits a moment (2 seconds
by default), and redraws your character so the new song starts.

## Requirements

- FFXIV with Dalamud (API 15).
- Penumbra, with your DJ mod installed and enabled in your character's collection.
- Song names in the editor's format, which gives the plugin each song's length:
  `Title - Artist (124 BPM) [8B C] (00:03:04)`. Songs without a length still play, but won't move on by themselves:
  press Next.

## Install

Cue-cumber is a private plugin, served from Solona's unlisted plugin repository rather than the main listing.

1. In game, type `/xlsettings` and open **Experimental**.
2. Under **Custom Plugin Repositories**, add the repo URL Solona gave you (`https://dl.solona.info/u/<key>/repo.json`),
   tick **Enabled**, and save.
3. Open `/xlplugins` and install Cue-cumber.

## Using it

Type `/pickles` to open the window.

The first time you open it with songs loaded, a short tour points out the main parts. Skip tour, or closing the
full window, ends it (a tour paused by the mini player waits for the full window), and it doesn't come back on its own; Settings > Show the tour again replays it.

- **Library** (left): every song in your song mods, in a folder per playlist (click a folder to open it). Filter by
  name, artist, BPM range or Camelot key (click keys on the wheel; "Include compatible keys" adds the neighbours).
  Double-click a song to queue it at the end, or select several (Ctrl-click, or Shift-click to select every song
  from the last one you selected) and press Add selected. Right-click a song
  or folder for Queue at end or Queue next (right after the playing song). Drag a song, the selection, or a folder
  into the queue to place it anywhere. The double-arrow button on the song-count row closes every folder. With a
  filter on you can close folders too; they stay closed when Filter compatible follows an add or a right-click on a
  queued song, and changing a filter yourself opens the ones with matches again. Folders you close still count for Add all shown.
  Click a Song, Key, BPM, Energy or Length header to sort the songs inside each folder (a third click goes back). The
  circular-arrow button on the song-count row puts them back in Penumbra's order (the order each mod lists its options),
  which is also how the library starts. Folders keep their order: each mod's groups in order, mods by folder name.
- **Queue** (right): each row shows the song's full name. Double-click a row to play it now. Drag rows to reorder
  them, or click a Song, Key, BPM or Length header to sort. Drag a header border to resize a column, in the queue or
  the library (widths reset on restart). Right-click a row: Delete, or Filter compatible (the library shows songs within 10 BPM and the
  Energy either side setting (3 by default, one wider if fewer than 20 songs show), in its key or a compatible key;
  name and artist stay, and songs missing any of these are hidden; a song with no energy clears the energy range). The header shows the queue's total time (songs with no length in their name are
  counted as unknown) and the time left. The playing song can't be removed; use Next or Stop. Clear needs a second
  click. Save the queue under a name, then Load, Append or Delete saved queues. Load is only available while stopped,
  so a saved queue can't replace a set mid-song; Append works any time.
- **Now playing** (top): the song, its key and BPM, and a progress bar. The round button under the song plays, or
  stops while a song is on; the buttons beside it go to the previous or next song. Play, Next, Prev and Stop switch at
  once. Stop works even while Penumbra isn't ready; it picks the playlist's Off option and redraws.
  The button beside Settings switches to a mini player: the song with its key and BPM, its progress bar, the play
  buttons, and an "Up next" line with the next song, on a borderless rounded panel. Drag any empty part of it to
  move it. Its maximize button brings back the full window at its old size; its close button (or Esc) closes it, and
  `/pickles` brings it back. The mini player and the full window each come back where you left them, for the session.
- **Settings**: the Autoplay delay between songs (0 to 10 seconds; only autoplay waits), the On Play and On Stop
  emotes, the Expression after each song starts, Filter compatible on right-click and when adding songs (on by default: right-clicking a queued song, or adding songs to the
  end of the queue, runs Filter compatible for that song, or the last one added; the menu still opens), its Energy
  either side setting (0 to 9, 3 by default; 0 shows only the same energy), and which
  mods are your song mods. With one or two song mods installed they're picked for you.
- **On Play**: an emote (Step Dance by default) about a second after the song starts when you press Play while
  stopped; it replaces any emote you're doing, and Stop ends it (see On Stop). Untick it in Settings to turn it off.
- **On Stop**: when you press Stop while still doing the On Play emote, a short emote (Bow by default) runs about a
  second after the redraw, which ends the dance for people synced to you too. It's a normal emote, so people near you
  see it, and its chat text, as when you type it. Pick a short emote: a looping one keeps you dancing. If it's
  unticked in Settings, or can't run within 2 seconds (not unlocked, mounted, in combat, in a cutscene), Stop ends the
  dance on your screen only.
- **Expression**: the redraw at each song start clears your expression, so an expression (Smile by default) runs
  about a second after every song start (Play, Next, Prev, autoplay or a song's Play), after the On Play emote when
  you press Play while stopped. It doesn't stop the dance. It's a normal emote, so people near you see it and its chat
  text. It's skipped when it can't run (not unlocked, mounted, in combat, in a cutscene), and a change needs no redraw:
  the next song uses it. Expressions are picked under Expression only; the On Play and On Stop lists don't include
  them.

- **Energy**: songs tagged by the Pickles Playlist Editor show an energy from 1 (calm) to 10 (intense) in an Energy
  column you can sort by, and the library has an energy range filter (0 means no limit). The score is relative to your
  own mod's library, so with several song mods, filtering or sorting across them compares different scales.
  Right-click songs in the library or the queue and pick Energy to set your own value (shown highlighted) or Clear my
  energy. Your values outlive the editor renaming the song and are saved with the other settings. A thin line above
  the queue shows the set's energy in play order, with the playing song marked; songs with no energy leave gaps.

Chat commands: `/pickles play`, `/pickles next`, `/pickles prev`, `/pickles stop`, `/pickles config`.

The plugin follows changes to your song mods: songs or playlists added in the editor show up a couple of seconds after
the files are saved. Songs Penumbra hasn't loaded yet are marked until you reload the mod in Penumbra.

### Languages

The plugin's text follows Dalamud's UI language (Dalamud settings) and switches as soon as you change it. Besides
English it ships Japanese, German, French, Chinese (Simplified), Korean, Spanish and Russian. Those seven are
machine-translated and have not been reviewed by native speakers yet, so some wording may be off. Any other language
shows English. Song, mod and emote names come from your files and the game, and the chat commands stay
`/pickles play|next|prev|stop|config` in every language. Chinese and Korean text needs Dalamud itself set to that
language, which is when Dalamud loads those glyphs.

## Limits

- No pause or seek. The progress bar shows where the song is; it can't be dragged.
- Song length comes from the name only (the plugin doesn't read the audio).
- If you change the song in Penumbra yourself, or a temporary setting overrides it, the plugin doesn't know.
- Two songs with the same name in one playlist: only the first can play. Rename one in the editor.
- Zone changes and logging out stop auto-advance; press Play to restart the song.
- Only the main DJ mod is followed for changes: the Pickles Playlist Editor's mod when it's set and installed,
  otherwise your song mod with the most songs. Other song mods are re-read along with it, or when you press
  Look for song mods again.
- Editing a playlist while one of its songs plays can change what Penumbra plays; the next song switch puts it right.
- The emotes run on your own character; people synced to you may see the On Play emote cut short by the redraw, and
  keep dancing after Stop when the On Stop emote is off or can't run. Emotes are skipped when they can't run (not
  unlocked, mounted, in combat, in a cutscene).
- The Expression shows on your own screen; people synced to you may lose it when they redraw you.
- If a game error turns emotes off, settings says so; reload the plugin to turn them back on.
- Energy comes from the name only. Update Cue-cumber before the editor build that writes energy tags (`[E7]`):
  older Cue-cumber builds read the tag as part of the title, so queued and saved songs can go missing after the rename.
- Your own energy values are lost if an older Cue-cumber build (without energy) saves its settings.

## Maintainer notes

- Build: `dotnet build PicklesPlayback/PicklesPlayback.csproj -c Release`. Tests:
  `dotnet test PicklesPlayback.Tests/PicklesPlayback.Tests.csproj -c Release` (quick suite: `--filter "Speed!=Slow"`).
  `PicklesPlayback.slnx` holds both projects.
- Version is `yyMM.<commit count>`, so builds in the same month only go up. Bump `Plugin.BuildNumber` for every build
  meant for the game.
- This repo is private. Builds ship from the owner's machine through `solona-m/unlisted-plugins`
  (`E:\repos\unlisted-plugins`), never from CI. Nothing runs the tests for you, so:
  0. Start from a clean tree (`git status --porcelain` prints nothing) and run the full test suite.
  1. `dotnet build PicklesPlayback/PicklesPlayback.csproj -c Release`
  2. `./tools/check-package.ps1 -Zip PicklesPlayback/bin/Release/win-x64/PicklesPlayback/latest.zip -Version <AssemblyVersion> -MaxBytes 4MB`
     checks a clean tree, size, manifest name and version, and the changelog.
  3. In unlisted-plugins: `scripts/publish-plugin.sh <this repo>/PicklesPlayback/bin/Release/win-x64/PicklesPlayback "<changelog>"`,
     then commit its `repo.json`. It refuses to overwrite a published version, so commit here first to bump it.
- Text: every user-facing string goes through a holder in `PicklesPlayback/Localization/Strings.cs`
  (`PicklesLoc.Localize("Area.Key", "English")`, both arguments literals). Add the key there, run
  `--filter "FullyQualifiedName~LocalizationTests"`, paste the JSON block `CodeKeysMatchEnglishJson` prints into
  `Localization/en.json` with a translator note, and add the translation to the seven other `Localization/*.json` files.
  When the English meaning changes, change the key too, so stale translations show up as missing instead of wrong.
- No `IconUrl`: a private repo's files aren't public, so installed copies show the default icon (dev builds use
  `images/icon.png`).

## License

MIT. Penumbra IPC labels and signatures are copied from Penumbra.Api (MIT). The song name format and Camelot mapping
follow the Pickles Playlist Editor.
