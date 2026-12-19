# ADR 0002: DJ mod updates write the mod

## Status

Accepted.

## Context

Cue-cumber has only ever read mods and set temporary Penumbra settings, which Penumbra drops when the plugin unloads.
Updating Pickles' DJ mod means writing files into the player's mod folder, reloading the mod and setting saved
(non-temporary) choices again, because Penumbra stores choices by group position and a release that inserts a group
would otherwise shift every later choice.

## Decision

The updater (`ModUpdate/`) is the one part of Cue-cumber that writes a mod and its saved settings, through a separate
interface (`IPenumbraModAdmin`: ReloadMod, GetCollections, GetCurrentModSettings, TrySetModSettings). It writes only
the enrolled DJ mod, only files whose content matches a published release (the player's own files are never touched),
only choices that differ after the reload, and only in collections with their own settings. Every file write is journaled
and undone on failure; settings are re-set from the choices read before the swap. Players can turn automatic updates off in Settings.

## Consequences

- A bug here can change a player's mod; the swap, recovery and settings carry are covered by end-to-end tests against
  a Penumbra simulator.
- The rest of the plugin keeps the read-only rule.
- The update link is private: it's never committed, logged or shown in full.
