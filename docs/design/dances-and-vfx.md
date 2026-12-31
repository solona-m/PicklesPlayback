# Design: queued dances and VFX

Status: built (phases A to E on branch solona-m/queued-dances-and-vfx). The in-game checks listed under Open questions are still to do. Mockup: https://claude.ai/artifact/USgJgG7LMhkAgoN7qLqYai (private canvas).

## Goal

Each song in the queue can also change dances and VFX. When that song starts, Cue-cumber sets them in the same
song switch, with the same temporary Penumbra settings and the same redraw.

## What the mods actually look like (checked 2026-12-10)

- **DJ Pickles Base Mod Pack V5.0.7**: 21 Single groups. `Dances` has 37 options, all `.pap` (they replace
  `emote/dance_male_start/loop.pap`), and **no Off option**. 18 VFX groups (`.avfx`/`.atex`), almost all with `Off`
  first. `Required to Play Music` and `textures` have 1 option each and must be left alone.
- **Mixed song mods** ("other dj mod", "mega music mod"): songs plus `Dance Animations` / `Idle Animation` /
  `VFX Options`, and those are **Multi** groups. ModReader currently skips Multi groups.
- **About 30 installed mods** have one song plus one animation group (single-song dance mods, NSFW poses, etc.).
  Treating every mod that has a `.pap` as a dance source would flood the panel with noise.

- **DJ Pickles Base DJ Mod for All V6.54** (checked 2026-12-19) is a Penumbra **Layout** mod
  (`RequiredFeatures: ["Layout"]`). It has 4084 Single groups. 4042 of them are hidden one-option "route" groups
  (`Layout: ["Hide"]`, one `Apply` option of `.avfx`/`.atex` files) switched by a `Condition` over other options' Ids.
  Visible selectors such as `V5 Fog Color`, `v6 Laser Show` and `v6 Booth Size` have options with **no files**: the
  routes they switch hold the files. See "Layout mods" below.

So which mods are sources is **opt-in**, with a suggestion. Within a ticked mod, each group's role is **guessed from
its files and can be changed by the user**. Dances are the exception since 2026-12-22: the Dance tab lists every
installed dance, and picking one from a mod not ticked adds that mod from the panel, dances only, for as long as queued
songs use it (docs/design/installed-dances.md). Ticking in Settings is for VFX and role overrides.

## Model

- **Cue mods** (settings): a list of mod folders. For each one, a role per group: `Dance` (has `.pap`/`.tmb`),
  `VFX` (has `.avfx`/`.atex`/`.atch`), or `Leave alone`. Groups with songs (`.scd`), and groups with one option, are
  always `Leave alone`. The user can override a guess, and the override is stored per mod+group name. Suggested
  mods: the song mods, plus mods with 2 or more dance/VFX groups.
- **A cue is a change, not a snapshot.** A queue entry holds `Cue = list of (mod, group, choice)`, where the choice is
  one option (Single), a set of options (Multi), or Off. A group the cue doesn't list is **No change**: it keeps
  whatever the earlier songs set. Like a lighting board, the flamethrower stays on until a later song turns it off.
  This keeps cues small, and copying one song's cue to another doesn't wipe the rest.
- **What's on at song N** = what was on at Play, then each earlier cue applied in queue order. The panel shows this as
  dimmed "No change · Red (from #1)".
- Cues live on `QueueEntry` (so a duplicate song can have its own), and are saved in `CurrentQueue` and saved queues
  (`QueueItemData.Cue`, optional, so old configs still load). They are matched by group/option **names** (like
  songs). A name that's gone marks the row with a warning, and the song still plays.

## Layout mods (conditions)

Penumbra's Layout feature lets a group or option carry a `Condition` (a tree of `And`/`Or`/`Not`/`True`/`False` and
`Setting` nodes; a `Setting` names an option Id and holds while that option is selected) and a `Layout` with `Hide`
(hidden while the condition is false). Penumbra evaluates conditions itself; Cue-cumber only needs to know which
option can bring which files. All of this lives in `ModConditions`.

- **Route**: a Single group with at most one option, `Hide` in its Layout and a group Condition object. Its one option
  is always selected, so only its condition decides. Routes stay in `ModReadResult.Groups` (songs, the loaded-state
  check and Penumbra's own list see every group), but are never cue groups and never shown. A route still claims its
  name, in any case: Penumbra finds a group by name, ignoring case, first match, so a later group with that name
  couldn't be set.
- **Credit**: a route's kinds and files go to every option its condition names outside a `Not` (the union over `And`
  and `Or`), so `V5 Fog Color = Red` is a VFX option. Its dance **paths** (dance conflicts) go only to an option that
  selects it alone: the only positive term of an `And`, or alone in an `Or` branch. A group with no dance paths, whose
  dance files all come from shared routes, is guessed **VFX**: 6.588 And-s `v6 Booth` into its "dance fit" `.pap`
  routes and the wing height, depth and scale into `.tmb` ones, and as Dance they left the VFX tab. A conflict never
  switches such a group Off, but changing it still restarts the emote (`CueOption.MovesDance`). A real dance selector
  whose routes are all And-gated lands in the VFX tab too; set it to Dance in Settings.
- **Off**: an option named Off in a Single group takes no credit (6.54 And-s `V5 DJ Table = Off` into its fog
  routes); it stays the group's Off and never turns the mod on. A Multi group's "Off" is a real checkbox and is credited.
- **Gated kinds**: every option a condition names, either way, gets what the owner can switch as
  `OptionInfo.GatedKinds`/`GatedManipulations` (a route's kinds; a conditional group's options' kinds; Combining and
  Imc groups count as other files, Imc as manipulations). Only the no-redraw checks (`DanceVfxOnly`, `SoundOnly`) read
  them, so selecting an option that turns a model route off still redraws.
- **References to route options** are ignored: Penumbra checks only an option's stored setting, never its group's
  condition, and Cue-cumber never writes routes, so they never change.
- **Unreadable conditions** (an unknown or wrongly cased type, `AnySetting`/`AllSettings`, a malformed node, deeper
  than 32): the route credits nothing, and every option or group whose Id the condition still writes (`Setting`,
  `Options`, `Group`) is gated as other files. If it names none (or more than 4096 Ids, too many to trust), the whole
  mod is: every change and song switch in it redraws. A group that couldn't be read (a v3 `group_*.json`, or a
  malformed group in meta.json), in a mod that has conditions, gates the whole mod the same way (it may have been a route or a gate). One problem per mod says which.
- With 6.54 this adds 14 VFX groups: the effects (`V5 Fog Color`, `v6 Rainbow Spotlights`, `v6 Rainbow Sparkles`,
  `v6 Laser Show`) and the layout/gate groups (`v6 Booth`, `Booth Size`, `Screens`, `Venue Size`, `Venue Lasers`,
  `Street Sessions Size`, `Stands`, `Laser Stands`, `Speaker Stands`, `Light Stands`). Booth Size, Venue Size, Laser
  Show and Street Sessions Size have no Off. A gate set to On counts as on in "N VFX on".
- If a later version drops `Hide`, its routes stop being routes: the selectors fall back to file-less groups (not cue
  groups) and the routes show as locked rows. That's the symptom to look for.

### Jar gates

An event jar's show menu (`v6 Jar 1 - New Year's`) changes no files; its hidden helper routes do, and each needs the
jar's option in `v6 Event Jars` at its root. A cue that set only the show showed nothing while Event Jars was Off
(seen on 2026-12-22). So a show carries a **companion**: the jar choice it needs, set by the same cue in the same
temporary write.

- **Rule** (`ModConditions.JarGates`, run once per mod read): an option gets (jar menu, jar k) only when the jar menu
  is found by its fixed Id; every file-carrying route that names the option, and every one that names any option of
  its group, has `Setting(jar k)` as a root conjunct (a root Setting or a term of a root And, nested Ands flattened);
  its own option has no files or manipulations; it isn't a Single group's Off; its group isn't one of the framework
  menus (`v6 Event Jars`, `v6 Event Size`, `v6 Event Booth`, fixed Ids in `CatalogueFormat.FrameworkGroupIds`); and no
  unreadable condition names it or its group. A jar behind an `Or` or a `Not` gives none.
- **Result on the real data**, counted by code (`JarGateReadTests`): exactly the 6 New Year's shows, on 6.586 + Jar 1
  full and slim. No base menu, no Event Size or Event Booth: a cue that picks a size or booth never turns a jar on.
  The general "required conjuncts" rule was rejected: on the slim copy it turned DJ Table Off and Venue Lasers on.
- **Fold**: a companion is a cue change at that index (it carries forward, Stop puts it back, a later cue that sets
  Event Jars wins). The cue's own change to that group wins. Two shows of different jars in one cue: the later wins,
  with a warning. A companion into a group that is Leave alone, gone, or lacks the option isn't written; the queue
  line warns and the switch logs why. Companions live in the catalog (`CueOption.Companions`), never in the saved
  cue, so old queues get them too.
- **Words**: the queue line's tooltip says "also sets v6 Event Jars: Jar 1 - New Year's"; the panel shows the jar's
  row as "Jar 1 - New Year's (needed by v6 Jar 1 - New Year's)" with a *needed* tag, counted under Changed.

## UI

### Collapsed bar (board 1)

A 40 px bar pinned to the bottom of the library column: the sparkle icon, **Dances & VFX**, then a one-line summary of
the target song ("for #4 Gherkin Groove · dance: Run It Down · 3 VFX changes"), and a chevron. Click anywhere on
the bar to expand it. It never takes rows from the library while collapsed, apart from its own 40 px.

### Expanded panel (boards 2 and 3)

The panel **slides up over the library column** (about 150 ms, ease-out) and fills it. The queue stays visible and
usable on the right, because the queue is how you pick what you're editing. The library isn't drawn while the panel is
open (no hidden drags into it). Esc or the chevron collapses it. The open/closed state is kept for the session.

- **Header**: `Dances & VFX for ‹ #4 · Gherkin Groove ›`. The arrows step through the queue, so a DJ can walk a whole
  set without leaving the panel.
- **Target** = the selected queue row(s). While the panel is open, a single click on a queue row selects it (today a
  single click does nothing). Ctrl and Shift select several: then edits apply to all of them, and a group where they
  differ shows "Mixed". With nothing selected, the target is the next song to play. Double-click still plays, and
  dragging still reorders.
- **Dance tab**: a search box (it matches the name, the creator prefix, `PA:` / `[Nyameru]`, and the mod's name) with a
  refresh button, then **No change** ("keeps Maitake, set at #1"), then one flat list of every installed dance: the
  ticked mods' Dance groups and every other installed mod's from the dance index (docs/design/installed-dances.md).
  Sections: Recently used, All dances (A–Z), Turn off (the Off of each Single group that has one). Each row shows the
  creator and "mod › group" dim on the right, and "no Off option" for a Single group without one. Multi groups have
  checkboxes. A pick from a Single group replaces the song's dance on the same files.
- **VFX tab**: filter chips `All · Changed here · On at this song`, then one row per VFX group, grouped by mod:
  group name | a combo (`No change · <inherited>`, `Off`, the options) | a tag: **set here ✕** (the ✕ clears it back to
  No change), or "from #2". Multi groups open a checkbox popup. With 20 groups this fits the column without tabs
  inside tabs.
- **Footer**: `Copy`, `Paste` (onto every selected row), `Clear this song`, and `Apply now` (enabled only when the
  target is the playing song: writes now and redraws).
- **Drag a dance onto a song**: each dance row in the panel has a grip and can be dragged onto a queue row. While a
  dance is held over a song, that row lights up in Dill Flower and shows a preview line under it: "└ Dance:
  Run It Down (replaces Maitake) · drop to set". Letting go sets that song's dance and selects the song. The drag
  reuses the library-to-queue drag code (DragCard, auto-scroll at the edges). Dropping onto a row that's part of a
  selection sets the dance on every selected song. A VFX option can be dragged the same way. Dragging never adds
  queue entries: a cue always belongs to a song.
- **Queue: changes shown under the song.** Each song with a cue gets indented lines under it, drawn as part of
  that song's row (not separate queue entries):
  - `└ [dance icon] Dance: PA: Run It Down` in Dill Flower
  - `└ [sparkle] VFX: Snow · Tall - RGB · RGB Lazers - High` in Gherkin (one line, cut to fit; the tooltip
    lists each group: value)

  Each line has a ✕ that clears that part of the cue. Clicking a line opens the panel on that song and tab. The
  lines move with the song when it is dragged, sorted or Auto mixed, and they replace the Cue column. Songs
  without a cue stay one line, so a queue without cues looks exactly as it does today. ImGui: one extra
  table row per line, indented, with a smaller font and the same `PushID(entry)`; drag and drop treats a song plus
  its lines as one target. QueueViewModel's RowSpans covers the whole block, so drop slots land between songs,
  never between a song and its lines. A queue-header toggle ("Show changes") hides the lines for a compact view.
  It's on by default, and when it's off, small icons after the song name stand in for them.
- A queue row's right-click menu gains **Edit dances & VFX…** (it opens the panel on that row), plus Copy cue /
  Paste cue.
- **Now playing**: shows "Dance: … · N VFX on". The Up next line (and the mini player's) adds "dance changes to …" when
  it does.
- **Settings › Dances & VFX (board 4)**: the mod checklist with the per-group role combos, "Look for dance & VFX mods
  again", and two toggles (below). Mods added from the panel aren't ticked there; ticking one makes it a Settings mod.

ImGui notes: the panel is a child window drawn after the library in the same table column, with
`SetCursorScreenPos` at the column top. Its height animates from the bar height to the column height. The library
draw is skipped once fully open. Queue selection is a `HashSet<Guid>` in QueueViewModel. All new strings go through
`Strings.cs` plus the 8 json files.

## Playback

At each song switch, after SongSwitcher's 7 steps and before the redraw:

1. Work out the cue groups whose target value differs from what's on now (read with `CurrentSettings`).
2. Write **one temporary setting per mod**, carrying the full map as read, with all of that mod's changes. For a mod with
   more than 500 groups, only the changes are named, then the settings are read back and written once more with the groups
   Penumbra's defaults got wrong: it searches every group for each one named (Pickles' V6.54 has 16,946, which froze the
   game for two seconds per write). When the
   song's mod is also a cue mod, re-read it after step 7, so the song option and the cue options don't overwrite each
   other.
3. **Dance conflicts**: like songs, a dance group that touches the same game paths as the picked dance is set to Off.
   A group without Off (Pickles' Dances) can't be: see *Which dance wins*.
4. The one existing redraw covers songs, dances and VFX.
5. If the dance changed and the emote it replaces is already running (else: *Which emote is danced*), restart that emote's loop animation (the Emote sheet's
   `ActionTimeline[0]`) about 1 s after the redraw (before the Expression), so the new `.pap` is used. It is played on
   this client only (`TimelineSequencer.PlayTimeline`): no intro, and nothing sent to the server, so viewers rely on
   their sync tool's redraw. Running the full emote again showed the vanilla intro for a few seconds, and viewers saw
   their own files' intro. Setting, on by default. With the experimental Change dances and VFX without redrawing me,
   a dance/VFX-only cue runs the emote again instead of the redraw (`dance-vfx-swap.md`).
6. **Stop / end of queue**: Stop removes every Cue-cumber temporary setting (the song's and the cues'), so the cue
   mods go back to the saved settings at its redraw. That also holds after a zone change, a logout or a song that ended
   with the window closed. Only a refused removal puts each cue group back mod by mod, as it was at Play.
7. **Played songs taken out of the queue**: what they changed still counts for the songs after them (`CueHistory`), so
   removing one doesn't undo its dance or VFX at the next switch. Rows skipped between the last played song and the new
   one count too, as before; an unplayed row moved above the playing one doesn't.

### Which dance wins

A dance group without Off always has a dance on, so its mod would beat a cued dance from a mod of lower priority. Raising
the cued mod's priority would drag its VFX over the other mod's too. So only the losing files are helped:

- Each game path belongs to the newest cued dance in force that has it (a dance cued again is the newest again).
- It would lose when a group without Off, in an enabled mod of the same or a higher priority, has that path in the option
  selected now. Only those paths go into one temporary mod, `Cue-cumber dance`, just under a jump's and an effect try's
  priority. A dance that wins by itself is left alone, so its mod's conditions (booth fits) still apply.
- The files are the option's own `Files`, checked to be inside the mod folder and to exist. FileSwaps and files only a
  hidden route brings can't be mapped. What can't be mapped, or Penumbra refuses, keeps the "has no Off" warning.
- Multi groups (idles, poses) are never mapped.
- `PenumbraIpc` alone knows what is mapped: the same map isn't written twice, and a collection change or a Penumbra restart
  forgets it. Stop, the end of the queue and unload remove it, also when no mod setting was written. A refused removal is
  shown as a warning and tried again at the next switch or Stop (also a second Stop). After a crash it stays until Penumbra restarts or the next cued dance.
- What it can't do: a dance from a mod with booth fits (a Layout mod) that needs mapping is shown without its fit. On c0901 and
  c1101 characters the game uses files of their own, so the mapped dance may not show. Both UNVERIFIED in game.
- Only mods Cue-cumber lists are looked at. Another mod on the same path is left to priority.

### Which emote is danced

A dance mod can replace another emote than the On Play one ("[milk] Bibbidiba" replaces /hum). The newest cued dance (Single
groups) whose `bt_common/<key>.pap` is the loop of a dance emote decides; `<key>` is the emote's loop timeline key, and a dance
emote has `EmoteMode.ConditionMode` 3 (sitting and sleeping are 11). A dance that matches none is skipped.

- If it replaces the On Play emote, that one is done; otherwise its lowest unlocked emote.
- A song whose dance needs another emote than the running one redraws, and the emote is done once, about 1 s later. It is
  sent to the server, as the On Play emote is. Songs that keep the emote send nothing.
- Not when that emote is locked, not with the On Play emote off, not mid-set with *When the dance changes…* off, and not once the DJ left Cue-cumber's emote.
- The On Play emote counts as chosen at Play. A change to it waits for the next one.
- Next within a second of Play no longer loses the emote: it waits for the new song's redraw.
- A dropped dance replaces the song's other dance when both match a dance emote, even on different files.

### A dance's own music

DJ dances play the song's file through `sound/bpm*.scd`. Others name a sound of their own ("[milk] Bibbidiba":
`sound/stonefly.scd`), so the queued song wouldn't be heard. While a song's cued dance is on, "Cue-cumber dance" also maps
that sound to the song's own file. No mod file changes, and the mod's own Sound option doesn't matter.

- Music is a `C063` entry of the dance emote's loop `.pap` whose loop field (the int at body+4) is -1: it plays as long as
  the dance does. One per file: the first the mod brings a sound for, else the first. Start files are left alone.
  A file with more than 1024 sound and effect entries brings none (real ones have a few dozen).
- **Left alone:** sounds of a set length. They can be effects (a clap, a voice), and music of a set length would start the
  queued song again with every run of the dance. So K-pop, Thriller and Kill This Love dances still play their own music.
  Also dances that already use a `bpm*` sound or effect, a path the song itself brings, dances on without a cue, and
  dances in a group where you can pick several (Multi).
- A dance whose start and loop are one file (Smexy Hips v2) names the sound in both, so the intro plays the song too.
- The files are read in the background when a song gets the dance (`DanceMusicStore`), and again only when they change. A
  song never waits: one not read yet logs a line, and the next switch or Apply now maps it.
- Each song points the sound at its own file, with a redraw. That alone isn't another dance, so the emote's loop isn't run
  again (it would start the song again). A jump's temporary mod maps the sound to the cut; the dance's never names a cut.
- While it is mapped, songs don't swap without a redraw, dances aren't shown without one, and the hook-based song sound
  check rests: the hooks only see `bpm*` sounds.
- A song file that can't be used leaves the dance's own music, with a log line. If Penumbra refuses the map, the dance files
  are mapped alone.
- UNVERIFIED in game, in this order: (a) the song runs on past Bibbidiba's 16 s loop (if not, the `.pap` has to be
  rewritten instead); (b) a second song with the same dance is heard; (c) the old sound doesn't overlap; (d) a jump lands
  at the right point.

### The DJ mod's effects on other dances

The DJ mod's stages, lasers and fog are started by the dance: the timeline in each of its loop `.pap`s calls the effect slots
(`vfx/pickles2.avfx` to `pickles30` and a few more), and options such as the large stages only choose what is in a slot.
Other dances call none, so with one of them on nothing shows. While such a dance is cued and an effect is on, "Cue-cumber
dance" maps its loop to a copy that also makes the calls. No mod file changes.

- **The calls** are the DJ mod's own list (`DjEffects`), each played once per run of the loop, as its dances do. A dance that
  calls any slot itself is left alone. `bpmloop-others` isn't added: that one plays the song.
- **The copies** (`DanceCopyStore`) are made in the background, in a `Cue-cumber dance` folder in Penumbra's mod folder, and named
  by their content, so sync plugins share them and a dance has one file for every song. Nothing deletes one that may be
  mapped, by a second game client either: those unused for a week go at a later start. At most 32 MB per dance and 512 MB
  written per session, plus 256 MB for the copies below.
- **Only when an effect is on:** some slot resolves to a file. Once mapped, a copy stays while its dance does, also when the
  effects go off: going back would restart the loop, and the song with it.
- **Only where the dance's own file is what plays**: it would win anyway, or Cue-cumber makes it win ("Which dance wins"). A
  path another mod has (a race selector, a mod Cue-cumber doesn't list) is left to it. To ask Penumbra, the last song's map is
  first set to today's without the effects, but only when a setting was written or the path had another dance. A change made
  by hand in Penumbra between two songs with the same dance isn't noticed.
- **Step Dance** has a shared timeline (`dance_male_loop.tmb`) that the DJ mod's wings replace. Its copies come with and without
  the wings' slot (`pickles18`), so the wings never show twice. V5.0.7 has part of a stage in that slot.
- **Refused or not ready:** the dance plays as it did before, with a log line. The effects are given up first, then the music.
- The first copy, or the other variant, counts as another dance: the emote's loop runs again once.
- **Limits:** Spotlight's slot plays the song
  as well, so a silent dance has sound with it. Dances in Multi groups get no effects. Neither do
  dance files with several timelines (Songbird's `sp05_loop.pap`: K-pop, BADDEST, Brooklyn Blood Pop), which this app can't read;
  those keep their own music for the same reason.
- UNVERIFIED in game: (a) the stage shows and stays through Bibbidiba's 16 s loop; (b) and on the next song; (c) no echo with
  Spotlight; (d) the wings show once; (e) people synced to you see it.

### Standing at a venue's booth

On a venue stage with its booth on, the DJ mod plays its own dances from files that are the same but for one number: the hips'
place, forward or back, by the same amount in every frame (33 dances in V6.588, 0.31 m back to 0.40 m forward, whatever the
theme or size). A cued dance from another mod gets the same, in a second copy made from its first.

- **The rule** (`DanceFit`): the hips' furthest point forward goes to 0.32 m, by at most 0.40 m; less than 3 cm isn't worth a
  file. Over the DJ mod's own fitted dances this lands 7 cm from its place typically and 16 cm at worst. A free line through them has
  slope -1.0 and that same target, so the rule is in the data; the rest is tuning by hand.
- **Is there a booth?** Its desk is on `vfx/pickles22.avfx` in every venue theme, and nothing else uses that slot (6.586, 6.588;
  V5.0.7 has no venues). No group names or ids are used. An event stage over a venue hides it, and then nothing is moved.
- **When:** the place is chosen when the dance starts, or when its loop starts again anyway (a dance setting changes, or
  the song needs another emote). While a dance goes on it keeps its
  place, also when a venue comes or goes: another file would restart the loop, and often the song. The change log says so once;
  Stop and Play moves it. An emote run in place of a redraw (dance-vfx-swap.md) doesn't move a dance either.
- **Formats** (`HavokTagfile` reads them): uncompressed, predictive and quantized. An edit counts only if the file then reads back
  as the same dance, moved. Not moved: spline-compressed dances, several animations in one file, a moving root bone, motion of the
  file's own, and a quantized dance whose hips never go forward or back.
- **Low dances aren't moved** (the middle of the hips' height is under 0.75 m: floor, kneeling, sitting). The DJ mod's fitted dances
  are all standing ones, and the rule pushes some low ones into the desk. Files made in Lalafell size count as low.
- **The copies** are made one at a time after the others, so a stage never waits for more than one, and are always made, or a cue that turns
  the venue on would find none. If one isn't there, the unmoved copy plays and the change log says why.
- The rule is per file, so a race with a file of its own has its own place. Start files aren't moved: the dancer may slide when
  the loop begins. Dances for two and pole dances are moved like any other, each on its own; there is no switch for it yet.
- Of 759 different dance loops looked at: 361 are moved (72 by the full 0.40 m), 14 stand right, 258 are low, 126 can't be moved.
- UNVERIFIED in game, with the stage checks above first: (a) PM~Smexy Hips v2! stands about 23 cm further forward than with the
  venue off, and well behind the booth; (b) "hot loops - women" `common\3` 40 cm further back; (c) Bibbidiba looks as before (it
  needs 2 cm); (d) the next song with the same dance: no jump, one start of the song; (e) the venue on, or off, between two songs:
  the dance keeps its place, Stop and Play moves it; (f) the slide at the end of the intro; (g) synced people see the same.

A dance option called just "On" is shown by its mod's name (by its group's, when the mod has several such dance groups), and that group's Off as "Bibbidiba: Off".

Every write goes through PenumbraChangeLog with cause, as songs do. Temporary settings and temporary mods
only, never saved, as everywhere else
in Cue-cumber: the saved collection is never written (DJ mod updates are the one exception, ADR 0002).

## Decisions made (my calls, change any)

- Opt-in cue mods with suggestions, not auto-detecting every mod (about 30 single-song dance mods would be noise).
- Cues are changes that carry forward, not full snapshots per song.
- The panel covers only the library column. The queue stays visible as the target picker.
- Stop takes dances and VFX back to the saved settings. (A "leave them as the last song set them" toggle was dropped
  when Stop began removing all of Cue-cumber's temporary settings: it could no longer keep them.)
- Restart the On Play emote's loop on a dance change by default (locally, without its intro).

## Open questions (need an in-game check)

- Does a redraw alone swap the looping dance `.pap`, or is re-running the emote needed (step 5)? And does the redraw
  pick up `.avfx` changes on `bpmloop`-driven VFX?
- Do synced viewers see the new dance and VFX after the redraw without re-syncing? Since step 5 broadcasts nothing,
  this is now the only way they get it. If they don't, that is a regression versus the old full re-run, and the
  choice between the two goes back to the DJ.
- Loop restart (step 5), in-game checks: (1) re-run on, two songs with different Pickles dances: the new loop shows
  with no intro, and the log has `Emote <id>: loop restarted (timeline <n>)`; (2) re-run off: does the redraw alone
  swap the loop? If it does, the restart stays anyway (it puts the loop back in time with the song after the redraw,
  for one local call); (3) a viewer's view, as above; (4) the loop keeps looping and Stop still ends it. If (1) fails,
  re-plan in this order: `PlayActionTimeline(0, loop)`, then clearing the loop's slot (the ActionTimeline row's
  `Slot`) and playing it. The first isn't a fallback for replaying the loop that already runs: read in the game's code
  (2026.11.25), it returns early while the slot holds that timeline at the same speed, for loops with a flag that 109 of the
  112 looping emotes have, Step Dance's among them.
- Should `Idle Animation`-type groups default to Leave alone? (The mockup shows the user changing it.)

## Rough build order (for `/feature`)

1. ModReader: read Multi groups and file kinds. CueModCatalog with role guesses. Settings UI.
2. Cue on QueueEntry and QueueItemData, with save/load, copy/paste.
3. Engine: cue writes in the switch, conflicts, Stop restore, emote re-run.
4. Panel UI, drag a dance onto a song, the indented change lines under queue songs, queue selection, the menu item, and Now playing / Up next text.
5. Localization, README, tests (cue folding, write merging, Stop restore, a missing option).
