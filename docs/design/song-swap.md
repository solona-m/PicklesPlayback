# Song swap without a redraw (experimental)

## Goal

Every song switch has redrawn the DJ: Penumbra's new song file only plays once the game asks for it again, and a
redraw is how Cue-cumber made it ask. The redraw restarts the dance and hitches the character, and a DJ reported that
with the camera turned away from them, a redraw sometimes left the house music playing instead of the song.

With **Settings → Experimental → Switch songs without redrawing me** on (off by default), a switch that changes only the
song's sound replaces the redraw with a *swap*: the dance's own song sound is stopped, held for a few ticks, then
played again from the start, so the game resolves the sound through Penumbra again and gets the new file. The dance
keeps going.

While the hooks are in, a redraw that starts a song is also checked: if the dance's song sound isn't playing on the DJ's
own client a few seconds later, a Warning says so (see Silent song check). It only logs.

Credit: based on Suterusu's experimental music code for PlayerSync, which builds on Penumbra's sound hook by
Ottermandias. The implementation is Cue-cumber's own; the function signatures and field offsets come from those
sources (Penumbra's `ApricotListenerSoundPlayCaller` and `VolatileOffsets`).

## How it works

The DJ Pickles dances play the song through an AVFX sound emitter inside the dance's effect, which plays a
`sound/bpm*.scd` path (Cue-cumber's song slot is `sound/bpmloop.scd`). The game side, `Interop/GameSongEmitter.cs`,
hooks two game functions once the setting is first turned on:

- the emitter's **cue-play** function. Each call is filtered (a live cue, an instance with an owner, a `bpm*.scd`
  file name, then the caster is the local player) and recorded in `SongEmitterRegistry`. Recording writes nothing.
- the emitter's **destructor**, which drops the entry.

Both detours catch everything and always call the original. A fault turns the swap off for the session ("Unavailable");
songs then switch with a redraw.

A swap (`Playback/SongSwapper.cs`), in place of the redraw:

1. **File wait.** Penumbra is asked, each tick, what the song's game path resolves to for the character. Until it is
   the new file (the song's own file, built the way the seek store builds it, or the jump's cut), nothing is touched and
   the old song keeps playing. 2 s without a match → fall back to a redraw (no silence).
2. **Hold.** The live emitters' sound is stopped and cleared, and their `PlayTime` set to −1 so the game doesn't replay
   them. A hold is idempotent: a held emitter is left alone.
3. **Settle.** 3 ticks.
4. **Re-check** the file, then **resume**: `PlayTime = 0`. The game plays the cue again and resolves the new file.
5. **Confirm.** The emitter has a sound again within 2 s → the song has started; otherwise fall back to a redraw.

The song's start (Honorific title, Expression, elapsed time, song end) counts from the confirmed start, as it does from
a redraw.

## When it swaps

Only when all of these hold; otherwise the switch redraws exactly as before:

- the setting is on and the song title scroller is off (its per-song mod needs the redraw);
- the hooks are ready and a live local emitter plays one of the new song's game paths;
- a song is playing (not Play from Stop or from Interrupted, whose redraw the On Play emote is timed to);
- every option the switch wrote or replaced is sound-only (no dance, VFX or other file, no manipulation), and no mod
  was enabled (a cue's dance/VFX-only writes may instead be shown by running the dance emote again:
  `dance-vfx-swap.md`);
- nothing else changed Penumbra since the last confirmed redraw ("redraw owed"): a dance or VFX cue, Apply now, the
  scroller adding or removing its mod (except a dance/VFX-only cue shown by a run, `dance-vfx-swap.md`);
- the expected file can be located (a mod root, the song's `Files` entry, a source inside the mod folder).

A jump (progress bar) swaps the same way against its cut, or the song's own file under 1 s. Stop and the end of the
queue always redraw; Apply now redraws, unless Change dances and VFX without redrawing me runs the dance emote instead
(`dance-vfx-swap.md`).

Never while a cued dance's own music plays the song (dances-and-vfx.md): its sound isn't a `bpm*.scd`, so the hooks can't see it.
The silent song check rests then too.

## What the DJ sees

- During a switch swap (including the file wait) the now-playing line says **Switching songs** instead of a redraw
  countdown. During the Autoplay delay before it, the countdown stays.
- During a jump's swap the bar shows the jump point, not the old position.
- The change log records each swap: held (with its trigger), started, or fell back to a redraw (with why).

## Silent song check (diagnostic)

A DJ reported autoplay switching songs with the Penumbra change and the redraw both OK, the progress bar moving and sync
partners hearing the song, while their own client stayed silent with the zone music playing; a second redraw fixed it.
Cue-cumber can only see the DJ's own song sound through this feature's hooks, so the check runs only while they are in.

The check in `song-start-log.md` does the same for everyone, without hooks; this one stays for its finer view of the emitters.

- **Armed by** an accepted switch redraw to a song: Play (from Stop or Interrupted), Next, Prev, a row's Play, autoplay,
  a retry, and a swap that fell back to its redraw. Not by the silence redraw (Stop, queue end), Apply now's or a seek's
  redraw, a swap's start (no redraw; the swap confirms its own start) or a refused redraw.
- **Not armed** when the switch changes the emote (its sound only starts seconds later), or while a cued dance is on that
  hasn't played a song this session (`SongStartCheck.Proven`): it may have no song effect.
- **The gate is the hooks' status (Ready), not the swap's Allowed.** The hooks record whenever the setting is on, so the
  check also runs with the song title scroller on. The chosen-emote check after a dance emote run (`dance-vfx-swap.md`)
  gates on Allowed as well as Ready, because its advice is about the swap feature; this one is only about seeing the sound.
- **The verdict comes at the deadline only:** 3 s after the redraw, or 8 s after Play from Stop or Interrupted (the On
  Play emote starts the dance up to 5 s after the redraw; that includes a retry after a Play from Stop whose first song
  failed). First: was a new local emitter recorded for the song's game
  paths since just before the redraw? Then, only if so: does an emitter for those paths have a playing or loading clip?
- **The Warning,** one per redraw, at Dalamud's default level:
  - `[Pickles] Song sound check: "<song>" after its redraw: the dance's song sound never started on this client within 3 s (before the redraw the dance's song sound was live: yes|no). Trigger: <trigger>.`
  - `[Pickles] Song sound check: "<song>" after its redraw: the dance's song sound started but isn't playing on this client after 3 s (before the redraw the dance's song sound was live: yes|no). Trigger: <trigger>.`
- **"Live before the redraw":** "yes" means that just before the redraw a local `bpm*.scd` emitter for the song's game
  path had a playing or loading clip, or was one Cue-cumber held after a swap that fell back (read it next to that
  switch's "song swap … fell back to a redraw" line). "no" means none did: usually the DJ wasn't dancing, or the dance's
  sound had already stopped. So "no" points to "not dancing", "yes" to "the redraw lost the sound".
- **It never** redraws, retries or changes anything else.
- **Dropped,** with no line, by any switch attempt, a seek (including one that fails before its redraw: the cut fails or
  Penumbra refuses the seek mod), an accepted redraw (Apply now's, a seek's), Stop, idle, an interruption, or the hooks
  leaving Ready. A dance/VFX-only Apply now run keeps it: a run that re-creates the song's effect counts as the start.
- **Limits:** blind with the setting off. "Playing or loading" isn't "audible": a clip the game plays but mixes out
  (volume, a muted channel) or one stuck loading counts as playing. A new emitter that isn't playing next to an old one
  that survived for the same path reads as playing. A verdict exactly as an emitter is re-created could misread. The song
  start check restarts a silent dance's loop about 3 s and 5 s after the redraw, which can re-create the emitter: a Warning
  at the 3 s deadline may be about a song that came back a moment later, so read it next to the Song start line.

## Failures and fallbacks

| Case | What happens |
|---|---|
| The hooks' functions not found (a game update) | Unavailable; Settings says so; every switch redraws |
| The dance's sound isn't known (the setting turned on mid-dance, not dancing) | redraw; the sound is learnt when the dance's cue fires next |
| Penumbra doesn't resolve the new file within 2 s | redraw; the old song played until then |
| The file stops matching at the re-check | re-armed, then a redraw |
| The emitter destroyed during the hold | redraw |
| No sound 2 s after the resume | redraw (timed from the redraw) |
| A command during a hold | the swap stops with no write; the new command swaps or redraws on its own |
| A cancelled hold nobody finishes (a command that then failed) | re-armed and watched to its start, or a restart redraw |
| Stop during a hold | the silence redraw; the hold is forgotten, never re-armed |
| An interruption (Penumbra gone, the character gone) during a hold | re-armed, then Interrupted |
| A redraw Penumbra refuses | the hold is re-armed; the redraw stays owed |
| The setting turned off, or a hook fault, mid-swap | re-armed, then redrawn: the song restarts once |
| Unload during a hold | the sound re-arms and plays what the saved settings select, since Cue-cumber's temporary settings are removed in the same unload |
| A zone change or logout | the known emitters are dropped (no writes); the next switch redraws |
| A fallback redraw Penumbra accepts but defers | silent until it runs; the silent song check logs it |

## Dances and VFX

A dance's animation and its effects stay loaded while the dance runs, so changing the setting alone doesn't swap them;
only the song's sound is asked for again every time it plays. Checked in game: typing the dance emote again loads the
new dance and VFX with no redraw. Change dances and VFX without redrawing me builds on that: see `dance-vfx-swap.md`.
Without it, dance and VFX changes redraw.

## Others

People synced to the DJ only hear a swapped song once their sync plugin re-sends the DJ's files. Tested in game: with
today's PlayerSync they keep hearing the old song. PlayerSync re-sends on a redraw, on a mod turned on or off
(`ModSettingChange.EnableState`), on some other plugins' changes, and on a newly loaded transient path; a temporary
option change (`TemporarySetting`, or `TemporaryMod` for the jump's mod) is none of these, and `sound/bpmloop.scd` is
already a known transient path. The fix belongs in the sync plugin: re-send on `Setting`, `TemporarySetting` and
`TemporaryMod` changes in the player's collection. Listeners would then redraw the DJ as before, or swap with the demo
code's listener side. Turning the song's mod off and on in Cue-cumber's temporary settings would not help: Penumbra
reports that as `TemporarySetting` too, and permanent changes are off limits (DJ mod updates are the one exception, ADR 0002).

PlayerSync also re-sends about 5 s after a handled file type loads under a game path it hasn't recorded for the DJ yet,
which is how a dance or VFX run can reach listeners (`dance-vfx-swap.md`). A different file under a known path doesn't
trigger it.

A sound counts as live only while it plays or is still loading (as in the demo code): an emitter whose sound has finished
is skipped. A resume restarts only an emitter with no sound, never one already playing.

## Open questions (in-game checks)

1. Settings shows the Experimental section with no "unavailable" hint; `/xllog` has the Debug line saying the dance's
   song sound is known.
2. Next / Prev / a row's Play while a song plays: the new song starts with no redraw, "Switching songs" briefly, and
   the change log shows "waiting" then "started".
3. Autoplay: the old song plays through the delay and the new one starts at its end; the bar and the next song end
   line up with the audio.
4. A jump: the bar shows the jump point at once, the song carries on from there with no redraw; under 1 s restarts it.
5. The camera pointed away from the DJ during several switches: the song always starts.
6. A dance-changing cue, Play from Stop, Stop, Apply now, and the title scroller on (and unticked mid-song, then Next):
   each still redraws. With Change dances and VFX without redrawing me on, a dance/VFX-only cue and Apply now run the
   dance emote instead (`dance-vfx-swap.md`).
7. The Honorific title changes and the Expression runs at a swapped start.
8. The setting off mid-song, unloading mid-song, a zone change: no lasting silence, no crash.
9. A dance loop restart during the Autoplay delay doesn't start the new song early.
10. Another DJ nearby with the same mod: their song is unaffected.
11. A synced viewer still hears the new song.
12. Penumbra's own sound resolution still works with both hooks on the same function.
13. The dance keeps its phase while the song restarts: is that acceptable for bpm-synced dances?
14. Someone else redrawing the DJ, then Next: a swap or a clean redraw, never silence.
15. Does a held emitter's sound arrive late after a cancel during the wait for it (Next right as a swapped song starts)?
16. The silent song check: redraws while dancing (each trigger, and Play from Stop with the On Play emote) never log its
    Warning; with the camera turned away and the song silent after a redraw, it does.
