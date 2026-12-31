# Design: song seek

Status: built on branch solona-m/seek. The in-game checks under Open questions are still to do.

## Goal

Click or drag the full window's progress bar to jump in the playing song. Penumbra can only restart a song (a redraw
plays the mapped file from its start), so a jump plays a **cut copy of the rest of the song** instead.

With Settings → Experimental → Switch songs without redrawing me on, a jump swaps the song instead of redrawing
(docs/design/song-swap.md): the cut (or, under 1 s, the song's own file) is checked against Penumbra, the dance's
song sound is held and played again, and the bar shows the jump point while it settles. Anything the swap can't do
falls back to the redraw below.

## How a jump works

1. **The bar** (`Shiny.SeekBar`): an invisible button over the bar plus the line spacing above and below it. The
   playing entry and its length are captured when the press starts. While held, the bar and the elapsed time preview
   the point; on release `PlaybackCommand.Seek(entryId, position)` is posted. The mini player's bar stays display-only.
   The bar is live only while a song is playing, its length is known and the transport is enabled.
2. **The engine** (`PlaybackEngine.ApplySeek`) ignores a seek unless that entry is still the one playing. It clamps the
   point to [0, length − 1 s] (the name's length; the cut then clamps to the audio's real one), and re-resolves the entry's song from the library (the queue is never re-keyed). It then:
   - **under 1 s**: removes any seek and redraws, so the song's own file plays from the start;
   - **otherwise**: `ISeekFiles` writes the cut on a worker thread, and the engine takes it on the first frame it's done.
     The latest jump wins, and a song that ended or changed since cancels the cut. Then `IPenumbraControl.SetSeekRedirect` points the song's
     game paths at it, and the redraw is asked for **on the next frame** (never on the frame of the Penumbra write).
     The song is timed from the cut's real start: `startedAt = redraw time − start`.
3. **The cut** (`ScdCutter`): no re-encoding. It keeps the SCD's Vorbis header pages, then the audio pages from the
   last fresh (not continued) page that starts at or before the point. It renumbers the pages, rebases the granules,
   recomputes the CRCs, rebuilds the layout-A seek table and fixes the loop points and sizes. That page start is up to
   one Ogg page before the point: across the installed songs a page is about a second at the median, over 2 s in 632
   files and up to 10.8 s in one (QA corpus run). The song is timed from the page's real start, so the bar shows where
   it landed. Only unencrypted Ogg Vorbis SCDs with one entry, in the
   two layouts found in every installed song (see "The SCD files" below), are cut; anything else is refused.
4. **The files** (`SeekFileStore`): written as `seek-<guid>.scd` in a `Cue-cumber seek` folder directly in Penumbra's
   mod folder (`<root>\Cue-cumber seek\`), never in the song mod. Why there: sync plugins only share files under
   Penumbra's mod folder. Upstream Mare Synchronos' `FileCacheManager.CreateFileEntry` only accepts files whose path
   contains Penumbra's mod directory (MareSempiterne's source isn't public, so this is assumed to carry over). Earlier
   builds wrote the cut to the plugin's config folder, so synced players got no file for the song's path and heard
   vanilla music. The folder has no `meta.json`, so Penumbra skips it (one "no meta file" log line per Penumbra rescan
   while it exists) and it isn't a mod; it is removed once empty. The path is built from the root in Penumbra's own
   string form. A cut is written as `seek-<guid>.part` and then renamed, so a file watcher never hashes half a file.
   The cut folder (only it, never the root, which may itself be a junction) is refused when it is a junction or
   symlink or holds a `meta.json` (a real mod by that name): the jump fails, and no sweep or cleanup touches it.
   Leftover `seek-*.scd` / `seek-*.part` files are swept once per root: when the controller first learns the root, and
   by a cut before it writes (the store's constructor makes no IPC call). This session's own cuts are recognised by
   file name, so another spelling of the root can't sweep the live cut. The old config `seek` folder is swept once at
   load and never written.
   Sources are resolved inside the mod folder only (rooted paths, `:` and leading `\` are refused, and so is a source
   reached through a junction or symlink inside the mod folder). They are read
   with sharing, capped at 64 MB, and log lines carry no paths. A file is deleted once nothing can point at it:
   `KeepOnly(current)` after the redraw that moves the game off it, at once when no redraw follows, and `DeleteAll` at
   unload. Files still held are retried, and leftovers are swept at the next start (see above).
5. **Penumbra**: one temporary mod, tag `Cue-cumber seek`, priority `int.MaxValue`, in the character's collection.
   `AddTemporaryMod.V5` / `RemoveTemporaryMod.V5`. A jump does Remove then Add, because whether a second Add replaces
   the first isn't documented. Removal matches the tag and priority. The collections written are tracked, so a removal
   needs no character. A collection change removes the mod from the previous collection, and unload removes it
   everywhere.

While a cued dance's own music plays the song (dances-and-vfx.md, "A dance's own music"), the seek mod maps that sound to the
cut too. Apply now during a jump sets the seek mod again when that sound changed.

## The SCD files (surveyed over all 2426 song SCDs in the DJ mod)

- **Header:** "SEDBSSCF"; u32 file size at 0x10; u16 entry count at 0x34; u32 offset of the audio offset table at
  0x3c. The audio entry is a 0x20-byte header {stream size, channels, rate, codec (6 = Ogg Vorbis), loop start, loop
  end (byte offsets into the Ogg stream), extradata size, aux}, then the extradata, then a plain Ogg stream to the end
  of the file, padded to 16 bytes. Extradata byte 0 is 0 in every file (versions 2 and 3 are XOR-encrypted, and are
  refused).
- **Layout A (2066 files):** a 0x20 miniheader (bytes 0-0x0b zero, f32 at 0x0c, u32 seek-table size at 0x10, 0 at
  0x14, 0x18-0x1f zero), then a u32 seek table [0, audio page offsets]. Stream size = Ogg length. The 0x0c value is
  the first audio page's duration in 2063 files and 0.1f in 3 (their tables list every page). Detection ignores
  0x0c. The table is rebuilt as [0, every kept audio page] (the form 403 real files use), and 0x0c is rewritten to the
  first kept page's duration only when it matched the original first page's duration within 1e-3 s; otherwise it is
  kept.
- **Layout B (360 files):** always 880 bytes: u32 0x78 at 0x08, then the three Vorbis header packets in 288-byte
  slots at 0x10, 0x130 and 0x250. Copied unchanged. Stream size = Ogg length - 16; loop start 0, loop end = Ogg length.
- **Stream size rule:** new stream size = new Ogg length + the original (stream size - Ogg length).
- **Loops:** 459 songs have loop fields set, and loop start is 0 in all of them. A loop is rebased by the bytes cut;
  a loop start before the cut becomes 0, and a loop end before the cut clears the loop.
- **Header pages:** the pages up to the one where the third packet completes, kept unchanged.

## What "temporary only" means here

Nothing Cue-cumber does for a seek is saved: the song mod's own files and settings are never touched, the redirect
is a Penumbra temporary mod (gone when Penumbra restarts, and removed by Cue-cumber at every cleanup above), and the
cut files live in a `Cue-cumber seek` folder in Penumbra's mod folder that is not a mod and goes once empty. This
relies on Penumbra never adopting a folder in its root that has no `meta.json` (it skips them with
`MetaMissingException`). No permanent `TrySetMod`/`TrySetModSetting` call is made.

## When the seek mod goes

| Event | Seek mod | Files |
|---|---|---|
| Next song (switch, autoplay, retry) | removed with the switch | after its redraw |
| Stop, the queue running out, every song failing | removed with the silence | after its redraw; at once if the silence is refused |
| Interruption (zone change, Penumbra gone) | removed through the tracked collections, if Penumbra is there | at once |
| Stop while idle (after a song ended with the window closed) | removed | at once, no redraw |
| A jump under 1 s | removed | after the restart's redraw |
| Unload | removed with the temporary settings | `DeleteAll` |

A refused removal leaves the mod tracked, keeps its files and shows a warning. The next cleanup tries again.

Accepted: when the character's collection changes mid-song, `PenumbraIpc` removes the seek mod from the old
collection, but the engine still counts the jump as on until the next cleanup. An Apply now in that window is timed
from the cut's start while the song's own file plays. It is rare, and the next cleanup is harmless (Penumbra answers
NothingChanged). Likewise, if a jump is refused (plain AddFailed) in the new collection while a redraw is pending,
the old collection's cut is deleted after that redraw although its mod is only removed at the next cleanup; that
needs a collection change, an earlier jump, a pending redraw and a refused add together, and only matters to
something still using the old collection.

## Failures

- The cut fails (unsupported file, unreadable): a message, and nothing changes.
- The point is past the audio's real end (the name overstates it): the cut starts 1 s before that end.
- Remove refused: the earlier jump stays, and the new cut is discarded.
- Add refused after a successful remove: the earlier jump is gone, so the next redraw plays from the start. The
  message says so, and the seek state is cleared.
- Every outcome is in the Penumbra change log, with trigger "progress bar seek".

## Decisions

- Mini bar display-only; the cut runs on one worker, away from the game thread; commit on release, with a live preview; no cooldown.
- No detection of the user editing the song's setting while a jump is on (documented in the README).
- One redraw serves a pending Apply now and a seek together, and is timed from the seek. Any redraw of the playing
  song is timed from where the mapped file starts: the cut's start while a jump is on, else 0. Also 0 when a
  cued dance's own music plays the song and Penumbra refused to give it the cut: that sound starts at the song's start.
- The seek mod is also removed when an idle Play or Stop ends without a switch (Play and Stop in one frame, every
  song failing), so no path leaves it on until unload.
- `Shiny.SeekBar` returns the captured entry and position, `(Guid EntryId, TimeSpan Position)?`, rather than a
  fraction: the caller then needs no state of its own to post the command.

## Open questions (in game, UNVERIFIED)

1. The game plays the cut from its start after the redraw.
2. A temporary mod at priority `int.MaxValue` outranks the selected song option.
3. A second seek (new file name) isn't served from a cache.
4. Both layouts play, there's no crackle at the cut, and looping songs still loop.
5. A song switch after a seek plays the new song.
6. What other players hear after a seek redraw. Upstream Mare Synchronos' `FileCacheManager.CreateFileEntry` only
   accepts files whose path contains Penumbra's mod directory; MareSempiterne's source isn't public, so this is assumed
   to carry over. Cuts are therefore written to `<Penumbra mod root>\Cue-cumber seek\`.
   - (a) Cheap check, by the jumper alone: after a jump, MareSempiterne's character data analysis or its log shows the
     cut being hashed and uploaded. The cut appears through a `.part` → `.scd` rename, not as a file created in place,
     so this also confirms that Mare's file watcher and scanner pick up a renamed file.
   - (b) A synced listener hears the jump after their download.
   - (c) What Mare does when a superseded cut is deleted mid-hash or mid-upload (just that file or the whole push).
7. Whether the bar's click area (the bar plus the line gaps) is easy to hit, and the title and time row tooltips
   still show.
8. Deleting the old cut right after the next redraw doesn't race the game's resource reload (a refused delete is
   retried, so the risk is low).

## Known issues (deferred from QA)

- #54: a jump lands up to one Ogg page early (several seconds in a few songs).
- #57: a looping song would loop from the jump point.
