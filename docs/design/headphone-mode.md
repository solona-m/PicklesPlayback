# Headphone mode: hear a library or queued song without performing it

The play button at the start of each library song, and the headphones button at the start of each queued song, play
that song on the PC's own audio output, for the DJ alone to hear. There is one preview, whichever row started it. It
is the one place Cue-cumber decodes audio itself (the waveform doesn't: see [waveform.md](waveform.md)).

## What it never touches

The preview never reaches the queue, the playback engine or Penumbra. A song performed through the queue keeps
playing, synced players hear nothing new, and no option, temporary setting or redraw changes. The code under
`PicklesPlayback/Preview/` references no playback or Penumbra type, and the view model's only edit is the saved
volume (`EditCommand.SetPreviewVolume`); tests pin both.

The one game setting it changes is the music mute: the BGM flag `/bgm` toggles (`IsSndBgm` in the game's System
config, true = muted, as working plugins use it). This is headphone mode's first write to persisted game state (the game
saves that flag with its config). It is there because the DJ asked for /bgm, which is itself persistent, and only
Cue-cumber's own mute is ever undone. See "The game's music" below.

"Not broadcast" means not to other players. Anything capturing the PC's sound (stream, screen share, recording)
captures the preview with the game, since it plays on the same output.

## How a song plays

1. `PreviewSource.Read` picks the song's SCD as the waveform and seek code do, checks it resolves inside the mod
   folder, refuses files over `SongSource.MaxBytes`, and reads it on a background thread.
2. `ScdEntry.TryFindOgg` finds the embedded Ogg Vorbis stream (both extradata layouts carry the Ogg header pages,
   so it decodes standalone). Other codecs and encrypted files are refused with a reason.
3. `NAudioPreviewAudio` decodes it with NVorbis and plays it through NAudio's `WaveOutEvent` on the default output
   device, with a volume stage in front.

`SongPreview` runs one job at a time (as `WaveformStore` does). A newer press retires older results; a sound that
arrives late is disposed. Sounds are muted at once and closed off the UI thread, because closing a device can block.
At unload `ShutdownSequence` runs the step "headphone preview" right after updates stop: it closes the sound and
waits up to two seconds for any other close.

## The game's music

While a song plays, `GameMusicGuard` holds the game's music muted:

- **Hold** (when a song starts playing, just before its sound plays): read the flag. Already muted: it's the DJ's, so
  take no claim and write nothing. Otherwise write muted and claim it.
- **Watch** (each update while held): a read showing the music on means the DJ (or the settings window, or another
  plugin) turned it back on. The claim is dropped: no re-mute for the rest of that hold, and nothing written at the end,
  even if they muted it again.
- **Release**: not claimed, no read and no write. Claimed: write unmuted unless a read shows it's already on.
- **When:** `SongPreview` applies one rule from a `finally` after every `Toggle`, `Stop` and `Update` (early returns
  included): Playing → hold, Idle or Failed → release, Loading → as it was, so a switch keeps the music down while the
  next song loads, and a failed switch brings it back on the frame the failure shows. `Dispose` releases first, before
  anything waits on the device.
- **Threading:** every call runs on the game's main thread (the UI draw and the framework update both do).
  `Interop/GameMusic.cs` writes inline there. Off it, an unmute is queued with `RunOnFrameworkThread` (a restore is never
  lost) and a mute is refused, so a late mute can't land after the claim is gone. Building it only captures lambdas, so
  plugin load never touches `IGameConfig` (its sections block until Dalamud's first framework tick).
- **`Tick`:** `Plugin.OnUpdate` calls `SongPreview.Tick()` each framework update, so a song's end is noticed, and the
  music comes back, while the window is collapsed or the UI hidden.
  `Tick` can start a sound while the window isn't drawn: a job that finishes then starts playing at once, and mutes
  the music, without waiting for the window.
- Log lines go to the Dalamud log only, with no song or path. A failed restore warns there to type /bgm.

## UI

- A Play/Stop icon button at the start of the song's name cell, drawn over the row's Selectable (`AllowItemOverlap`).
  While the mouse is over it, the row's own click, drag, menu and tooltip don't happen.
- A headphones button at the start of each queue row's Song cell (Stop on every row of the song loading or playing).
  - Headphones, not a triangle: the row already ends in a triangle, "Play this now", that performs the song to everyone.
  - It sits beside the row's Selectable, which covers only that cell, so a press never reaches the row's click,
    double-click, drag or menu. It is drawn last in the cell, because the code before it reads the Selectable as the last
    item. A reorder drag over it still targets the row.
  - ImGui allows a few pixels between the two clicks of a double-click, so one begun on the button could end on the name
    and perform the song. The row ignores a double-click within the double-click time of a click on the button.
  - When the Song cell can't fit it and two button widths of name (`QueueButtonFits`), the row is drawn without it.
  - `QueueRow.Song` carries the library's song, so drawing looks nothing up. A row without one has a disabled button
    whose tooltip says why.
  - The preview isn't tied to the queue entry: moving, removing or clearing entries doesn't stop it.
  - The Dances & VFX panel can cover the line below. The preview plays on, the row's button stops it, and after a failure
    the row's tooltip gives the reason. (In a cell too narrow for the button, collapse the panel to reach the line.)
- A line under the songs: what is playing, loading or why it failed, a volume slider (0–100, 50 by default, saved
  on release), and a stop button.
- Closing the window or entering the mini player stops the preview.

## Limits

No device choice (Windows' default output), no pause, plays once (the bar under the line jumps). Log lines name no song or path.

- If the game closes or crashes while a song plays, or the game's System Configuration window was open during it (its
  OK or Apply may write the mute back), the music may stay muted: type /bgm. Nothing is detected on the next load: a
  leftover can't be told apart from the DJ's own mute.
- /bgm (so this) also silences the performed queue song (`sound/bpmloop.scd`, played by the dance's VFX) on the DJ's own
  PC: it plays through the game's music channel (measured in game with the QA harness, 2026-12-22). Others still hear it.
