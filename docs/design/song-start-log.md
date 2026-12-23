# Song start log

Some DJs report that a song is silent on their own PC, sometimes with the dance's VFX missing too, while the people synced to
them get both and the progress bar moves. It comes at random when the next song autoplays, and it hasn't been reproduced. Every
song start therefore leaves one line in Dalamud's log at its default level, and a silent one asks the DJ for that log.

## How it sees the sound

No hook and no game call. The game keeps every sound in one table of 256 (`SoundManager.SoundDataPool`, 0xD0 bytes each).
`SoundPool` copies the table with Dalamud's fault-safe read and looks only at the copy: the entries that are active and marked
as the local player's, with their file name. The sound thread may free an entry meanwhile; the read then fails, which is
"unreadable", or gives something that isn't a `.scd` name, which is left out.

- **Playing is `SoundId != 0`.** A missing file's sound stays in the table with 0. Checked in game on 2026-12-22 against the
  song swap's hooks. The driver index is always -1 and says nothing.
- A sound from before the redraw keeps its id for about 0.3 s after it stopped. Sounds seen just before the redraw are
  ignored until they leave the table.
- The name is the mod's own file when Penumbra replaced it, else the game path.
- `sound/bpmstart.scd` belongs to the dance's intro. It never shows that the dance asks for another song file.

## When a line comes

After the accepted redraw of a song start (`SongStartCheck`, ten reads a second):

- **Plays:** heard for 1 s, and any On Play emote or loop restart of this start is over for 1 s. Information.
- **Ended early:** another switch, a jump, Apply now, Stop or an interruption came first. Information, with the time and cause.
- **10 s without it:** not judged (Information with the reason) or `NO SONG SOUND` (Warning). Before a Warning, one more read
  on the next frame decides.

Not judged: sounds unreadable; group pose or a cutscene; music or master off, or the game in the background with its sound
off, at any moment; still loading; another song file plays; the old song still sounds; not dancing, or for under 5 s; or this
dance hasn't played a song yet this session. That last one is the emote together with the mod whose cued dance is on (or the DJ's
own setup), because many dances play no song at all. It is skipped when the dance asks for another `bpm*.scd` than the song has.

The Warning also shows a chat line, to the DJ only, at most once an hour (the log it asks for covers an hour).

## What a line says

    [Pickles] Song start: "<song>": the song's sound plays (0.8 s on). Switch: song ended (autoplay), delay 2.0 s, dance changed,
    Penumbra writes 310 ms. Redraw 0.2 s; loop restarted at +1.0 s. Dance: emote 101 looping before, emote 101 looping now, base
    animation 1101 (the emote's loop: yes), body visible. File: "song.scd" for sound/bpmloop.scd (the song's own: yes). View: in
    view, camera 6.0, 12 players nearby. Music: on 60, master 100. Headphone mode: no. Game in front: yes.

(One line in the log.) `?` is a value the game didn't give. No names of people and no folders.

## Limits

- It never redraws, retries or changes anything.
- Playing isn't audible: a sound mixed out by something else counts as playing.
- Missing VFX aren't looked for; the song is started by them, so both usually go together.
- A failure in the check turns it off until the plugin reloads and logs one line. Playback goes on.
