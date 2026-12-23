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

After the accepted redraw of a song start (`SongStartCheck`, ten reads a second, and every frame until the redraw is seen, for up to a second):

- **Plays:** heard for 1 s, and any On Play emote or loop restart of this start is over for 1 s. Information.
- **Ended early:** another switch, a jump, Apply now, Stop or an interruption came first. Information, with the time and cause.
- **10 s without it:** not judged (Information with the reason) or `NO SONG SOUND` (Warning). Before a Warning, one more read
  on the next frame decides.

Not judged: sounds unreadable; group pose or a cutscene; music, master or own character volume off, or the game in the background with its sound
off, at any moment; still loading; another song file plays; the old song still sounds; not dancing, or for under 5 s; or this
dance hasn't played a song yet this session. That last one is the emote together with the mod whose cued dance is on (or the DJ's
own setup), because many dances play no song at all. It is skipped when the dance asks for another `bpm*.scd` than the song has.

The Warning also shows a chat line, to the DJ only, at most once an hour (the log it asks for covers an hour).

Why 10 s: this one speaks to a DJ in the middle of a set. It allows for slow PCs, and for an On Play emote that starts 5 s late plus
5 s of dancing. Time the game hung for over a second isn't counted. The hooks' check (`song-swap.md`) only logs, so it decides after 3 s or 8 s.

## What a line says

    [Pickles] Song start: "<song>": the song's sound plays (0.8 s on). Switch: song ended (autoplay), delay 2.0 s, dance changed,
    Penumbra writes 310 ms. Redraw 0.2 s; loop restarted at +1.0 s. Dance: emote 101 looping before, emote 101 looping now, base
    animation 1101 (the emote's loop: yes), body visible. File: "song.scd" for sound/bpmloop.scd (the song's own: yes). View: in
    view, camera 6.0, 12 players nearby. Music: on 60, master 100, own character 80. Headphone mode: no. Game in front: yes.

(One line in the log.) `?` is a value the game didn't give. No names of people and no folders.

## Reading a silent line

Three ideas, none proven and none leading:

| Idea | For and against | What the line shows |
|---|---|---|
| The loop restart after a dance change replaces the animation that just started the VFX and the song | Only the DJ's client does it, so the audience is unaffected. But 40 of 40 starts were heard here, with restarts from 0.05 to 1.0 s after the redraw | The sound seen before the restart and gone after it |
| The restart was refused or never tried, and the redraw alone doesn't start the new dance | Several ways out exist. It doesn't explain why the audience is fine | `refused` or `not attempted`, with the reason |
| The freeze at the change makes the redraw load a dance that isn't there yet | Local to the DJ, and one report's suspected start had the longest freeze | Never a song sound, on starts with long writes |

"Restarted, and never a song sound" fits the first and the third. The reports so far: 0 s autoplay delay, a dance change on most songs,
several times a set, VFX missing as well.

Tried here without a silent start (2026-12-22): 117 song starts without a dance change, then 40 autoplay switches with a new dance
each and 0 s delay, the camera toward and away.

The lines' first run in game: on 3 of 6 dance changes the restart started the song's sound again, as a new sound (`seen: 0.7-1.1 s, 1.1 s
on`). Whether the old one ended first isn't known: a stopped sound keeps its id for a moment. Here the new one always played. A start where
it doesn't would be the first idea caught in the act.

## Limits

- Dalamud stops writing `dalamud.log` at 100 MB until the game restarts: the lines, and the log the DJ saves, are then empty.
- The dance file and its VFX can't be read safely, so the line doesn't name them.
- It never redraws, retries or changes anything.
- Playing isn't audible: a sound mixed out by something else counts as playing.
- Missing VFX aren't looked for; the song is started by them, so both usually go together.
- A failure in the check turns it off until the plugin reloads and logs one line. Playback goes on.
