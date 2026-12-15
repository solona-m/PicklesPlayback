# Design: Player Sync renews its token when Cue-cumber's window opens

Status: prototype on branch solona-m/token-tefresh. **UNVERIFIED in game.**

**Release blocker:** don't merge this to `main` or release it until it has been checked in game (see "Checking it in
game") and the listing question under Open questions has an answer. It's on by default; Settings → PlayerSync
reconnects turns it off. It never runs on .NET 11 or later.

## Goal

Player Sync renews its auth token about every 6 hours. Its 30 s health check then sees the new token and reconnects,
which clears its pairs and downloads them all again. If that lands during a DJ set, the people synced to the DJ lose
the DJ's song. Opening Cue-cumber's window, with no song on, makes Player Sync renew the token now, so the 6 hours
start before the set and the reconnect happens while nothing is playing. It renews only when the token has less than
2 h 15 min left, read from the token itself, so opening the window often costs nothing.

## How it works

Player Sync offers no IPC for this, so Cue-cumber reaches in by reflection, every member by name (Player Sync loads in
its own AssemblyLoadContext, so its types can't be cast to):

1. Dalamud's `Service<PluginManager>.Get()` → `InstalledPlugins` → the loaded entry whose `InternalName` is
   `MareSempiterne` (Player Sync, and Soli's Version, share it) → its private `instance` field.
   `DalamudPluginManager` holds every Dalamud name as a constant; a Mono.Cecil test reads them out of Dalamud.dll.
2. The Player Sync plugin's private `_host` → `IHost.Services` → its `ApiController` and `TokenProvider`.
3. Checks, in order: `ApiController.ServerState` is `Connected`; the private `GetIdentifier()` gives an identifier;
   the private `_tokenCache` holds a token for it; that token (a JWT) has less than 2 h 15 min before its `exp`; no
   song has started meanwhile. `JwtExpiry` reads only `exp` from the token's payload: no signature check, no other
   claim, and nothing from the token is logged but the time left.
4. `TokenProvider.GetNewToken(isRenewal: true, identifier, ct)`. The new token is never read.

Player Sync's own health check reconnects within about 30 s. Cue-cumber doesn't call `CreateConnectionsAsync`
itself: a second reconnect path could race the health check.

- `PlayerSyncTokenRenewer` (`PicklesPlayback/PlayerSync/`) walks the chain and returns an outcome. It never throws.
- `PlayerSyncTokenRefresh` decides when to run, runs it on the thread pool, and logs the outcome. Player Sync's
  `GetIdentifier` waits for a framework tick, so blocking the framework thread on it would deadlock.
- `MainWindow.Opened` (raised from `Window.OnOpen`) starts it. The unload step "UI" (`ShutdownSequence`) unhooks it and
  disposes it: an in-flight renewal is cancelled, and nothing is logged after that.

## Setting

Settings → **PlayerSync reconnects** → "Renew PlayerSync's token when I open this window" (`Configuration.RenewPlayerSyncToken`).
On by default: a settings file from an earlier build has no field and reads as on, and so does a hand-edited bad value
(only a JSON `false` turns it off). A change applies at the next window open, with no reload. A run already in flight
when the box is unticked finishes; it isn't cancelled (it lasts at most 60 s).

With the box unticked, opening the window calls nothing in Dalamud or Player Sync. Until the controller publishes its
first snapshot, the setting isn't known yet: an open then also does nothing, and says so ("Settings not loaded yet").

## Runtime

The reflection into Dalamud's `Service<PluginManager>` and Player Sync's privates has been checked on .NET 10 only.
When `Environment.Version.Major` is 11 or later (`PlayerSyncTokenRefresh.FirstUncheckedRuntimeMajor`), nothing runs at
all, whatever the setting: the first window open after a load logs one Debug line with the runtime version, and the
Settings checkbox is greyed out and unticked, with a warning line naming the version. The saved choice isn't changed.
Plugin.cs reads `Environment.Version` once and gives the same value to both.
The log line derives ".NET 10" from `FirstUncheckedRuntimeMajor`; the Settings line
(`Settings.RenewPlayerSyncUnavailable.Fmt`, eight languages) names .NET 10 in its text, so raising the constant means
editing those strings too (a test pins the constant at 11).

An API-15 build targeting .NET 10 may not load on a .NET 11 Dalamud at all, so the gate mainly guards a future rebuild
against a newer runtime: the reflection stays off until someone re-verifies it in game and raises
`FirstUncheckedRuntimeMajor`.

## When it runs

- Not on .NET 11 or later, and not with the Settings checkbox unticked (both checked first; see above).
- When the main window opens, by any route: `/pickles`, the installer's button, or the tour replay. A switch between
  the mini player and the full window isn't an opening, and loading the plugin doesn't open the window.
- Not while a song is on: the queue Switching, Playing or Interrupted (the set resumes), or stopping. Checked when the
  window opens and again just before `GetNewToken`. Headphone mode doesn't count: it plays on the DJ's PC only.
- Only when Player Sync's token has less than 2 h 15 min left: over about 3 h 45 min old on its 6-hour lifetime.
  That's a 2-hour set, plus 5 min because Player Sync renews 5 min before expiry, plus about 10 min for the PC clock
  and the gap between opening the window and pressing Play. It's read from the token's own `exp`, so renewals Player
  Sync made itself count, and reloading Cue-cumber changes nothing. Every renewal is a full Player Sync reconnect, so
  opening and closing the window mustn't keep causing them.
- One at a time, with a 60 s limit.

**Limits:**

- The reconnect comes up to about 30 s after the window opens. A DJ who opens the window and presses Play at once
  gets it during the first song. Open the window at least a minute before the set.
- A set longer than about 2 h, or started well after opening the window, can still meet Player Sync's own renewal.
- `exp` is compared with the PC's clock. Player Sync refuses tokens whose time is more than 10 min off it, so while
  it's connected the two agree to about 10 min.
- Every window open now goes as far as `GetIdentifier` (one framework tick, waited off the framework thread, and a
  Debug line in Player Sync's log) to read the token.

## Log lines

Every line starts `[Pickles] Player Sync: `.

| Outcome | Level | Line |
|---|---|---|
| Renewed | Info | `token renewed; Player Sync reconnects within about 30 s.` |
| .NET 11 or later | Debug, at most once per load | `token refresh off on .NET <version> (checked up to .NET 10).` |
| Turned off in Settings | Debug | `skipped: turned off in Settings.` |
| A window open before Settings are published | Debug | `skipped: Settings not loaded yet.` |
| The token has 2 h 15 min or more left | Debug | `skipped: token has <H> h <M> min left.` |
| A song is on, already running, not installed, not loaded, not connected (with the state), no identifier, no cached token, cancelled | Debug | `skipped: <reason>.` |
| A member not found, a call failing, the 60 s limit | Warning the first time per step in a session, Debug after | `couldn't renew the token (<step>: <reason>); skipped.` |
| The token's expiry can't be read (not a JWT, no numeric `exp`) | Warning the first time in a session, Debug after | `couldn't renew the token (token expiry not found); skipped.` |

Skip lines show in /xllog only at the Debug level. A failure shows the step, the exception's type name, and for an
HTTP error its status code: never an exception message (a 401's carries the server's reply), the token or the
identifier.

## What Player Sync does

- Renewed: within about 30 s, "Reconnecting due to updated token" in its log; pairs are cleared and download again.
- A 401 on renewal: Player Sync shows "Error refreshing token", disconnects, and the DJ reconnects by hand, as after
  its own scheduled renewal.
- Its clock check can refuse the new token ("Invalid system clock") if the PC's clock is off.
- Renewing a token that has already expired sends an expired Bearer, and a 401 disconnects Player Sync. That's rare:
  its health check renews 5 min before `exp`.

## Version

Signatures checked against the installed Player Sync 1.15.6.4 (by metadata): `TokenProvider.GetNewToken(bool,
JwtIdentifier, CancellationToken)`, `GetIdentifier()`, `_tokenCache`; `ApiController.ServerState`; `Plugin._host`.
The cached value is the JWT string, and `exp` is read from it. The health check's 30 s timing comes from the 1.15.2.9 source (`E:\repos\PSync`) and is unverified in 1.15.6.4.
Any rename in a later Player Sync degrades to a Warning and a skip.

## Checking it in game

1. Set /xllog to Debug. Connect Player Sync, and stop Cue-cumber's queue.
2. Right after connecting, open Cue-cumber's window: a Debug `skipped: token has 5 h … min left.`, no reconnect. This
   can be checked at once.
3. To see a renewal, the token must be over about 3 h 45 min old. Player Sync logs `GetNewToken: Valid until …` when it
   gets one: that time is **UTC**. Once it's less than 2 h 15 min away, open the window: `[Pickles] Player Sync: token
   renewed` appears.
4. Within about 30 s, Player Sync's log shows "Reconnecting due to updated token", and its pairs reload.
5. Close and open the window: a Debug `skipped: token has 5 h 59 min left.` (or so), no second reconnect.
6. With a song playing, open the window: a Debug "a song is playing" line, no reconnect.
7. Untick Settings → PlayerSync reconnects, then open the window: a Debug `skipped: turned off in Settings.`, and no
   `GetIdentifier` line from Player Sync. Tick it again, close and reopen the window: it runs.

## Open questions

- **Listing rules.** Is reflecting into another plugin acceptable? Cue-cumber's "main listing" (ADR 0001) is
  Solona's own repository (`https://dl.solona.info/repo.json`), not Dalamud's official one, whose rules prefer IPC to
  reaching into another plugin; they don't directly govern it. Still open: whether it matters to users and to Player
  Sync's maintainers, and what to do if Cue-cumber ever moves to the official repository. The Settings checkbox answers part of
  it: a DJ who doesn't want Cue-cumber reaching into Player Sync can turn it off. Remaining options: make it opt-in
  (off by default) before a release; ask Player Sync for an IPC.
