# In-game QA harness

Lets an agent load its own build of Cue-cumber into the running game, drive it, and measure whether this PC really hears
the song. It is for local QA only: the harness is compiled in with `-p:QaHarness=true`, normal builds don't have it, and
`tools/check-package.ps1` refuses a package that does.

There is one game client, and it is the user's. Agents take turns with it.

## A session

Run from your worktree, in PowerShell or Bash. Everything prints JSON.

```
dotnet run --project tools/qa/Cli -c Release -- <command>

acquire --wait 600                    take the lease (15 min; every command renews it)
deploy                                build this worktree with the harness, load it, wait until it answers
wait --for ready
songs --text "love" --limit 5         song ids for queue-add
queue-add --ids 1a2b3c4d,5e6f7a8b
play
state                                 engine, song, elapsed, queue, settings, Penumbra
sound                                 the dance's song emitters, sound settings, dance, camera
hear --seconds 3                      what the game really sends to Windows
release                               put the user's build and game settings back
```

Your worktree needs `test` merged in first, so that it has the harness.

## Sharing rules

1. **Only touch the game with the lease.** `status` says who has it. The owner is your worktree's folder name (`--owner`
   overrides it; use the same one for every command).
2. **Always `release`**, also after a failure. Keep sessions short: others are waiting.
3. **Tell the user before you deploy.** The reload stops a song. While a harness build is loaded, nothing they change in
   Cue-cumber (queue, saved queues, settings) is saved; it all goes back to how it was at `release`.
4. **`--user-said-ok`** on `deploy` means what it says: the user told you it's fine to interrupt. The normal build can't say
   whether a song is playing, so the first deploy over it always needs this.
5. **`user-playing`** means the user started a song. Stop and ask; don't work around it. `release` says it too: with their OK
   add `--user-said-ok`, or leave it, and the harness swaps back by itself after the lease ends and the song is over.
6. **Don't build or run tests in the checkout the game loads from while someone has the lease.** Its `bin/Release` *is* the
   dev plugin folder (usually the `test` checkout), so a build there reloads the plugin under them. Merging without building
   is fine.
7. **Nearby and synced players see** song switches and Cue-cumber's emotes. Don't loop play and stop.
8. **Never commit or post reports or screenshots.** They are in `%LOCALAPPDATA%\cue-qa` and show the user's songs, mods and
   folders. Screenshots older than a week are deleted.

If an agent goes away, its lease runs out and the harness stops its song, puts the game's settings back, and loads the
original build by itself (once no song is playing). If `status` still says a harness build is installed with the lease expired, anyone may `release`.

## Commands

| Command | Lease | |
|---|---|---|
| `status`, `hello`, `state`, `sound`, `hear`, `songs`, `dances`, `log`, `wait` | no | `log --since id` gives Cue-cumber's own lines, even once dalamud.log is full. `wait --for ready\|playing\|idle\|switched` |
| `acquire`, `renew`, `release` | | `--minutes` up to 60; `--wait` seconds for your turn. If Cue-cumber is missing after a release, the user can load it in `/xlplugins` |
| `deploy` | yes | `--worktree`, `--plugin-dir`, `--user-said-ok`. Always reloads the plugin |
| `queue-add`, `queue-clear`, `play`, `next`, `prev`, `stop`, `seek` | yes | The same commands the window posts. The answer is the state two ticks later |
| `queue-dance`, `delay` | yes | Gives a queued song (`--entry`) a dance from `dances` (`--mod`, `--group`, `--option`); sets the autoplay delay in seconds |
| `window` | yes | `--open true`: autoplay runs only while the window is open |
| `set` | yes | `song-swap`, `title-scroller`, `play-emote`; and the game's `game-bgm-muted`, `game-background-sound` (sound and sound effects while the game isn't the active window: the song seems to count as one; put back at release) |
| `camera` | yes | `--to away`: first person, the one view that takes your character off screen. `--to toward`: third person, stepped back if it was close up. `refused`: ask the user |
| `screenshot` | yes | A PNG of one Cue-cumber window; see below |
| `restore` | yes | Stops your song and puts the game's settings back, keeping the lease. `songLeftOn: true` (also in `state`): your song ended with the window closed, and Cue-cumber then leaves it on. `play`, then `stop`, clears it (`stop` alone doesn't); do that before `release` |
| `silence` | yes | The scenario below |

A change needs both the lease and the plugin load your `deploy` confirmed. `no-session` means the plugin was reloaded since:
deploy again. Exit codes: 0 ok, 1 error or refused, 2 a wrong command or option (nothing was sent), 3 timeout, 4 lease held by
someone else. `message` in `state` is the window's last message and can be an old one.

There is no click, typing, chat, emote, movement or redraw command, on purpose. DJ mod updates and settings being saved can't be tested in
a harness build: both are off.

## Looking at a window

```
screenshot --window settings --tab 2 --tall
```

Saves a PNG and prints its path: open it to see your UI as the game draws it. It works for every window in the plugin's
`WindowSystem`, yours too. A closed or collapsed window is shown for the moment, then everything goes back as it was.

- `--window`: part of the title or of the id after `###` (ids work in every language). Default: the main window. A name that
  doesn't match answers with the list.
- `--tab`: part of the label, or its number from 1.
- `--tall`: as tall as the game's screen. `moreBelow: true` in the reply means there is still more to scroll to.
- It is only ever Cue-cumber's window: no game, chat or other plugins, also when something covers the game. See-through parts
  are plain grey, without the blur, so judge layout and text by it, not transparency.
- **Not in the picture:** open dropdowns, popups and tooltips. It can't click either: for a panel or the mini player, ask the
  user to open it first.
- `refused` says what is wrong with the window; `not-ready` means the game isn't drawing plugin windows (minimized, UI hidden,
  group pose, cutscene).

## What each signal proves

| Signal | Proves | Doesn't prove |
|---|---|---|
| `state`: Playing, elapsed moving | Cue-cumber's timer runs | that any sound exists |
| `sound`: an emitter with `playing` true | the game plays, or is loading, the dance's sound | that it can be heard |
| `hear`: a level over the floor | the game process sends sound to Windows | which sound, or that speakers are on |

Compare `hear` with a level taken with no song on. Leave the zone music on: the song plays through the game's music (BGM)
channel, so `game-bgm-muted` silences the song too (measured in game: 0.22 with the song on, 0.03 with only the zone music,
0 with the song on and BGM muted). The sound effects settings make no difference to it.

## The silence scenario

For "I can't hear my song, others can, and the bar moves":

```
silence --switches 10 --mode next --camera alternate
silence --switches 6 --mode autoplay --natural --camera alternate
```

It replaces the queue (yours is back at `release`), opens the window for the run, unmutes the zone music, measures its level with no song on (a song has to be clearly louder), plays, then switches and samples each song. `autoplay` jumps to
8 s before each song's end; `--natural` lets songs play out, as in a real set. Use `--camera alternate`: the reported case was
a redraw with the camera turned away, and a run needs songs that are heard to prove the silent ones mean something.

| Verdict | Meaning |
|---|---|
| `heard` | the bar moves and the level is over the threshold |
| `silent-emitter-active` | not heard, though the game says the sound plays |
| `silent-no-emitter` | not heard, and the game has no playing sound for the dance |
| `silent-dance-lost` | not heard, and the switch ended the dance |
| `silent-emitter-unknown` | not heard; the emitter hooks are off (`set --name song-swap --value true`) |
| `not-dancing` | there was no dance before the switch either, so there was no song to hear |
| `blocked` | a sound setting explains it; the row says which |
| `not-started`, `unclear`, `condition-not-met` | the bar didn't move; the level is in between; the camera didn't stay as asked |

`reproduced` needs a silent row and a heard row in the same run. "Not reproduced under" its conditions needs a heard row in
every camera view asked for, and isn't "can't happen". Anything less is `inconclusive`.
