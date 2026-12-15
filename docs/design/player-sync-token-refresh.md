# Design: Player Sync renews its token when Cue-cumber's window opens

Status: prototype on branch solona-m/token-tefresh. **UNVERIFIED in game.**

**Release blocker:** don't merge this to `main` or release it until it has been checked in game (see "Checking it in
game") and the listing question under Open questions has an answer. It is always on, with no setting.

## Goal

Player Sync renews its auth token about every 6 hours. Its 30 s health check then sees the new token and reconnects,
which clears its pairs and downloads them all again. If that lands during a DJ set, the people synced to the DJ lose
the DJ's song. Opening Cue-cumber's window, with no song on, makes Player Sync renew the token now, so the 6 hours
start before the set and the reconnect happens while nothing is playing.

## How it works

Player Sync offers no IPC for this, so Cue-cumber reaches in by reflection, every member by name (Player Sync loads in
its own AssemblyLoadContext, so its types can't be cast to):

1. Dalamud's `Service<PluginManager>.Get()` → `InstalledPlugins` → the loaded entry whose `InternalName` is
   `MareSempiterne` (Player Sync, and Soli's Version, share it) → its private `instance` field.
   `DalamudPluginManager` holds every Dalamud name as a constant; a Mono.Cecil test reads them out of Dalamud.dll.
2. The Player Sync plugin's private `_host` → `IHost.Services` → its `ApiController` and `TokenProvider`.
3. Checks, in order: `ApiController.ServerState` is `Connected`; the private `GetIdentifier()` gives an identifier;
   the private `_tokenCache` holds a token for it; no song has started meanwhile.
4. `TokenProvider.GetNewToken(isRenewal: true, identifier, ct)`. The new token is never read.

Player Sync's own health check reconnects within about 30 s. Cue-cumber doesn't call `CreateConnectionsAsync`
itself: a second reconnect path could race the health check.

- `PlayerSyncTokenRenewer` (`PicklesPlayback/PlayerSync/`) walks the chain and returns an outcome. It never throws.
- `PlayerSyncTokenRefresh` decides when to run, runs it on the thread pool, and logs the outcome. Player Sync's
  `GetIdentifier` waits for a framework tick, so blocking the framework thread on it would deadlock.
- `MainWindow.Opened` (raised from `Window.OnOpen`) starts it. The unload step "UI" (`ShutdownSequence`) unhooks it and
  disposes it: an in-flight renewal is cancelled, and nothing is logged after that.

## When it runs

- When the main window opens, by any route: `/pickles`, the installer's button, or the tour replay. A switch between
  the mini player and the full window isn't an opening, and loading the plugin doesn't open the window.
- Not while a song is on: the queue Switching, Playing or Interrupted (the set resumes), or stopping. Checked when the
  window opens and again just before `GetNewToken`. Headphone mode doesn't count: it plays on the DJ's PC only.
- Not within an hour of a renewal (in memory; reloading Cue-cumber resets it). Every renewal is a full Player Sync
  reconnect, so opening and closing the window mustn't keep causing them. This isn't the token-age check (below).
- One at a time, with a 60 s limit.

**Limit:** the reconnect comes up to about 30 s after the window opens. A DJ who opens the window and presses Play at
once gets it during the first song. Open the window at least a minute before the set.

## Log lines

Every line starts `[Pickles] Player Sync: `.

| Outcome | Level | Line |
|---|---|---|
| Renewed | Info | `token renewed; Player Sync reconnects within about 30 s.` |
| A song is on, cooldown, already running, not installed, not loaded, not connected (with the state), no identifier, no cached token, cancelled | Debug | `skipped: <reason>.` |
| A member not found, a call failing, the 60 s limit | Warning the first time per step in a session, Debug after | `couldn't renew the token (<step>: <reason>); skipped.` |

Skip lines show in /xllog only at the Debug level. A failure shows the step, the exception's type name, and for an
HTTP error its status code: never an exception message (a 401's carries the server's reply), the token or the
identifier.

## What Player Sync does

- Renewed: within about 30 s, "Reconnecting due to updated token" in its log; pairs are cleared and download again.
- A 401 on renewal: Player Sync shows "Error refreshing token", disconnects, and the DJ reconnects by hand, as after
  its own scheduled renewal.
- Its clock check can refuse the new token ("Invalid system clock") if the PC's clock is off.

## Version

Signatures checked against the installed Player Sync 1.15.6.4 (by metadata): `TokenProvider.GetNewToken(bool,
JwtIdentifier, CancellationToken)`, `GetIdentifier()`, `_tokenCache`; `ApiController.ServerState`; `Plugin._host`.
The health check's 30 s timing comes from the 1.15.2.9 source (`E:\repos\PSync`) and is unverified in 1.15.6.4.
Any rename in a later Player Sync degrades to a Warning and a skip.

## Checking it in game

1. Set /xllog to Debug. Connect Player Sync, and stop Cue-cumber's queue.
2. Open Cue-cumber's window: `[Pickles] Player Sync: token renewed` appears.
3. Within about 30 s, Player Sync's log shows "Reconnecting due to updated token", and its pairs reload.
4. Close and open the window: a Debug cooldown line, no second reconnect.
5. With a song playing, open the window: a Debug "a song is playing" line, no reconnect.

## Open questions

- **Listing rules.** Is reflecting into another plugin acceptable? Cue-cumber's "main listing" (ADR 0001) is
  Solona's own repository (`https://dl.solona.info/repo.json`), not Dalamud's official one, whose rules prefer IPC to
  reaching into another plugin; they don't directly govern it. Still open: whether it matters to users and to Player
  Sync's maintainers, and what to do if Cue-cumber ever moves to the official repository. Options: keep it; make it
  opt-in before a release; ask Player Sync for an IPC.
- **The token-age check (next).** Renew only when the token is over 3 hours old: read the cached JWT's `ValidTo`
  (never logged); the token lasts 6 h, so over 3 h old means `ValidTo` is less than 3 h away.
