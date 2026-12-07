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

## Install (testing builds)

Testing builds are on this repo's Releases page as `testing-<n>`. Until the plugin is listed in the custom
plugin repository, load it as a dev plugin: unzip `latest.zip` into a folder and add that folder under
Dalamud Settings → Experimental → Dev Plugin Locations.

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

## Maintainer notes

- Build: `dotnet build PicklesPlayback/PicklesPlayback.csproj -c Release`. Tests:
  `dotnet test PicklesPlayback.Tests/PicklesPlayback.Tests.csproj -c Release` (quick suite: `--filter "Speed!=Slow"`).
  `PicklesPlayback.slnx` holds both projects.
- Version is `yyMM.<commit count>`, so builds in the same month only go up. Bump `Plugin.BuildNumber` for every build
  meant for the game.
- Releases: push `testing-<n>` for a prerelease (never "Latest"), or an annotated `v<version>` tag on `main` for a
  stable release. The stable tag must equal `v` plus the built version, and its message is the changelog.
- Release workflows notify the plugins repo when `PLUGINS_REPO_TOKEN` is set; without it the nightly sync lists the
  release.
- `tools/check-package.ps1` guards each release zip: size, manifest name and version, and the changelog.
- Listing in the custom plugin repository needs a PicklesPlayback entry there (not done yet).

## License

MIT. Penumbra IPC labels and signatures are copied from Penumbra.Api (MIT). The song name format and Camelot mapping
follow the Pickles Playlist Editor.
