# Cue-cumber

An in-game Dalamud plugin for sync DJs. It lists the songs in your DJ mod (like Pickles), lets you filter them, and
plays a queue for you through Penumbra. When a song ends while the window is open, it picks the next song's option,
waits a moment (2 seconds by default), and redraws your character so the new song starts.

## Requirements

- FFXIV with Dalamud (API 15).
- Penumbra, with your DJ mod installed (Cue-cumber turns it on for you, temporarily).
- Song names in the editor's format, which gives the plugin each song's length:
  `Title - Artist (124 BPM) [8B C] (00:03:04)`. Songs without a length still play, but won't move on by themselves:
  press Next. Songs the editor has tagged show the title and artist from their file's tags; the stats still come from
  the name.
- Optional: [Honorific](https://github.com/Caraxi/Honorific), to show the playing song as your title.
- Optional: the DJ Pickles dances, for the song title scroller.

## Install

Cue-cumber is in Solona's plugin repository, alongside Proteus, Camera Tools and Milieu.

### Add the plugin repository

**Already have Proteus, Camera Tools or Milieu installed? Skip this:** Cue-cumber comes from the same repository.

1. In game, type `/xlsettings` and open **Experimental**.
2. Under **Custom Plugin Repositories** (the first time, read the warning and click **Ok, I have read and
   understood this warning** once it unlocks), paste `https://dl.solona.info/repo.json` into the empty row and
   click **+**. Check that **Enabled** is ticked, then click **Save**.

### Install Cue-cumber

Type `/xlplugins`, search for **Cue-cumber**, and install it.

### Moving from Solona's private repository

If you installed Cue-cumber from the private repository Solona shared before, that copy gets no further updates.
To switch:

1. Add the plugin repository above.
2. In `/xlplugins` > **Installed plugins**, uninstall Cue-cumber. Don't pick Dalamud's option to delete its data or
   reset its settings.
3. Install Cue-cumber again from the list. Your settings and saved queues are kept.

Keep the private repository only if you use another plugin from it.

## Using it

Type `/pickles` to open the window.

The first time you open it with songs loaded, a short tour points out the main parts. Skip tour, or closing the
full window, ends it (a tour paused by the mini player waits for the full window), and it doesn't come back on its own; Settings → Help → Show the tour again replays it.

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
- **Headphone mode**: the play button at the start of each library song plays it on your PC's own speakers or
  headphones, so you can hear a song before queueing it. Each queued song has a headphones button at its start that does
  the same; the triangle at the row's end, Play this now, performs the song to everyone instead. (A very narrow queue
  hides the headphones button: widen the Song column.) It doesn't touch the queue or Penumbra: a song being performed
  keeps playing for everyone else, other players don't hear the preview, and nothing is queued. While a song plays, the
  game's music is muted, as /bgm does, and comes back when it stops. If you had muted it yourself, or turn it back on
  during the preview, Cue-cumber leaves it as you set it. Press the button again (it shows Stop while that
  song plays), or the stop button on the line under the songs, to stop; pressing another song's button switches to it.
  That line shows what's playing (or why a song couldn't play) and has its own volume (50% by default, saved); click or
  drag the bar under it to jump. If you're performing, you won't hear your own set meanwhile (see Limits).
  Closing the window or switching to the mini player stops it.
- **Queue** (right): each row shows the song's full name, after a headphones button to hear it
  yourself. Double-click a row to play it now. Drag rows to reorder
  them, or click a Song, Key, BPM or Length header to sort. Drag a header border to resize a column, in the queue or
  the library (widths reset on restart). Right-click a row: Delete, or Filter compatible (the library shows songs within 10 BPM and the
  Energy either side setting (3 by default, one wider if fewer than 20 songs show), in its key or a compatible key;
  name and artist stay, and songs missing any of these are hidden; a song with no energy clears the energy range). The header shows the queue's total time (with the autoplay delay between songs; songs with no length in their name are
  counted as unknown) and the time left. The playing song can't be removed; use Next or Stop. Clear needs a second
  click. Auto mix (two clicks) reorders the songs still to play so each mixes into the next: compatible keys first,
  then BPM, with energy following the shape you pick with the arrow beside the button. It avoids more than 2 songs in a
  row in one key when another good match is left. The shapes: Mountain (the default: builds to a peak, then eases off),
  Explosive start (opens at the top and eases down), Big finish (saves the highest energy for the end; after a song that
  has played, it may start roughly) and Waves (rises and falls about every 6 to 8 songs; one mountain with fewer than 12
  songs that have energy). A set in many different keys will follow a shape more loosely, because avoiding clashes comes
  first. Explosive start and Big finish treat a song without energy as a quiet one. Songs with no key, BPM or energy go after the mixed ones, so after Big finish's finale too,
  and songs that can't play stay where they are. The status line shows how many known key or BPM jumps were left. It
  can't be undone, so save the queue first to keep an order. Save the queue under a name, then Load, Append or Delete saved queues. Load is only available while stopped,
  so a saved queue can't replace a set mid-song; Append works any time.
- **Now playing** (top): the song, its key and BPM, and a progress bar; click or drag it to jump in the song (see
  Limits). Once the Pickles Playlist Editor has analysed the song, its waveform takes the bar's place, and works the
  same way (other players can read the same files: [docs/waveform-format.md](https://github.com/solona-m/PicklesPlayback/blob/main/docs/waveform-format.md)). The round button under the song plays, or stops while a song is on; the buttons beside it go to the
  previous or next song. Play, Next, Prev and Stop switch at once. Stop works even while Penumbra isn't ready. While a song is on, it removes Cue-cumber's temporary settings and
  redraws, so your saved settings come back (see Penumbra settings). When the queue runs out, it acts as if you pressed
  Stop: Cue-cumber's temporary settings are removed at once, with no autoplay delay, you're redrawn (half a second later
  if you were doing the On Play emote), and the On Stop emote runs. If a song is still on while nothing plays, say after a
  zone change, a Stop button shows at the left of the play buttons.
  The button beside Settings switches to a mini player: the song with its key and BPM, its progress bar, the play
  buttons, and an "Up next" line with the next song, on a borderless rounded panel. Drag any empty part of it to
  move it. Its maximize button brings back the full window at its old size; its close button closes it (Esc can close
  it too), and `/pickles` brings it back. While it's closed, autoplay stops: the song that's on plays out and stays
  selected, with no next song, no automatic stop and no On Stop emote. The mini player and the full window each come back where you left them, for the session.
- **Settings** (tabs: Mods, Playback, Character, Advanced and Help; hover a (?) for what a setting does): the Autoplay delay between songs (0 to 10 seconds; only autoplay waits; the end of the queue switches
  at once, like Stop), the On Play and On Stop
  emotes, the Expression after each song starts, the Honorific title, Filter compatible on right-click and when adding songs (on by default: right-clicking a queued song, or adding songs to the
  end of the queue, runs Filter compatible for that song, or the last one added; the menu still opens), its Energy
  either side setting (0 to 9, 3 by default; 0 shows only the same energy), and which
  mods are your song mods (a dropdown with a search box; tick several, most songs first, and the ones you chose are
  listed under it). With one or two song mods installed they're picked for you.
- **On Play**: an emote (Step Dance by default) about a second after the song starts when you press Play while
  stopped; it replaces any emote you're doing, and Stop or the end of the queue ends it (see On Stop). When the song's dance is
  made for another emote, that one runs instead, if you have it. Untick it in Settings to turn it off.
- **On Stop**: when you press Stop, or the queue runs out, while still doing the On Play emote, a short emote (Bow by default) runs right
  away, before the redraw, which ends the dance for people synced to you too. It's a normal emote, so people near you
  see it, and its chat text, as when you type it. Pick a short emote: a looping one keeps you dancing. If it's
  unticked in Settings, or can't run within 2 seconds (not unlocked, mounted, in combat, in a cutscene), Stop ends the
  dance on your screen only.
- **Expression**: the redraw at each song start clears your expression, so an expression (Smile by default) runs
  about a second after every song start (Play, Next, Prev, autoplay or a song's Play), after the On Play emote when
  you press Play while stopped. It doesn't stop the dance. It's a normal emote, so people near you see it and its chat
  text. It's skipped when it can't run (not unlocked, mounted, in combat, in a cutscene), and a change needs no redraw:
  the next song uses it. Expressions are picked under Expression only; the On Play and On Stop lists don't include
  them.
- **Honorific title** (needs the Honorific plugin; off by default): tick Show the playing song as my title in Settings
  and, while a song plays, your title shows its name and artist as the library shows them (`Title - Artist`, without
  BPM, key or length), below your name, or above it with Show it above my name. It changes at each song's start; the
  old title stays through the autoplay delay. Stop, the end of the queue, the queue stopping after a song ends with the
  window closed, unticking it, or logging out brings your own Honorific title back. A name longer than Honorific's 32
  characters is cut with "...", keeping a short artist (`Very Long Song Ti... - Artist`). People synced to you see it
  through Honorific's title sharing. While it's on it replaces your own Honorific title. Without Honorific, Settings
  says so and nothing else happens.
- **Song title scroller** (off by default): tick Scroll the playing song's title above my head in Settings and, while
  you dance a DJ Pickles dance, a panel above your head scrolls the whole `Title - Artist`, however long, in rainbow
  colours and the rounded Fredoka font (Japanese, Chinese, Korean, Cyrillic and Greek come from the game's own font;
  emoji and Arabic are left out; Hebrew reads right to left). People synced to you see it too. Drawing the title can
  make the game hitch for a moment at each song switch. It works through `vfx/pickles20.avfx`, a slot the DJ Pickles
  dance loops call but the DJ mod leaves empty: for each song Cue-cumber adds its own temporary Penumbra mod that fills it, with a new copy of the
  effect and the title's picture. Your DJ mod isn't changed. Stop, the end of the queue, unticking it, or logging out
  removes it.
- **Switch songs without redrawing me** (Settings → Advanced → Experimental, off by default): when only the song changes, Cue-cumber
  stops the dance's song sound and lets it play again, so the game picks up the new song without redrawing you. Your
  dance keeps going and the song can't miss its start. Dance or VFX changes (unless Change dances and VFX without
  redrawing me is on), Play from Stop, Stop and Apply now still redraw, and so does every switch while the song title
  scroller is on. Anything it can't do falls back to a redraw.
  It hooks game functions, so a game update can turn it off (Settings says so). People synced to you hear the new
  song only once their sync plugin re-sends your files when a song option changes; PlayerSync doesn't yet, so for now
  they keep hearing the old song. See `docs/design/song-swap.md`.
- **Change dances and VFX without redrawing me** (under the song swap, off by default): when a song's dances & VFX, or
  Apply now, change only dance and VFX options and you're still in the dance emote Cue-cumber started, Cue-cumber does a
  dance emote again instead of redrawing you. Two ways: restart the dance loop quietly (your screen only, no start
  part), or play an emote you pick (sent to the server, so others see it; pick a looping dance emote your DJ mod
  replaces, with its song effect, and one with no start part). Anything else, or anything it can't do, redraws. If the
  dance or VFX doesn't change, try the other way. People synced to you see the change when their sync plugin re-sends
  your files: PlayerSync does that when the new dance or VFX loads a file it hasn't seen from you yet, then redraws you
  on their side. See `docs/design/dance-vfx-swap.md`.
- **Save the last hour of logs** (Settings → Help, below Show the tour again): pick a folder and Cue-cumber writes its
  lines from dalamud.log for the last hour there as `Cue-cumber <date>.log`, to attach to a bug report. Folder
  paths in it are cut to their last part, and nothing is uploaded. Detailed lines are only included when Dalamud's
  log level, in /xldev, is Debug or lower. Every change Cue-cumber makes to Penumbra (the mod, playlist and song set,
  each redraw, whether Penumbra accepted it) and what caused it (a button, a chat command, autoplay, a retry) is
  logged at the default level, so it is always in the saved file.
- **Penumbra settings**: Every change Cue-cumber makes in Penumbra for playback is a temporary setting, and your saved
  collection is never changed for it. The exceptions are DJ mod updates and Effects (below): after an update, or an
  effect you add or uninstall, moves an option in Pickles' DJ mod, Cue-cumber re-selects your choice for it in your
  saved collection, and an effect it adds is never left selected. While a song is on, with Penumbra's mods tab on your character's collection, the mod shows as
  temporarily set by Cue-cumber. Changes you make in that mod's settings in Penumbra while it shows this go into
  Cue-cumber's temporary setting: they aren't saved, and they end when you press Stop, when the queue runs out, or
  when Cue-cumber unloads. Penumbra's right-click Disable Temporarily makes a temporary setting of your own instead,
  which stays until Penumbra restarts or the next song switch replaces it; Stop leaves it in place. To change your
  saved settings, click the 'temporarily set by Cue-cumber' bar in Penumbra to remove the temporary setting first;
  the next song switch sets it again. Stop, and the queue running out, remove all of Cue-cumber's temporary settings
  in your character's collection (on the song mod, and on any playlist in another song mod it turned off), so the
  'temporarily set by Cue-cumber' bar goes and your saved settings come back at the redraw. That includes the dances
  and VFX Cue-cumber set: those mods go back to your saved settings too. If your saved settings
  have a song selected, in the song mod or another song mod, that song plays after Stop's redraw. To keep Stop
  silent, pick Off or disable the mod in your saved settings in Penumbra. Unloading or turning off Cue-cumber removes
  its temporary settings; your own settings come back at your next redraw. Cue-cumber builds before temporary
  settings enabled the mod and changed the song in your saved collection, so a song may still be selected there;
  those changes stay until you change them in Penumbra. A jump on the progress bar also adds a hidden Cue-cumber
  temporary mod in your character's collection, pointing the song at a cut copy of its rest (written in Cue-cumber's
  own config folder, never in the mod). It ends at the next song, at Stop (or `/pickles stop`, or Play, after the queue
  stopped with the window closed), or when Cue-cumber unloads.

- **Energy**: songs tagged by the Pickles Playlist Editor show an energy from 1 (calm) to 10 (intense) in an Energy
  column you can sort by, and the library has an energy range filter (0 means no limit). The score is relative to your
  own mod's library, so with several song mods, filtering or sorting across them compares different scales.
  Right-click songs in the library or the queue and pick Energy to set your own value (shown highlighted) or Clear my
  energy. Your values outlive the editor renaming the song and are saved with the other settings. A thin line above
  the queue shows the set's energy in play order, with the playing song marked; songs with no energy leave gaps.

- **Dances & VFX**: each queued song can change your dance and VFX when it starts. The Dance tab of the panel under
  the library lists every dance installed in Penumbra: search it by dance, creator or mod, and the dances you used last
  come first. Pick one and Cue-cumber uses its mod for as long as a queued song needs it, with no trip to Settings; the
  list is kept between sessions and only changed mods are read again (the refresh button next to the search reads them
  all). For VFX, or to change a group's role, tick mods in Settings. In Settings → Mods, open the dropdown under Dances & VFX,
  type in its search box to find a mod by name or folder, and tick the mods that hold them: a dance & VFX pack, or a song mod
  with dance or VFX groups of its own. The number before each mod is how many dances and VFX it has, and the list shows
  the mods with the most dances and VFX first. Cue-cumber suggests mods with such groups but never ticks one for you in
  Settings (a mod used from the Dance tab is added for its dances only, and goes when no queued song uses it). Not
  yet: a dance that is a mod's always-on content, with no option to pick, isn't listed. Each ticked mod is listed
  under the dropdown with each group's role (Dance, VFX or Leave alone), guessed from its files, and you can change
  it. Until the mods have been looked through, the dropdown offers Look for dance & VFX mods again. Until you tick
  one, a strip at the top of the window points to the Dances & VFX panel; close it with its x, or open Settings, and
  it doesn't come back.
  - The **Dances & VFX** bar under the library opens a panel over the library. While it's open, click a queued song
    to edit it (Ctrl-click or Shift-click for several); with none picked, it edits the next song. Pick a dance on the
    Dance tab, or set VFX groups on the VFX tab. A song keeps what earlier songs set unless it changes it, like a
    lighting board: "No change · Red (from #1)" means song #1 turned it Red. Esc closes the panel first (a second
    Esc closes the window), as does the arrow at its top right.
  - Drag a dance or VFX row by its grip onto a queued song to set it there (or on every picked song, when you drop on
    one of them). Each song's changes show as lines under it; click a line to edit it, or the x to clear it. Show
    changes, above the queue, swaps the lines for small icons. Right-click a song for Edit dances & VFX, Copy cue and
    Paste cue.
  - The changes go in with the song switch, as temporary settings, with the song's redraw. Apply now writes the
    playing song's changes at once; it redraws you, so the song starts again (or, with the experimental Change dances
    and VFX without redrawing me, a dance emote runs again instead: quietly on your screen, or your chosen emote, which
    is sent to the server so others see it). Stop, and the queue running out, also
    take dances and VFX back to your saved settings (see Penumbra settings). When the dance changes, the On Play emote's
    loop starts again on your screen, without its intro. Nothing is sent to the server for it, so people watching you
    see the new dance only through their sync tool's redraw, and may see the old dance or be out of step until your
    next full emote. A dance made for another emote (one that replaces Hum, say) is done with that emote, in full, and the
    On Play emote comes back with the next song that needs it: those are normal emotes, so people near you see them.
    You can turn that off in Settings. Saved queues keep their songs' changes.
  - When a song's dance has its own looping music, you hear your queued song instead. Sound effects stay, and so does music
    that doesn't loop by itself (some K-pop dances, Thriller) and the music of dances in a group where you can pick several.
  - The DJ mod's stages and effects also show on queued dances that weren't made for it. Cue-cumber makes a copy of the dance with
    the effects added, in a `Cue-cumber dance` folder in your Penumbra mod folder; your mods aren't changed, and old copies are
    cleared by themselves. On a venue stage with its booth on,
    such a dance is moved forward or back to stand at the booth, when it starts. Floor dances, and some files this app can't
    move, stay where they are; dances for two and pole dances are moved like any other, so they may look off. Some dances, mostly
    those made for the Songbird emote, can't be changed: they show no effects and keep their own music.

Chat commands: `/pickles play`, `/pickles next`, `/pickles prev`, `/pickles stop`, `/pickles config`, `/pickles effects`.
They work with the window closed too; autoplay runs only while it's open.

The plugin follows changes to your song mods: songs or playlists added in the editor show up a couple of seconds after
the files are saved. Songs Penumbra hasn't loaded yet are marked until you reload the mod in Penumbra.

### DJ mod updates

If you have Pickles' DJ mod installed, Cue-cumber keeps it up to date: it downloads only the files Pickles changed and
applies them when no song is playing and the Playlist Editor is closed. Songs, dances and pictures you added with the
Playlist Editor stay, and so do your menu choices. A notice shows what changed and anything of yours that was kept. If
you edited a picture whose panel changed, the notice tells you to redo it in the Playlist Editor.

Settings → Mods → **DJ mod updates** shows the status, has **Check now**, and lets you turn automatic updates off (then
**Update now** applies a downloaded update). Pickles' V6 mod is found by itself; a copy from before V6.54 needs the V6.54 pack installed once.

With two game clients open, only the first one updates the DJ mod. The other says a file is in use and takes over once the
first is closed; an effect you add or uninstall there has to be tried again then.

An animated picture you put on the booth with the Playlist Editor moves along when Pickles moves the booth, and booths
that were left behind by an earlier update are put right at the next check. If one can't be moved, Settings says so.
Not using Cue-cumber for updates, or the booth looks out of place? Install the full DJ mod again, then add the picture again in
the Playlist Editor: adding it again on its own keeps the old place.

Dances you added before V6.588 can still have the old wings, which then show as a second pair. Settings lists those dances, and
**Remove the old wings** takes only the wings out, when no song is playing. The originals are kept in Cue-cumber's config folder,
under `mod-update/old-dances`. To put one back, copy it from there to the same place in the DJ mod's folder: the path after
the folder with the 8-character name is its path in the mod. A dance that can't be changed is listed too: add the original again with the Playlist Editor.

### Effects

**Add Effects** on the main window (or `/pickles effects`) shows every DJ Pickles effect with a preview. **Add** puts one
into your DJ mod, off until you choose it in Penumbra; **Uninstall** takes back out what you added here (files and
option groups you changed stay; the window lists them), even if you deleted its option in Penumbra. After you reinstall the DJ
mod, what you added to the old copy no longer counts. Event jars, like New Year's, are in their own tab and need a DJ mod with the event menus (V6.586 or
later). The game's own effects are listed too, marked untested. Changes wait for the same moments as DJ mod updates.

**Trying an effect.** Click an effect's picture to play it on your character, as VFXEditor does, without adding it to
your DJ mod and without a dance.
Cue-cumber downloads it if your DJ mod doesn't have it (asking first above 50 MB) and serves its files through a hidden
Penumbra temporary mod, which is never saved. **Play again** replays it; **Stop trying**, clicking the picture again,
closing the window, starting a song or changing zones ends it. Trying an effect changes it for every character on
your screen while you try. It calls game functions: if a game update moves them, trying turns itself off.

### Languages

The plugin's text follows Dalamud's UI language (Dalamud settings) and switches as soon as you change it. Besides
English it ships Japanese, German, French, Chinese (Simplified), Korean, Spanish and Russian. Those seven are
machine-translated and have not been reviewed by native speakers yet, so some wording may be off. Any other language
shows English. Song, mod and emote names come from your files and the game, and the chat commands stay
`/pickles play|next|prev|stop|config|effects` in every language. Chinese and Korean text needs Dalamud itself set to that
language, which is when Dalamud loads those glyphs.

## Limits

- No pause. Seeking (click or drag the progress bar in the full window; the mini player's bar only shows where the
  song is) needs a known song length and an unencrypted Ogg song file, as playlist songs are; other songs show why they
  can't. A jump redraws you (or, with Switch songs without redrawing me on, swaps the song), so the song stops for a
  moment, and it lands a little before the point: usually under a
  second, a few seconds in some songs (the bar shows where it really landed). A jump under a second in restarts the
  song. A jump past the real end of a song whose name says it's longer than its audio lands 1 second before that end. If you
  change the song in Penumbra while a jump is on, the jumped song may keep playing until the next song or Stop.
- People synced to you hear a jump too, a little after you: each jump shares a new copy of the rest of the song, which
  they download first. While a jump is on, its file sits in a `Cue-cumber seek` folder in your Penumbra mod folder (sync
  plugins only share files from there). It isn't a mod, Penumbra doesn't list it, and it goes at the next song, Stop or
  unload. If one is ever left behind (say, after uninstalling following a crash), it's safe to delete.
- Song length comes from the name only (the plugin doesn't read the audio, except to play it in headphone mode).
- Headphone mode plays on Windows' default output device; there's no choice of device yet, so set the default you want
  (the headphones) in Windows. Other players and sync plugins never get it, but anything that records or shares your
  PC's sound (stream, screen share, a recording) picks it up along with the game. It shows as a separate FFXIV entry in
  the Windows volume mixer. It plays the song once, with no pause; the bar under the headphone line jumps. It keeps playing while the game's UI
  is hidden. Only unencrypted Ogg song files, as playlist songs are, can play; other songs say why they can't. Muting
  the game's music (also with /bgm or in the sound settings) silences a song you're performing on your own PC too, as
  it plays as the game's music; the people synced to you still hear it.
  If the game closes or crashes while a song is playing in headphone mode, or the game's System Configuration window
  was open while it played (pressing OK or Apply there may write the mute back), the game's music may stay muted:
  type /bgm to bring it back.
- Each song start leaves one line in Dalamud's log saying whether the song's sound plays on your side, with what's
  needed to find out why not. When it doesn't, a chat line only you see (at most once an hour) asks you to save the log
  from Settings → Help and send it. When a dance that has played songs stays silent for 2.5 seconds, Cue-cumber also
  restarts your dance's loop on your own screen, up to twice, which should start its effect and the song (not yet proven in
  game). You then hear that song a few seconds behind the others and miss as much of its end; the progress bar keeps
  their time. Nothing in Penumbra changes, and nothing is sent.
- The song swap is experimental: it only works with dances that play the song through their effect (the DJ Pickles
  dances), only once the dance's song has played since the setting was turned on, and only for your own character.
  People synced to you still get whatever their sync plugin does when your files change.
- The waveform needs the Pickles Playlist Editor's analysis of the song. It analyses its DJ mod's songs, so songs from
  other mods show the plain bar. It follows the audio's real length, so a song whose name gives a different length
  shows a gap at the end or loses its tail. It shows in the full window only.
- If you change the song in Penumbra yourself, the plugin doesn't know.
- Two songs with the same name in one playlist: only the first can play. Rename one in the editor.
- Zone changes and logging out stop auto-advance; press Play to restart the song.
- The Honorific title follows the queue, not what Penumbra has selected: it stays while the queue is interrupted (a
  zone change, Penumbra stopping) until Stop, and clears when a song ends with the window closed even though that song
  stays selected. Logging out ends it; it comes back at the next song you play.
- The song title scroller shows only while you dance a DJ Pickles dance whose loop calls `vfx/pickles20.avfx`: every
  dance in DJ Pickles Base Mod Pack V5.0.7 except TMP: BPM Breakdown and TMP: BeatzBunny. It starts with the dance's
  loop, not its intro, and turns on or off with the next redraw (the next song), not at once. If another mod you have
  enabled fills `vfx/pickles20.avfx`, that mod wins and Settings says so. Its files sit in a `Cue-cumber title` folder
  in your Penumbra mod folder (sync plugins only share files from there); it isn't a mod, Penumbra doesn't list it,
  and anything left behind after a crash is cleared at the next start. Each song is a new file under a new name, as
  it has to be for synced players to see it, so sync plugins that keep a list of the files they've sent see one more
  per song for the session. A title is drawn in the background; a song starts up to half a second later when its title
  isn't ready, and plays without one if it takes longer.
- Honorific shares title changes at most about once every 5 seconds, so quick skips reach people synced to you late;
  the last title wins. A title another plugin set on you through Honorific is replaced while Cue-cumber's is on, and
  Stop clears it without bringing it back. Unloading Cue-cumber during a loading screen can leave the song's title on
  until you log out or Honorific reloads.
- While the window is closed (Esc can close it too), Cue-cumber changes no songs on its own: when a song ends it stays
  selected in Penumbra and the queue stops. Chat commands still switch songs. Reopen the window and press Play to
  carry on.
- Only the main DJ mod is followed for changes: the Pickles Playlist Editor's mod when it's set and installed,
  otherwise your song mod with the most songs. Other song mods are re-read along with it, or when you press
  Look for song mods again.
- Penumbra drops temporary settings when it reloads a mod, so editing a playlist mid-song can change what plays; the
  next song switch puts it right.
- A temporary setting you or another plugin had on a song mod is replaced by Cue-cumber's, and isn't restored when
  you press Stop or Cue-cumber unloads.
- After a zone change, logging out, or a song ending while the window is closed, the song stays selected until you press
  Stop (or use `/pickles stop`): that removes Cue-cumber's temporary settings, for songs, dances and VFX alike, and
  redraws you. Pressed while your character is loading, the settings go at once and the redraw follows when your
  character is there.
- The emotes run on your own character; people synced to you may see the On Play emote cut short by the redraw, and
  keep dancing after Stop when the On Stop emote is off or can't run (or at the end of the queue, which acts as Stop).
  The On Stop emote runs as soon as you press Stop, and the redraw follows about half a second later, so the dance's
  effects get the game's signal to stop first; the redraw may cut the emote short on your own screen. If the emote can't
  run right then, the dance ends on your screen and the emote is tried about a second after the redraw, unless you've
  moved or started another emote; an effect may then stay on for people synced to you.
  Emotes are skipped when they can't run (not
  unlocked, mounted, in combat, in a cutscene).
- The Expression shows on your own screen; people synced to you may lose it when they redraw you.
- If a game error turns emotes off, settings says so; reload the plugin to turn them back on.
- Dances & VFX changes never turn a song mod on or off, and a change to a song mod that is off is skipped (the queue
  line says so). A dance group without an Off option can't be turned off, only changed to another dance.
- Changes on a mod you untick in Settings stay in the queue but do nothing until you tick it again. Older Cue-cumber
  builds drop the changes when they save the settings.
- Two dances fighting over the same animation are only checked among the mods ticked under Dances & VFX: a dance mod
  you didn't tick can still win.
- A dance or VFX change replaces a temporary setting you or another plugin had on that mod, as song switches do, and
  it isn't restored when you press Stop or Cue-cumber unloads.
- Apply now does nothing when the playing song changes nothing; it says so.
- Checked in game: changing a dance or VFX option without a redraw doesn't change what plays, and typing the dance
  emote again loads the new dance and VFX with no redraw. Not yet checked in game: whether the quiet loop restart does
  the same, whether a chosen emote keeps the song, whether dances and VFX go back at Stop's redraw, and whether people
  synced to you see a change before they re-sync (see `docs/design/dance-vfx-swap.md`).
- Energy comes from the name only. Update Cue-cumber before the editor build that writes energy tags (`[E7]`):
  older Cue-cumber builds read the tag as part of the title, so queued and saved songs can go missing after the rename.
- Your own energy values are lost if an older Cue-cumber build (without energy) saves its settings.
- Tags in a song's name are read in any order and in either case (`[8a]`). A song whose tags an earlier build left in its
  title loses your own energy value once: set it again.

## Maintainer notes

- Build: `dotnet build PicklesPlayback/PicklesPlayback.csproj -c Release`. Tests:
  `dotnet test PicklesPlayback.Tests/PicklesPlayback.Tests.csproj -c Release` (quick suite: `--filter "Speed!=Slow"`).
  `PicklesPlayback.slnx` holds both projects.
- Version is `yyMM.<commit count>`, so builds in the same month only go up. Bump `Plugin.BuildNumber` for every build
  meant for the game.
- Releases are built and published by GitHub Actions and listed by
  [solona-m/plugins](https://github.com/solona-m/plugins) (see
  [ADR 0001](https://github.com/solona-m/PicklesPlayback/blob/main/docs/adr/0001-public-releases-and-main-listing.md)):
  0. Work on a topic branch and merge it into `test`; the Test workflow runs the quick suite on every push. Before a
     release, start from a clean tree (`git status --porcelain` prints nothing) and run the full test suite.
  1. Merge the release commit into `main`, then tag it there with the version the build will have:
     `git tag -a v<AssemblyVersion> -F notes.md`. The tag message is the changelog players see.
  2. Push the tag. The Release workflow runs the quick suite, builds, runs `tools/check-package.ps1` (clean tree, size,
     manifest name and version, changelog) and publishes `latest.zip` as the latest GitHub release. It then asks the
     plugins repository to sync, which needs the `PLUGINS_REPO_TOKEN` secret; without it the nightly sync lists the
     release.
  3. A `testing-<n>` tag (any branch) publishes a prerelease for players with testing builds on. Never reuse a tag:
     fix, commit and tag the next version.
- Text: every user-facing string goes through a holder in `PicklesPlayback/Localization/Strings.cs`
  (`PicklesLoc.Localize("Area.Key", "English")`, both arguments literals). Add the key there, run
  `--filter "FullyQualifiedName~LocalizationTests"`, paste the JSON block `CodeKeysMatchEnglishJson` prints into
  `Localization/en.json` with a translator note, and add the translation to the seven other `Localization/*.json` files.
  When the English meaning changes, change the key too, so stale translations show up as missing instead of wrong.
- The listing's icon is `PicklesPlayback/images/icon.png` on `main`, served at `https://dl.solona.info/cue-cumber/icon.png`
  (dev builds use `images/icon.png` next to the DLL).

## License

MIT. Penumbra IPC labels and signatures are copied from Penumbra.Api (MIT). The song name format and Camelot mapping
follow the Pickles Playlist Editor.

Headphone mode uses NVorbis and NAudio (both MIT); their licences ship in THIRD-PARTY-NOTICES.txt.

The song swap is based on Suterusu's experimental music code for PlayerSync, which builds on Penumbra's sound hook by
Ottermandias.

The bundled font (PicklesPlayback/TitleVfx/Fonts/Fredoka-SemiBold.ttf) is not covered by the MIT licence; it is under the SIL OFL 1.1 (Fredoka-OFL.txt).
Copyright 2016 The Fredoka Project Authors (https://github.com/hafontia/Fredoka-One). It is a static SemiBold instance
of Fredoka made by `tools/title-vfx/make_font.py`.
