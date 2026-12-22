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

## Consequences

- The update and effect paths share their tests (Penumbra simulator, golden real-data merges against Pickles' splitter).
- An installed copy must have been matched to a release (a first check) before effects can be added.
- The catalogue's version must equal the installed release's: after an update, effects can be added once the new
  catalogue is out. Uninstall keeps working across versions.
- A copy where an event jar was added by hand (from Pickles' ZIP) is refused for effect changes, since its groups
  can't be told apart from the player's own.
