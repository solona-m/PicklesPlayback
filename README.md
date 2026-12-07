# Pickles Playback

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

Pickles Playback is a private plugin, served from Solona's unlisted plugin repository rather than the main listing.

1. In game, type `/xlsettings` and open **Experimental**.
2. Under **Custom Plugin Repositories**, add the repo URL Solona gave you (`https://dl.solona.info/u/<key>/repo.json`),
   tick **Enabled**, and save.
3. Open `/xlplugins` and install Pickles Playback.

## Using it

Type `/pickles` to open the window.

- **Library** (left): every song in your song mods. Filter by name, artist, BPM range, playlist, or Camelot key (click
  keys on the wheel; "Include compatible keys" adds the neighbours). Double-click a song to queue it, or select several
  (Ctrl-click) and press Add selected. Add all shown queues everything the filters show.
- **Queue** (right): play any row, move rows up and down, remove them, or clear the queue. The playing song can't be
  removed; use Next or Stop. Save the queue under a name, then Load, Append or Delete saved queues. Load is only
  available while stopped, so a saved queue can't replace a set mid-song; Append works any time.
- **Now playing** (top): the song, its key and BPM, a progress bar, and Prev / Play / Next / Stop. Stop picks the
  playlist's Off option and redraws.
- **Settings**: the redraw delay (0 to 10 seconds) and which mods are your song mods. With one or two song mods
  installed they're picked for you.

Chat commands: `/pickles play`, `/pickles next`, `/pickles prev`, `/pickles stop`, `/pickles config`.

The plugin follows changes to your song mods: songs or playlists added in the editor show up a couple of seconds after
the files are saved. Songs Penumbra hasn't loaded yet are marked until you reload the mod in Penumbra.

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
- No `IconUrl`: a private repo's files aren't public, so installed copies show the default icon (dev builds use
  `images/icon.png`).

## License

MIT. Penumbra IPC labels and signatures are copied from Penumbra.Api (MIT). The song name format and Camelot mapping
follow the Pickles Playlist Editor.
