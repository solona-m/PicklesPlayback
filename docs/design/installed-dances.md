# Design: every installed dance in the Dance tab

Added 2026-12-22. Before this, the Dance tab listed only the Dance groups of mods ticked in Settings (at most 16). Now
it lists every dance installed in Penumbra, searchable, with the ones used last first. Ticking in Settings is still how
a mod's VFX and role overrides are used.

## The dance index (`Library/DanceIndex*.cs`)

- **What it holds:** per installed mod, its folder, name, a stamp, and the groups `CueModCatalog` would guess Dance,
  with the options that have files. The same rules as the catalog: Layout routes, song groups, one-option groups and
  default-only content are skipped. A mod whose dance is its always-on content (no options to pick) isn't listed (see
  "Not yet" below); the panel says so under the list (`Cue.WholeModHint`).
- **Caps:** 512 groups and 1024 options per mod, 1024 characters per name. A saved entry past them is dropped on load.
- **Stamp (`ModStamp`):** the mod folder's and `meta.json`'s write times, `meta.json`'s length, and the group files'
  count, newest write time, total length and a hash of their names. A missing folder or one outside the mod root has
  none. Equal stamps mean the mod isn't read again.
- **File:** `dance-index.json` in the plugin's config folder (version 2, at most 16 MB, System.Text.Json with depth 64).
  Saved through a temp file and a move. A malformed, oversized or wrong-version file is ignored; the next pass rebuilds it.
- **Store (`DanceIndexStore`):** one background pass at a time, like `SongTagStore`. The first pass of a session loads
  the file and publishes it at once; then a stamp pass reads only new, changed, event-named or (when forced) all mods.
  A pass that changed something is saved; a save failure warns at most once a minute and keeps the list in memory. A
  request while a pass runs cancels it and merges in; a cancelled pass never publishes or saves. An unreadable mod
  keeps its old entry. Logs carry counts only, never mod names, folders or read problems.

## When it's read

- Not until the panel is first opened (`WantDanceIndex`), or a saved queue is loaded or appended.
- Then: once at the session's start (stamps checked: Penumbra raises no "added" event for mods it finds at startup),
  after `ModsChanged` (stamps checked), and after a mod is added, moved or edited (that folder read whatever its stamp).
  Events are debounced by `ChangeQuiet` (2 s).
- The refresh button (`RescanDances`) reads every mod, and so does Settings' full rescan once the list is wanted (before then the first pass checks stamps). A full rescan always drops the read memo. A failed pass is retried after `RefreshInterval` (the refresh button at once), keeping its forced and named re-reads.
- With no mod root or mod list yet, the start is retried every `RefreshInterval`, not every frame.
- It only reads: `ModDirectory()`, `ModList()` and the mod files. It never writes to Penumbra.

## Panel-added mods

- A pick from a mod that isn't in the catalog adds it to `config.CueMods` with `AutoTicked = true`. The catalog treats
  such a mod as dances only: its non-Dance groups are Leave alone, and saved role overrides don't apply. Settings
  doesn't list it as ticked, and the Cue notice counts only mods ticked by hand.
- **Holders:** the current queue's cues, picks still waiting for their mod's read, and every mod Cue-cumber has written
  since the last restore (`CueApplier.Baseline`) or whose dance it cued (`CueApplier.CuedMods`). Saved queues don't hold: a mod the current queue no longer uses goes.
- **Prune:** on a queue change, when the baseline shrinks (Stop), when a waiting pick is dropped, and at startup. A
  prune that removes nothing changes nothing (no catalog rebuild, no view bump, no save).
- **Load, Append and startup** (when a restored song names a mod that isn't listed) adopt back the mods of the new entries' dance changes (only Dance groups the index lists), once
  the index is ready. Past the cap, one message says how many couldn't be added; those songs keep their other changes.
  A song that switches before its adopted mod is read skips that change as "mod missing" (logged).
- **Promotion:** ticking a panel-added mod in Settings makes it a hand-ticked mod (full roles, never pruned).
- **Demotion:** un-ticking a mod that queued songs (or a waiting pick) still use for a dance keeps it as panel-added,
  room permitting; otherwise it goes as before. For a read mod, "a dance" means a group that is Dance both by its guess
  (a panel-added mod keeps only those) and by the DJ's role: a group the DJ took out of Dance, or made Dance only by an
  override, doesn't keep it. For a mod not read yet, a group the index lists.
- **Read memo:** the reads of pruned mods are kept (LRU, 32), so picking A, then B, then A again sets A at once. A mod
  event for a folder drops its memo entry; `ModsChanged` drops them all.

## Caps

- `MaxCueMods = 16` counts mods ticked in Settings only. `MaxAutoCueMods = 32` counts panel-added ones.
- Why a cap at all: at every song switch the applier reads each catalog mod's settings over IPC on the main thread,
  and the panel re-reads them every 5 s while open. 48 reads per switch is still well inside a frame, but unbounded
  growth isn't. The cap message asks to remove dances from queued songs, not to visit Settings.

## Picks

- `PickDance(ids, change, Replace)`: a row click or a drop. With the mod's read known (the last full scan, the index's
  reads, or the memo) the dance is set in the same frame. Otherwise it waits (at most 8 waiting picks; the oldest is
  dropped) with "Adding X's dances…" and a scan is queued; it resolves when a finished, successful scan covered the mod
  (a full scan, or a scoped one that included it). A faulted scan keeps it; a cancelled one queues another. A mod gone
  by then drops it with "X doesn't have that dance any more". A later dance edit on the same song supersedes it; Load
  clears them all. Waiting picks aren't saved.
- **Replacement (narrow):** a pick from a Single group applies `CueEdit.SetDance` in one edit. It removes another change
  only when that change is a Dance-role Single group whose dance paths overlap the new one's (OrdinalIgnoreCase), or when
  both replace a dance emote, even different ones (only one can be danced). A change on a mod not in the catalog is removed when the index lists its group as a Single dance group. Multi dance
  groups (idles, pose sets), VFX and anything without paths are kept; the switch's conflict fold decides the rest.
- A Multi group's checkbox (ticked mods) posts one `ToggleDance` with each song's own value.

## Recently used

- Recorded by the controller after a successful edit only (a pick, or a Multi box ticked on), at most 50, in
  `config.RecentDances`. Not recorded: refusals, waiting picks until they resolve, adoption, playback, paste, Off, No
  change, ticking off, VFX. Pruning never touches it; stale entries match no row and age out.

## The list

- Rows: the catalog's Dance groups (a ticked, read mod's own groups win over the index), then the index's groups of
  mods not in the catalog. Sections: Recently used (by rank), All dances (A–Z by short name, then creator, mod, group,
  option; its heading shows only under Recently used), Turn off (Single groups' Off, by mod and group).
- **Freeze:** the order is set at an epoch: the panel opening from closed, a search change, or the edited songs
  changing. Between epochs rows keep their place, gone rows vanish, new rows go at the end of their section. Picks,
  ticks, prunes, adoption, catalog, recently-used and index changes never reorder. ImGui ids follow the dance, not the
  place. Selection and Mixed update at once.
- Drawn through `ImGuiListClipper` with uniform rows, so thousands of dances scroll smoothly.

## Not yet

- **Whole-mod dances:** a mod whose dance is its always-on content (no group, or a group with one default option) is
  not listed. Turning such a mod on and off per song would need the mod's enabled state managed, which the cue model
  only does for ticked mods' groups. Deferred; the Dance tab's hint line says so.
- **Old wings in other mods:** a dance with DJ Pickles' old wings in a mod of its own still plays them, a second pair on
  V6.588. Only dances inside the DJ mod can be changed (ADR 0005).

## In-game checks (UNVERIFIED until done)

1. About 100+ dance mods: first-pass time, no frame hitch, smooth scrolling.
2. A dance from a mod never ticked plays at the switch (redraw or quiet re-run), and Stop puts it back.
3. That dance while Pickles' Dances (no Off) is on: the cued one shows, whatever the priorities, and Stop brings the old one
   back. A lower-priority Layout mod loses its own venue fit when its dance is mapped, and on c0901 and c1101 the mapped
   dance may not show. Also: Step Dance to /hum and back while dancing, and what synced viewers see.
4. That dance while another enabled mod, not in the catalog, replaces the same emote: priority decides (not managed).
5. A standalone mod whose options pick an emote slot rather than replacing the dance loop.
6. Mid-set, remove the last queued song using a panel-added dance (already played), then a later conflicting pick: the
   earlier group turns Off (when it has one), and after Stop the mod leaves the per-switch reads.
7. Load a saved queue with panel-added dances and press Play at once: a switch before the read skips that dance.
8. A mod installed or edited in Penumbra appears or updates within about 3 s.
9. A restart shows the list at once from `dance-index.json`.
10. Rows don't jump while picking.
11. Translations (including the new notice) fit the panel width.
