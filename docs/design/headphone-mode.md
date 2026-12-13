# Headphone mode: hear a library song without performing it

The play button at the start of each library song plays that song on the PC's own audio output, for the DJ alone to
hear. It is the one place Cue-cumber decodes audio itself (the waveform doesn't: see [waveform.md](waveform.md)).

## What it never touches

The preview never reaches the queue, the playback engine or Penumbra. A song performed through the queue keeps
playing, synced players hear nothing new, and no option, temporary setting or redraw changes. The code under
`PicklesPlayback/Preview/` references no playback or Penumbra type, and the view model's only edit is the saved
volume (`EditCommand.SetPreviewVolume`); tests pin both.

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

## UI

- A Play/Stop icon button at the start of the song's name cell, drawn over the row's Selectable (`AllowItemOverlap`).
  While the mouse is over it, the row's own click, drag, menu and tooltip don't happen.
- A line under the songs: what is playing, loading or why it failed, a volume slider (0–100, 50 by default, saved
  on release), and a stop button.
- Closing the window or entering the mini player stops the preview.

## Limits

No device choice (Windows' default output), no pause or seek, plays once. Log lines name no song or path.
