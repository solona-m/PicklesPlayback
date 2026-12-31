# Song start log

Some DJs report that a song is silent on their own PC, sometimes with the dance's VFX missing too, while the people synced to
them get both and the progress bar moves. It comes at random when the next song autoplays, and it hasn't been reproduced. Every
song start therefore leaves one line in Dalamud's log at its default level, and a silent one asks the DJ for that log.

## How it sees the sound

No hook, and no game call to see it. The game keeps every sound in one table of 256 (`SoundManager.SoundDataPool`, 0xD0 bytes each).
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

After the accepted redraw of a song start (`SongStartCheck`, ten reads a second, and every frame until the redraw and the new body are seen, for up to a second):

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
    Penumbra writes 310 ms. Redraw 0.21 s, body visible at 0.34 s; loop restarted at +1.0 s. Dance: emote 101 looping before, emote
    101 looping now, base animation 1101 (the emote's loop: yes, timeline: yes), body visible. File: "song.scd" for sound/bpmloop.scd (the song's own: yes). View: in
    view, camera 6.0, 12 players nearby. Music: on 60, master 100, own character 80. Headphone mode: no. Game in front: yes.

(One line in the log.) `?` is a value the game didn't give. No names of people and no folders.

- **Body visible at** is when the new body was first seen visible after the redraw. It is left out when the redraw itself wasn't seen (`Redraw ? s`).
- **Base animation** is only the id the game was last given. **Timeline: yes** says a timeline was handed over for it, not that it still
  runs or started its effect. **No** means there is none: the game sets the id first, and creating the timeline can fail.

A dance whose own music plays the song (dances-and-vfx.md) is judged like any other: the sound's file is the song's.

## The loop restart

The dance starts its VFX, and the VFX start the song. A redraw can leave the dance running on the DJ's client without them. So when a
dance that has played a song stays silent for 2.5 s and nothing explains it, `SongStartCheck` restarts the emote's loop on this client
(`PlayEmote.RestartSilentLoop`, the game's `PlayTimeline`), and once more 2.5 s later. **UNVERIFIED in game on a silent start.**

- **Why 2.5 s:** twice the slowest normal start in the log below (1.2 s after the body was back). Why twice: a slow body is likelier to be
  ready for the second. Not in the last 2.5 s before the verdict, so the verdict still says whether it helped.
- **The wait starts again** while anything explains the silence at that moment, a song's sound is in the table in any state (a sound that
  loads or fails is another fault; the intro's idle one doesn't count), the dance isn't in its loop, or an emote is to run or just ran.
- **A dance is known** (by its emote and the newest cued dance's mod) once it played a song, or when a song sounded just before a redraw that didn't change the dance the last song
  start showed.
- **Any looping emote,** also one the DJ started. Cue-cumber doesn't take it over: Stop leaves it alone. It ignores the setting for
  restarting the loop after a dance change, which is about showing the new dance.
- **The progress bar stays** with the audience, whose clients started on time. The DJ hears the song 3-6 s late and loses that much of its end.
- **Listeners** aren't sent anything. But if the restart loads a file under a game path PlayerSync hasn't recorded yet, it sends the DJ's files
  again about 5 s later and listeners redraw the DJ, as after a normal start that loads one.

The line then says, after the emote:

    silent, so loop restarted at +2.8 s (body hidden, timeline no, then no), loop restarted at +5.3 s (body visible, timeline no,
    then yes): song sound 0.4 s later.

"Timeline" is just before and just after. The delay counts from the last restart that wasn't refused. A Warning without a restart says what
held it back. Count "not judged" lines with restarts too: a moment's mute or tab-out doesn't stop the restart, but does stop the verdict.

| In the line | Means |
|---|---|
| `song sound 0.1-1 s later`, again and again | The restart works |
| `timeline no, then yes`, and the sound | The redraw left the dance without a timeline, and the restart fixed that |
| `timeline no, then no` | The game couldn't create it. With the body hidden, it may have been too early |
| `timeline yes, then yes`, still silent | A timeline was created and no song sound followed: it ended, or never started its effect. Look for another cause |
| `refused` | The reason says what to change |

Before relying on it, check on a healthy, playing dance that a restart brings the effects: song title scroller off, both "without redrawing me"
settings on with the quiet loop restart, Play from Stop, then change only a VFX option of the playing song and press Apply now, ten times.
"Restarted with the dance" in the log and the new effect mean it works; a try that redrew doesn't count.

## Reading a silent line

**A DJ's log of 2026-12-25 (build 27)** is the first with silent starts: 4 confirmed and 1 stopped at 4.8 s, of 24.

| At the redraw | Heard | Not heard |
|---|---|---|
| Already dancing, redraw 0.1 s | 13 (after 0.5-1.3 s) | 0 |
| Already dancing, redraw 0.2-0.3 s | 1 (1.4 s) | 5 |
| Dance begun after the redraw (4 of 5 were 0.2 s) | 5 | 0 |

None of the silent ones had a dance change or a loop restart, and two had only 13 ms of writes, so the three ideas below don't explain them.
**The idea now, not proven:** when the body takes longer to load, the loop starts before it is ready, and its VFX never appear. The
audience's clients load the DJ on their own.

The older ideas, from before that log:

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
on`). They replayed the loop that already ran, as the restart above does, and the new sound came within 0.1 s. At least 3: one in the same slot
looks unbroken. Whether the old one ended first isn't known: a stopped sound keeps its id for a moment. Here the new one always played. A start where
it doesn't would be the first idea caught in the act.

## Limits

- Dalamud stops writing `dalamud.log` at 100 MB until the game restarts: the lines, and the log the DJ saves, are then empty.
- "Known" can miss a dance and, very rarely, take one that plays no song for a known one: a dance shown without a song start's redraw
  (Apply now, a loop restart in place of a redraw) isn't tracked. The cost is two jumps in the dance and a false Warning.
- The dance file and its VFX can't be read safely, so the line doesn't name them.
- Apart from the loop restart it changes nothing: no redraw, no Penumbra write, no emote sent.
- Playing isn't audible: a sound mixed out by something else counts as playing.
- Missing VFX aren't looked for; the song is started by them, so both usually go together.
- A failure in the check turns it off until the plugin reloads and logs one line. Playback goes on.
