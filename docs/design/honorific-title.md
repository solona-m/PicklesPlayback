# Design: Honorific title shows the playing song

Status: built on branch solona-m/other-features. The in-game checks under Open questions are still to do.

## Goal

While a song plays, the DJ's nameplate title shows the song's name and artist, through the
[Honorific](https://github.com/Caraxi/Honorific) plugin, and people synced to the DJ see it too. Stop, the end of the
queue, unticking the setting, logging out or unloading Cue-cumber gives the DJ's own Honorific title back. Off by
default (Settings > Honorific title): it changes what everyone around the DJ sees.

## How it works

- `HonorificIpc` (`PicklesPlayback/Honorific/`) wraps Honorific's IPC by label, as `PenumbraIpc` does Penumbra's: the
  subscribers are made in the constructor (no call into Honorific there), every call catches its own failure, and the
  `Ready` / `Disposing` handlers only set flags.
- `SongTitleText` turns a song into the title text (see "The text").
- `HonorificTitle` decides when to set or clear. `PlaybackController` ticks it once per framework update, after the
  emotes, with a `TitleFrame`: the setting, the engine's state, the song-start and redraw flags of that frame, and
  whether the character is present and the DJ logged in (`IGameState.LoggedIn`, new).
- The unload step "Honorific title" (`ShutdownSequence`, right after updates stop, before the Penumbra cleanup) clears
  the title Cue-cumber set and then always disposes `HonorificIpc` (`try`/`finally`).

## When the title changes

The title follows the queue's playing state, not what Penumbra has selected.

| Event | Title |
|---|---|
| A song's start redraw or swap (Play, Next, Prev, autoplay, a row's Play) | that song |
| The autoplay delay, or a switch waiting for its redraw | the previous song's (none after Play from stop) |
| Apply now's or a jump's redraw | the same title, sent again (logged at Debug) |
| Zone change (still logged in, character gone; the queue is Interrupted) | kept; sent again when the character is back |
| The character absent during a switch | the redraw is held; the new song is set when the character is back and it starts |
| Penumbra stopping (Interrupted, even mid-switch) | kept until Stop; a song that never started is never set |
| Logout | forgotten, no call (Honorific drops every IPC title at logout); after logging back in, one clear in case Honorific's 5 s cleanup missed a short logout; no title until the next song start |
| Honorific `Ready` (it loaded or reloaded) | sent again |
| Honorific `Disposing` | forgotten, no calls until `Ready` |
| Stop, the end of the queue, every song failing, a song ending with the window closed (the queue goes Idle) | cleared |
| The setting turned off / on | cleared / set at once |
| Show it above my name changed | sent again at once |
| Unload | cleared, unless Honorific is unloading too, or the character is absent or logged out (Honorific couldn't find it; the title stays until logout or Honorific reloads, logged at Debug) |

Calls are made only on a change or one of these triggers, never per frame, and only while the character is present
(Honorific resolves object 0 to nothing otherwise and does nothing): pending work waits for the character. A trigger
that arrives while no call can be made stays pending until a set is issued. A call that throws is logged at Debug and
not repeated for the same title until a trigger; a failed clear still forgets the title. `Honorific.ApiVersion` is
asked at the first update, on `Ready`, and when the setting is turned on, so a missing Honorific costs no call per
frame. Cue-cumber clears only after it has set (or tried to set) a title this session: with the setting off it never
calls Honorific's title functions.

Logging: one Info line when the title Cue-cumber sets changes, and one when it clears it; Debug for same-title
resends, the clear after logging back in, status changes and call failures; Info once when Honorific's API is
incompatible. Nothing at Warning or Error, nothing in chat.

## The text

The name the library shows (`ParsedSongName.Display`): `Title - Artist` from the song file's own `TITLE`/`ARTIST`
tags when it has them ([song-tags.md](song-tags.md)), else the base name (the editor's `Title - Artist` with BPM, key,
energy and length stripped). The text is taken when a song starts: a song already playing when its tags arrive keeps
its title until the next song. Then:

1. Control characters become spaces; format characters (bidi overrides and isolates, zero-width spaces, soft hyphens)
   are dropped, except the joiners (ZWJ for emoji, ZWNJ for Persian and Indic scripts), so an option name can't
   reorder or hide text on the nameplate other players see (checked by code point, so tag characters outside the BMP
   go too); whitespace runs become one space; trimmed; a dangling ` -` left by an empty artist goes. Empty means no
   title.
2. At most 32 UTF-16 units (Honorific's `MaxTitleLength`): used as is.
3. Longer, with an artist of at most 14 units after the last " - ": the part before it is cut to whole text elements
   within `32 − 3 − (3 + artist)` units, trailing spaces and dashes trimmed, then `...` and ` - Artist`
   (`Very Long Song Ti... - Artist`), if at least 4 text elements of the title are left.
4. Otherwise the end is cut: whole text elements within 29 units, trailing spaces and dashes trimmed, then `...`.
   Nothing kept means no title.
5. A result the sync servers would take for a URL loses the dots that make it one. The Mare-derived servers refuse all
   of a player's data ("Your data was not pushed: The usage of URLs the Honorific titles is prohibited") while the
   title, after NFKD, matches their `UrlRegex`: plain text without spaces that has a dot or comma before one to six
   letters or digits, so `P.I.M.P.` with no artist does. Initials close up (`PIMP`); otherwise each such dot or comma becomes a space
   (`Mr.Blue` is `Mr Blue`). Checked after the cut, which can itself leave such a text. The title scroller
   isn't affected and keeps the dots.

Cuts never split a surrogate pair, flag, ZWJ sequence or combining sequence (`StringInfo` text elements). The ellipsis
is three ASCII dots, not U+2026, because the nameplate font's glyph coverage isn't verified.

## The IPC contract

Copied from Honorific's `IpcProvider` (API 3.2, MIT):

| Label | Signature | Use |
|---|---|---|
| `Honorific.ApiVersion` | `Func<(uint, uint)>` | major 3 (any minor) is supported; another major turns the feature off quietly; a throw means missing |
| `Honorific.SetCharacterTitle` | `Action<int objectIndex, string titleDataJson>` | `(0, {"Title":"…","IsPrefix":false})` |
| `Honorific.ClearCharacterTitle` | `Action<int objectIndex>` | `(0)` |
| `Honorific.Ready` | event | it loaded: status again, title sent again |
| `Honorific.Disposing` | event | it is unloading: missing, title forgotten |

- The JSON is built by Newtonsoft from a two-field class, so quotes and backslashes in a name are escaped. Honorific
  defaults the other `TitleData` fields (no colour, not original).
- The object index is pinned to the provider's `int`. Honorific's own debug window subscribes with `uint`; whether
  Dalamud's call gate would convert that is unverified, so Cue-cumber matches the provider exactly.
- Honorific keeps IPC titles in memory, per EntityId, ahead of the player's own titles; clearing ours brings theirs
  back. An invalid title (over 32 units, a control character) is stored but skipped on display: hence the cleaning.
- `SetCharacterTitle(idx, "")` acts as a clear; Cue-cumber uses `ClearCharacterTitle`.
- For about 1 s after it loads, Honorific shows only original titles (`runTime < 1000`), so a title sent on `Ready`
  shows about a second later.
- Its 5 s cleanup clears every IPC title while logged out and drops titles of characters no longer in the object table.
- It announces the local player's title to sync plugins (`LocalCharacterTitleChanged`), rate limited to about one per
  5 s with a burst of 5; the limiter reschedules, so the last title wins. Same-title resends announce nothing
  (`TitleData.Equals` compares values).
- The unload clear relies on Dalamud disposing plugins on the framework thread, as the Penumbra unload calls already do.
  If it doesn't, the call throws, is logged at Debug, and `HonorificIpc` is still disposed.

## Decisions

- Off by default: outward-facing, shared with sync peers, and it hides the DJ's own Honorific title.
- A fixed format, no user format string or colour: 32 characters leave little room, and each would need settings,
  validation and translations.
- The title follows the queue: set only on the song-start frame. `PlaybackEngine.Attempt` sets `CurrentSong` before the
  redraw and Penumbra stopping can interrupt a switch, so reading `CurrentSong` while switching or interrupted could
  show a song that never played.
- Kept while Interrupted: a zone change interrupts the queue, not the song, and the requirement is to re-apply after it.
- Logout ends it: the DJ may log back in on another character, with another collection.
- No ownership check: `GetCharacterTitle` returns the effective title, the player's own included, so it can't tell
  whose title is on. A title another plugin set on index 0 is replaced while ours is on and isn't restored (README
  Limits). The one clear after logging back in could, rarely, remove such a title on the new character.
- No periodic resend: a drop Honorific makes without an event Cue-cumber sees (say, another plugin clearing index 0)
  lasts until the next song start or redraw.

## Open questions (in game, UNVERIFIED)

- The nameplate shows the title below the name, and above it with Show it above my name.
- The DJ's own Honorific title comes back after Stop, the end of the queue and unticking the setting.
- People synced to the DJ see the title, see it change at the next song, and see it clear.
- The `...` renders well, and how Honorific's 《》 quotes look around a long title.
