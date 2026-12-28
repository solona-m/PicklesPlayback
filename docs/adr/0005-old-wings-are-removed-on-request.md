# ADR 0005: Old wings are taken out of the player's dances, on request

## Status

Accepted. Widens ADR 0002.

## Context

Up to V6.587 every dance of DJ Pickles played the wings itself (`vfx/pickles18.avfx`, one `C012` event in its timeline).
From V6.588 a shared timeline plays them, with height, depth and scale menus. Dances players added with older versions of the
Playlist Editor still have the old event, and updates keep the player's files (ADR 0002). So those dances show a second
pair of wings that the menus don't move.

The Playlist Editor has a repair of its own, but players who only use Cue-cumber never see it.

## Decision

A check of an up-to-date copy looks for such dances. Settings names them and offers **Remove the old wings**. Nothing changes
without that click, because these are the player's files.

- **Which mod:** DJ Pickles by its identifier, and only when its groups and conditions prove that the shared timeline covers
  every height, depth and scale (`WingSupport`). The version and what is switched on don't count.
- **Which dances:** options that aren't the release's and replace the Step Dance. Their files must be this option's alone,
  in the mod, and not something Pickles published.
- **What changes:** the one wing event, and only when it sits in the DJ block between other DJ effects. The rebuilt timeline
  is compared with the old one entry by entry (`TmbWings.Strip`). A dance is changed whole or not at all; one that can't be
  is listed in Settings.
- **How:** through the updater's own staging, gates, journal and rollback. `meta.json` is written back byte for byte.
- **The approval** covers the files as they were when the player clicked. Three applies that fail end it.
- **The originals** go to `mod-update/old-dances/<identifier>/<first 8 of the sha256>/<path in the mod>` first. Nothing clears that folder.

## Consequences

- The timeline code in `ModUpdate/Wings` is a port of the Playlist Editor's `Utils/Tmb` and `DanceWings`. A fix in one
  has to be made in the other.
- Checked once against the published releases: V6.588 has shared wings, V6.54 to V6.587 don't. Of the 83 dances V6.588
  changed, 81 can be stripped, and 79 of those are byte for byte Pickles' own V6.588 files. The other 2 are refused.
  The old and the new dances name the same 33 DJ effects.
- Dances in other mods aren't looked at.
- If the channel goes back to a release without shared wings, a changed dance shows none. Its original is the way back.
