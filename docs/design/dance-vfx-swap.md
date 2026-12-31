# Dances and VFX without a redraw (experimental)

**Status:** built, off by default, not yet checked in game.

Extends the song swap (`song-swap.md`). When a song's dances & VFX, or Apply now, change only dance and VFX options,
Cue-cumber runs the dance emote again instead of redrawing the DJ.

## Why it works

In-game baseline (build 15 with the song swap):

- Changing a DJ Pickles dance or VFX option in Penumbra, without a redraw, doesn't change what plays. The game keeps the
  dance's animation and timeline loaded.
- Typing the dance emote again afterwards loads the new dance **and** the new VFX, with no redraw.

So a run of the dance emote is what makes the game ask for the files again.

## The setting

Settings → Experimental → **Change dances and VFX without redrawing me**, nested under Switch songs without redrawing
me and greyed out while that is off. It is off by default (`ExperimentalCueSwap`), and it only takes effect while the
song swap is on and the title scroller is off (the song swap's own gate).

Two modes (`CueSwapMode`):

- **Restart the dance loop quietly** (default, `RestartLoop`): the running emote's loop animation again, on this client
  only (`TimelineSequencer.PlayTimeline`). No start part and nothing sent to the server.
- **Play a chosen emote** (`ChosenEmote`): the emote picked under it (`CueSwapEmoteId`, 0 = none) through the game
  (`ExecuteEmote`, as typing it), so others see it. This is the user's choice: "do the emote again, but not the emote
  that has a start". The DJ picks a looping dance emote their DJ mod replaces, with its song effect, and one with no
  start part. Picking the On Play emote itself is allowed; its start part plays.

The picker lists only looping emotes when the game data says which ones loop (`EmoteMode` set on the Emote sheet row;
dances and sitting have one, bow and wave don't). When no row has a mode, it lists every non-expression emote and
refuses nothing for looping.

The default is quiet because it works with no further pick. If the in-game check shows that a quiet restart doesn't
change the dance or VFX, the default becomes the chosen emote (it redraws until an emote is picked, so that is safe).

## What counts as dance and VFX only

`CueResult.Refreshable`: at least one write, every write accepted, no mod turned on or off, and every option added to
or removed from a changed group is one whose files are only `.pap`, `.tmb`, `.avfx` or `.atex` (or none), with no
manipulations (`OptionInfo.DanceVfxOnly`). `.atch` doesn't count: attach data loads with the character
(`FileKinds.Attach`, set together with `Vfx` so role guesses don't change). In a Layout mod an option's kinds include
what the hidden routes it selects bring, and `OptionInfo.GatedKinds` adds what any condition naming it can switch on or
off; a condition Cue-cumber can't read gates the options it names (or, naming none, the whole mod) as other files
(dances-and-vfx.md, "Layout mods").

Not while a cued dance's own music plays the song, nor when that map changes: running the emote again would start the song again.

## When it runs

Only while the DJ is still doing the emote Cue-cumber started or last ran (`PlayEmote.playedId` and `IsDoing`), with no
On Play run pending and emotes not off. A cued dance with an emote of its own redraws when it starts and ends, and a chosen
emote isn't run over it (the quiet loop restart is). A dance the DJ typed themselves still redraws, because Stop must not hand over
an emote Cue-cumber didn't start.

- **A switch:** the song swaps first (the existing `SongSwapper`), then the run happens on the swap's confirmed start.
  Run first, and the run could re-create the song's effect, so the hold finds no emitter and falls back.
- **Apply now:** the run happens in the same frame as the write, where its redraw would have been. Penumbra applies a
  temporary setting at once when it's written on the framework thread, unless a full recalculation of the collection is
  running (then the change waits in its queue). The song carries on.

## Fallbacks

| Case | What happens |
| --- | --- |
| Setting off, song swap off or Unavailable, hooks not ready, title scroller on | Redraw as today |
| The cue changes more than dance/VFX options | Redraw as today |
| Not in Cue-cumber's emote, its run still pending, no character, emotes off | The whole switch redraws at its turn (no swap first) |
| Quiet mode: the emote has no loop animation | The whole switch redraws at its turn |
| Chosen mode: none chosen, not in the list, an expression, doesn't loop, not unlocked, can't play now | The whole switch redraws at its turn |
| The song can't swap | The whole switch redraws |
| The game refuses the run (Apply now) | Its redraw, the same tick |
| The game refuses the run (a switch, after the song swapped) | A cue redraw on the next frame, timed from it |
| A command, Stop or an interruption before the run | Owed: the next switch redraws (Stop's own redraw covers it) |
| A seek's redraw while Apply now's run is due | That redraw shows the dance and VFX (no run) |

Redraws keep the existing loop restart after them (`CueRerunEmote`), which stays independent of this setting.

## The song restart watch

A run may re-create the dance effect that plays the song (`sound/bpm*.scd`), starting the song again from 0. Before a
run the engine takes the count of new local song emitters for the song's game paths (`ISongEmitter.Recorded`, which
only grows; a swap's own resume never counts). If the count goes up within 3 s (quiet) or 5 s (chosen emote), the
song is timed from that frame and logged ("restarted with the dance; timed from here"). Emitters under other paths
don't count.

## The post-run check (chosen emotes)

At the end of a chosen run's 5 s window:

- the emote isn't running any more → a Warning: pick a looping dance emote your DJ mod replaces. Nothing is owed: the
  next dance cue refuses at its turn (not doing) and redraws.
- no live emitter plays the song → a Warning (pick one the DJ mod replaces with its song effect) and a redraw is owed:
  the next switch, or Apply now with a changed cue, redraws. No redraw is forced mid-song.

It is skipped when the song ends inside the window, and dropped on a command, Stop, a jump, an interruption or an
accepted redraw. It also gives no Warning and owes nothing when the song can't be seen at the window's end: the song
swap off, the title scroller on, or its hooks not ready. It isn't armed again if they come back. Quiet runs keep the same emote, so they aren't checked.

## The mapping assumption

A chosen emote only shows the cue's files if the DJ mod replaces that emote's animation and effect, with its song. The
user's evidence covers typing the same emote again (B→B). The first run from the On Play emote to a different chosen
emote (A→B) is unverified; the post-run check catches a lost song.

## Expression and Honorific

A chosen run re-runs the Expression, as a song start does: a new emote may clear a facial expression. A quiet run
doesn't. Neither touches the Honorific title.

## People synced to the DJ

A chosen emote is sent to the server, so viewers see it, with their own (old) files until their sync plugin re-sends.
PlayerSync re-sends the DJ's data about 5 s after a handled file type loads under a game path it hasn't recorded for
the DJ yet; the listener then redraws the DJ on their side, and that re-send carries the current song file too. Once a
path is known, a different file under it doesn't trigger a re-send, which is the same gap song swaps have. A quiet
restart sends nothing.

## Known costs

- Dance-role files the run doesn't load (an idle animation, or a `.pap` the running emote doesn't use) stay stale until
  the next redraw: Stop, Play from Stop, a fallback, or a change that isn't dance/VFX only. That can be the rest of the
  set.
- A run doesn't move a dance to or from a venue's booth (dances-and-vfx.md, "Standing at a venue's booth"): another file needs a redraw.
- A run that restarts the song may start it twice for a moment (in-game check).

Credit: as for the song swap. Based on Suterusu's experimental music code for PlayerSync, which builds on Penumbra's
sound hook by Ottermandias.

## In-game checks

1. **Quiet default.** Quiet mode: does a dance change show? A VFX-only change? If not, the default becomes the chosen
   emote.
2. Chosen mode with a looping DJ dance with no start part, replaced by the DJ mod with its song effect: the dance and
   VFX change, no start part, and a viewer sees the emote.
   - 2a. After the first A→B run the song keeps playing (no "song stopped" Warning); later B→B runs too.
   - 2b. The picker lists looping emotes (dances, sitting), not wave or bow. Sit and groundsit are expected.
3. Does either mode restart the song? Look for "restarted with the dance" and listen for a double start.
4. The old song emitter doesn't survive a run (no two songs at once).
5. No two effects stacked after a run; a VFX switched Off goes away.
6. A song plus dance switch: is the double start acceptable?
7. The Expression after a chosen run.
8. A synced viewer: a redraw on their side about 5 s after a new path first loads; nothing for later changes under
   known paths.
9. Stop right after a chosen run; Apply now while jumped.
