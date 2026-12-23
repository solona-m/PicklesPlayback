# ADR 0003: Effect installs go through the DJ mod updater

## Status

Accepted.

## Context

Pickles splits her DJ mod into one package per menu option (and one per event jar) and publishes a catalogue of them.
Players with the slim mod want to add single effects, and take back out the ones they added, without downloading the
whole mod. Adding an effect writes files into the mod folder, inserts an option and its hidden helper groups into
`meta.json`, and reloads the mod, so the player's saved choices must be carried across the new group positions. That
is exactly what the updater already does for releases (ADR 0002), with a journaled swap, a reload check and rollback.

## Decision

Effect changes are prepared and applied by `ModUpdater`, not by a second writer:

- One change at a time, in the same background slot as the update check (never both at once). A staged update is set
  aside and planned again after the change.
- The same apply gate (no song, Playlist Editor closed, Penumbra up, no other plugin's temporary setting on the mod),
  the same swap with meta.json as the commit point, the same reload check and rollback, the same settings carry.
- Every change is recorded in `effects.json` (pending before the swap, done after the reload check). Uninstall is only
  offered for what is recorded, and removes only that: the option, the helpers it added that nothing else uses, and
  files whose content is still what was written (edited files, Playlist Editor dances and pictures are kept).
- Updates treat recorded effects as part of the release they came from, so Pickles' later fixes reach them.
- An event jar is added only onto a base with Pickles' event framework (the `v6 Event Jars` menu with Off as its
  default) and only if every group it adds is gated off while the menu is Off: adding a jar never turns it on.

Effect changes write saved (non-temporary) settings: the settings carry re-sets the player's own choices after the
reload, as for updates. Playback still uses temporary settings only.

Trust: as for updates (ADR 0002), Cue-cumber trusts whoever serves `pickledj.download` over TLS. The catalogue's sha256
values pin every manifest, zip, file and preview; paths are pinned to the shapes Pickles publishes. There is no signature.

Backups: the files a change replaces or removes, and the old meta.json, go to the backup folder (`<state>/backup/<id>/<seq>`,
under the installed release's seq) in the background after the change is in. An effect change overwrites the backup of
the same seq (the last update's or the last change's); a copy never matched to a release uses seq 0. The move stops between
files when the plugin unloads, and the journal finishes it at the next start.

Jars: the event framework is found by the jar menu's fixed Id, never by name. A jar must keep its files in its own
folder: the manifest's `assetRoot`, or, when Pickles' manifest has none (Jar 1 as published with 6.586), the folder all its
files share, which must then hold nothing of the release or of the player's menus.

## Consequences

- The update and effect paths share their tests (Penumbra simulator, golden real-data merges against Pickles' splitter).
- An installed copy must have been matched to a release (a first check) before effects can be added.
- The catalogue's version must equal the installed release's: after an update, effects can be added once the new
  catalogue is out. Uninstall keeps working across versions.
- A copy where an event jar was added by hand (from Pickles' ZIP) is refused for effect changes, since its groups
  can't be told apart from the player's own.
- After an Add, a post-flush check reads each collection's own settings once the carried choices are written: a group
  that existed before and now selects the added option (Penumbra's positional clamp) goes back to the choice from before.
  If Penumbra refuses that write twice, a warning is logged and one chat line asks the player to check the menu.

## Deviations from the plan (approved in review)

- `assetRoot` may be derived, as above (Pickles' published jar has none).
- A package's zip name need not be its option Id (Jar 1's isn't); the path is still pinned.
- `EffectMerge.Refresh` re-prunes other unedited helpers that name the added option (336 "Clear solo" helpers in 6.586
  name rock venue options that ship without them).
- A copy not matched to a release yet is refused with its own reason (`NotMatched`), and a check is requested.
- The window uses Dalamud's shared texture cache instead of its own LRU; the grid is clipped to the rows on screen.
  An "Added before" tab lists recorded effects the catalogue no longer has, so they can still be uninstalled.
- API shapes differ from the plan's sketch: one request slot (`RequestEffect`/`CancelEffect`/`Effect`), `Target(root,
  mods, out refusal)` from a framework-thread snapshot, `Gate(Candidate, …)`, `EffectMerge.Expected(…)` returning null
  when the package isn't fully there, `JarRules.Check` taking the release's file keys.
- Uninstall hashes only the recorded files. Install treats as known the installed release's sha for a path or a recorded
  effect's, not every cached release's: older releases' files are kept and listed rather than replaced.
- The never-match post-merge assertion in `EffectMerge` stays as a defensive check; no test can force it without a seam.
- A sibling manifest whose content hash isn't the catalogue's is refused (BadManifest) without fetching the zip, even
  for a small zip: only a missing sibling falls back to the zip's own manifest.
- The manual `EffectMergeManualCheck.JarFromPaths` check was dropped: the golden tests on Pickles' real Jar 1
  (`RealJar1_*`) cover what it was for.
- A cached catalogue of another release than the installed one is downloaded again, however fresh, so an update
  doesn't leave every Add on "another version" for an hour.
- A collection whose settings can't be read in the post-flush check counts as a refused write (once more, then the
  warning).

## Later notes

- **Trying an effect only reads the mod.** A try downloads through the updater's object store outside the one-change
  slot (one downloader at a time) and never writes the DJ mod. Before any apply or object-store clear the try ends:
  its effects are removed from the character first, then its temporary mod; an apply waits while Penumbra won't remove
  it (docs/design/effect-browser.md, "Trying an effect").
- **Cues turn a jar on, temporarily.** "Adding a jar never turns it on" is about saved defaults. A song's cue that
  picks a jar's show also sets Event Jars to that jar, in Cue-cumber's temporary setting only, undone on Stop
  (docs/design/dances-and-vfx.md, "Jar gates").
- **A record belongs to one copy of the mod** (#88). "Uninstall is only offered for what is recorded" now also means
  recorded in this copy: a marker file in the mod folder tells a reinstall apart. Uninstall keeps helper groups the player
  edited (#80) and still works when the option was deleted in Penumbra (#78). Only Add needs the copy matched (#89).
