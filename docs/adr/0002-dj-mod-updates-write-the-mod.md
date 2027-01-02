# ADR 0002: DJ mod updates write the mod

## Status

Accepted. ADR 0004 adds one kind of file it may write: a published booth file with the player's own picture on it. ADR 0005 adds another,
on request: the player's own dances, without their old wings.

## Context

Cue-cumber has only ever read mods and set temporary Penumbra settings, which Penumbra drops when the plugin unloads.
Updating Pickles' DJ mod means writing files into the player's mod folder, reloading the mod and setting saved
(non-temporary) choices again, because Penumbra stores choices by group position and a release that inserts a group
would otherwise shift every later choice.

## Decision

The updater (`ModUpdate/`) is the one part of Cue-cumber that writes a mod and its saved settings, through a separate
interface (`IPenumbraModAdmin`: ReloadMod, AddMod, GetCollections, GetCurrentModSettings, TrySetModSettings). AddMod is used only
to have Penumbra list the DJ mod again when it dropped it over a missing or unreadable meta.json. The updater writes only
the enrolled DJ mod, only files whose content matches a published release (the player's own files are never touched),
only choices that differ after the reload, and only in collections with their own settings. Every file write is journaled
and undone on failure; settings are re-set from the choices read before the swap. Players can turn automatic updates off in Settings.

## Consequences

- A bug here can change a player's mod; the swap, recovery and settings carry are covered by end-to-end tests against
  a Penumbra simulator.
- The rest of the plugin keeps the read-only rule.
- Pointer-file links (test or unlisted channels) are private: never committed, logged or shown in full.
- Pickles' V6 mod has a public channel built in, at `pickledj.download`. Cue-cumber trusts whoever serves that host over
  TLS: there's no signature, and the channel's sha256 values are the only integrity check. The domain must be owned
  by Pickles on auto-renew before a release ships with it; if it ever changes hands, ship a Cue-cumber without it.
