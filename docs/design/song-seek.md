# Design: song seek

Status: built on branch solona-m/seek. The in-game checks under Open questions are still to do.

## Goal

Click or drag the full window's progress bar to jump in the playing song. Penumbra can only restart a song (a redraw
plays the mapped file from its start), so a jump plays a **cut copy of the rest of the song** instead.

## How a jump works

1. **The bar** (`Shiny.SeekBar`): an invisible button over the bar plus the line spacing above and below it. The
   playing entry and its length are captured when the press starts. While held, the bar and the elapsed time preview
   the point; on release `PlaybackCommand.Seek(entryId, position)` is posted. The mini player's bar stays display-only.
   The bar is live only while a song is playing, its length is known and the transport is enabled.
2. **The engine** (`PlaybackEngine.ApplySeek`) ignores a seek unless that entry is still the one playing. It clamps the
   point to [0, length − 1 s], and re-resolves the entry's song from the library (the queue is never re-keyed). It then:
   - **under 1 s**: removes any seek and redraws, so the song's own file plays from the start;
   - **otherwise**: `ISeekFiles.Cut(song, point)` writes the cut, `IPenumbraControl.SetSeekRedirect` points the song's
     game paths at it, and the redraw is asked for **on the next frame** (never on the frame of the Penumbra write).
     The song is timed from the cut's real start: `startedAt = redraw time − start`.
3. **The cut** (`ScdCutter`): no re-encoding. It keeps the SCD's Vorbis header pages, then the audio pages from the
   last fresh (not continued) page that starts at or before the point. It renumbers the pages, rebases the granules,
   recomputes the CRCs, rebuilds the layout-A seek table and fixes the loop points and sizes. That page start is up to
   one page (about half a second at most) before the point. Only unencrypted Ogg Vorbis SCDs with one entry, in the
   two layouts found in every installed song (2063 layout A, 360 layout B), are cut; anything else is refused.
4. **The files** (`SeekFileStore`): written as `seek-<guid>.scd` under the plugin's config folder, never in the mod.
   Sources are resolved inside the mod folder only (rooted paths, `:` and leading `\` are refused). They are read
   with sharing, capped at 64 MB, and log lines carry no paths. A file is deleted once nothing can point at it:
   `KeepOnly(current)` after the redraw that moves the game off it, at once when no redraw follows, and `DeleteAll` at
   unload. Files still held are retried, and leftovers are swept at the next start.
5. **Penumbra**: one temporary mod, tag `Cue-cumber seek`, priority `int.MaxValue`, in the character's collection.
   `AddTemporaryMod.V5` / `RemoveTemporaryMod.V5`. A jump does Remove then Add, because whether a second Add replaces
   the first isn't documented. Removal matches the tag and priority. The collections written are tracked, so a removal
   needs no character. A collection change removes the mod from the previous collection, and unload removes it
   everywhere.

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

## Failures

- The cut fails (unsupported file, unreadable, past the end of the audio): a message, and nothing changes.
- Remove refused: the earlier jump stays, and the new cut is discarded.
- Add refused after a successful remove: the earlier jump is gone, so the next redraw plays from the start. The
  message says so, and the seek state is cleared.
- Every outcome is in the Penumbra change log, with trigger "progress bar seek".

## Decisions

- Mini bar display-only; synchronous cut (the cap keeps it short); commit on release, with a live preview; no cooldown.
- No detection of the user editing the song's setting while a jump is on (documented in the README).
- One redraw serves a pending Apply now and a seek together, and is timed from the seek.

## Open questions (in game, UNVERIFIED)

- The cut plays from the jump point after the redraw, for layout A and layout B songs.
- The game loads the redirected path from the plugin config folder without a hitch, and the file can be deleted after
  the next redraw.
- The expression runs again after a jump's redraw.
