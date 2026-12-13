# Song waveform: the editor writes it, the plugin draws it

Cue-cumber draws the playing song's waveform in place of its progress bar. It never decodes audio for the waveform (only
headphone mode decodes a song, to play it; see [headphone-mode.md](headphone-mode.md)): the Pickles
Playlist Editor, which already decodes every song for its stats pass (BPM, key, energy), also writes a small loudness
envelope per song to a shared folder. The plugin reads it. A song with no envelope file shows the plain bar, with no
fallback estimate.

This document is the contract between the two. Version 1. For another player that wants to read the files, the
short version is [../waveform-format.md](../waveform-format.md).

## Where

```
<Documents>\Pickles Playlist Editor\waveforms\<hash>.json
```

- `<Documents>` is `Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)`, on both sides (the folder the
  editor's other caches already use). The plugin runs in the game under the same Windows user.
- `<hash>` is the SHA-256 of the song's `.scd` file, the exact bytes on disk, as 64 lowercase hex characters.
  Keying by content means no path matching between the two programs (different mod roots, case, separators), a
  renamed or moved song keeps its waveform, and a replaced or re-encoded song can never show the old one.
- The file holds no path, file name, song name or user data, only the numbers below.

## Format

UTF-8 JSON (no BOM), one object:

```json
{
  "format": "pickles-waveform",
  "version": 1,
  "sampleRate": 44100,
  "frames": 10584000,
  "peak": [0, 12, 87, ...],
  "rms":  [0, 4, 31, ...]
}
```

| Field | Meaning |
|---|---|
| `format` | Always `"pickles-waveform"`. |
| `version` | `1`. A breaking change gets a new number. Readers ignore a file whose version they don't know. |
| `sampleRate` | The decoded stream's sample rate in Hz (> 0). |
| `frames` | The decoded stream's length in sample frames (one frame = one sample per channel), > 0. `frames / sampleRate` is the song's length in seconds. |
| `peak` | Per bucket: the largest absolute sample value over every channel and frame in the bucket. |
| `rms` | Per bucket: the square root of the mean of the squares of every sample (all channels) in the bucket. |

Both arrays hold integers 0–255: the linear amplitude (full scale 1.0) times 255, rounded, clamped to 0–255. No
per-song normalisation: the reader scales for display.

Buckets split the stream evenly from its first frame to its last: with `N` buckets and `F` frames, bucket `i` covers
frames `floor(i·F/N)` up to, not including, `floor((i+1)·F/N)`.

## The writer (Pickles Playlist Editor)

- **What is decoded:** the whole stream of the song's first audio entry, start to end, played once (loop points
  ignored, never repeated), the same entry and extraction the energy pass uses (`ScdOggExtractor`: Vorbis as stored,
  MS-ADPCM transcoded). The energy pass itself measures only the song's body (`EnergyBody.Window`); the envelope needs
  every frame.
- **Buckets:** write exactly `N = 1024`. A stream with fewer than 1024 frames gets no file.
- **When:** every song in the DJ mod gets a file, with no user action beyond what already runs the stats pass. The
  background stats pass writes it alongside energy, and also fills in songs whose energy is already cached but which
  have no envelope file for their current hash (existing libraries are back-filled). Importing a song also writes
  its envelope, next to the energy measurement import already does, so a new song doesn't wait for the next pass. A
  song replaced or re-encoded gets a new file the next time the pass reaches it.
- **Which file:** an option can map several `.scd` game paths. The song's file is the source of `sound/bpmloop.scd`
  when the option maps it, otherwise the source of the ordinally first `.scd` game path (lower-cased, ordinal
  comparison). Files keys are case-sensitive, so two keys can lower-case to the same game path (`Sound/BpmLoop.scd`
  and `sound/bpmloop.scd`): the one whose original key is ordinally first wins (`Sound/BpmLoop.scd` here), for
  `sound/bpmloop.scd` and for every other `.scd` game path alike. Only entries whose value is a non-empty string take
  part: an empty or non-string entry is ignored, as if the option didn't map that key. The reader uses the same rule. If the editor's own pick (its baseline key) is a different file, it
  writes an envelope for that file too; the extra file is harmless.
- **Hash:** of the `.scd` exactly as it sits in the DJ mod folder: the file the option's Files map points at, which is
  the file the plugin hashes. Never of an editor-side source, download or temp copy whose bytes can differ (a re-mux or
  a loop-point rewrite would leave the song without a waveform forever). If the editor rewrites that file, the old
  hash no longer matches and the next pass writes a new envelope. Read the file once, hash those bytes and decode from
  them (or the same temp copy), so a file that changes during analysis can't get an envelope of other audio under its
  hash.
- **Atomic writes:** write `<hash>.json.tmp-<random>` in the same folder, then move it over `<hash>.json` (overwrite).
  A reader must never see a half-written file. Delete the temp file if anything fails.
- **No pruning in version 1.** The plugin plays songs from every song mod, while the editor's library is the one
  selected DJ mod, so a file that matches no song in that mod may still belong to another mod's song. Files are about
  10 KB each; never delete them. (A later version can add age-based pruning.)
- **Failures** (unsupported codec, decode error, a stream under 1024 frames, cancelled pass): write nothing for that
  song, log the file name and error type only (no full path), and go on. A cancelled pass must not store a partial
  envelope. A song that failed need not be retried in the same editor session; it is tried again in the next one.
- **Scope:** no new setting and no new UI. Stay out of `Settings.cs`, `AppStrings.cs`, the `Resources.resw` files and
  `MainWindow.xaml`; the proper-stems branch is changing those.
- **Tests** (`devtools/ScdAudioTests`): bucket boundaries and quantisation on a synthetic signal (silence → 0, a
  full-scale square wave → peak 255, rms 255; a sine at amplitude 0.5 → peak 128, rms 90), Vorbis and ADPCM fixtures
  end to end, the file name being the SHA-256 of the input bytes, the JSON shape against this document, back-fill of a
  song with cached energy and no envelope, the temp-then-move write, no file ever deleted, and no
  file after a cancelled analysis.

## The reader (Cue-cumber)

- Finds the song's source `.scd` the way seeking does (`SeekFileStore`): from the option's Files map, strictly inside
  the mod folder, no junctions or symlinks, at most 64 MB. With several `.scd` game paths, it picks the file by the
  writer's "Which file" rule: `sound/bpmloop.scd` if mapped, else the ordinally first.
- Hashes it off the UI thread, caches the hash in memory per file (path, size, last write time), and reads
  `waveforms\<hash>.json`.
- Treats the file as untrusted: at most 64 KiB; `format` and `version` must match exactly; `sampleRate` and `frames`
  positive; `peak` and `rms` the same length, between 16 and 8192 entries, each an integer 0–255. Unknown extra
  properties are ignored. Anything else means no waveform for that song.
- While the playing song has no file, it checks again every few seconds (the editor may be running its pass right now),
  never on the UI thread and never by re-hashing an unchanged file.
- Maps by time, not by index: the bar's length comes from the option name's `(hh:mm:ss)`, the envelope's from
  `frames / sampleRate`. The point at time `t` draws the bucket at `t / envelopeLength · N`. Past the envelope's end,
  nothing is drawn.

### Reader notes (Cue-cumber's choices within the contract)

- **Rechecks:** every 5 s while the playing song has no usable envelope (no folder yet, no file, a read error, an
  invalid file, a file that changed while it was hashed), and only while the full window draws the song. An unusable
  source (outside the mod folder, behind a link, over 64 MB) or a song with no `.scd` is not rechecked. An envelope
  found is kept for the rest of that request; the next song that plays is looked up afresh.
- **Columns:** the strip draws one column per 2 px. A column covering `[t0, t1)` of the bar's length draws the max peak
  and max RMS of buckets `floor(t0/E·N)` through `max(that, ceil(t1/E·N)−1)` (clamped to `N−1`; `E` is
  `frames / sampleRate`), so a narrow column draws the bucket at its start and a wide one never skips a loud bucket.
- **Scale:** values are drawn as value / max(the song's max peak, 64): each song fills the strip, and a near-silent
  song isn't blown up.
- **Leniency:** the 64 KiB cap counts the raw file, a leading BOM included; a BOM is then skipped (the writer writes
  none). Comments and trailing commas are refused; `version`, `sampleRate` and every array item must be JSON integers
  (`1.0` and `"1"` are refused); property names are case-sensitive.
- **Keys:** game paths are compared exactly as written in Files, lower-cased, with no separator normalisation (a
  `sound\bpmloop.scd` key is a different game path from `sound/bpmloop.scd`).
- **Handles:** the `.scd` is held open only for its hash, and the JSON is read whole and closed before it's parsed,
  both with read/write/delete sharing: the editor's in-place writes never fail on us, and its atomic replace (which
  fails while any reader holds the file, editor issue #77) has only those moments to collide with.
