# Song waveform files: format and location

The Pickles Playlist Editor writes a small loudness envelope for every song in its DJ mod. Cue-cumber draws its
waveform from them. Any other player can read the same files: they hold only numbers, are keyed by the song file's
content, and never need the editor or Cue-cumber running.

This page is for people writing a reader. The full contract between the editor and Cue-cumber, including the writer's
rules, is [design/waveform.md](design/waveform.md). Format version 1.

## Where the files are

```
<Documents>\Pickles Playlist Editor\waveforms\<hash>.json
```

- `<Documents>` is the Windows user's Documents folder: in .NET,
  `Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)`. It follows OneDrive or a moved Documents
  folder, so don't build it from `%USERPROFILE%`.
- `<hash>` is the SHA-256 of the song's `.scd` file, its exact bytes on disk, as 64 lowercase hex characters.
- The folder may not exist yet, and a song may have no file yet (the editor hasn't reached it, or couldn't decode it).
  Treat both as "no waveform".

Because the key is the file's content, the same song has the same file wherever it is installed, under any name or
path. A replaced or re-encoded song has a different hash, so it never shows another version's waveform.

## Which `.scd` to hash

A song is a Penumbra mod option whose `Files` map points game paths at files in the mod folder. If the option maps
several `.scd` game paths, the song's file is:

1. the file mapped to `sound/bpmloop.scd`, if the option maps it;
2. otherwise, the file mapped to the `.scd` game path that comes first in ordinal order.

Details, so every reader picks the same file:

- Compare game paths lower-cased (invariant culture), ordinally, exactly as written: no separator changes
  (`sound\bpmloop.scd` is not `sound/bpmloop.scd`).
- Only entries whose value is a non-empty string count; ignore the rest as if they weren't there.
- If two keys lower-case to the same game path (`Sound/BpmLoop.scd` and `sound/bpmloop.scd`), the one whose original
  key comes first ordinally wins (`Sound/BpmLoop.scd`).
- The value is a path relative to the mod folder. Hash that file as it is on disk.

If you play the `.scd` from somewhere else (a download, an extracted copy), hash the same bytes the mod folder has, or
the hash won't match.

## The file

UTF-8 JSON, one object:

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
| `version` | `1`. A breaking change gets a new number: ignore a file whose version you don't know. |
| `sampleRate` | The decoded audio's sample rate in Hz. |
| `frames` | The decoded audio's length in sample frames (one sample per channel). `frames / sampleRate` is the length in seconds. |
| `peak` | Per bucket: the largest absolute sample over every channel and frame in it. |
| `rms` | Per bucket: the root mean square of every sample (all channels) in it. |

- Both arrays have the same length, `N` buckets. The editor writes 1024; accept other lengths (Cue-cumber accepts
  16–8192).
- Values are integers 0–255: linear amplitude (full scale 1.0) times 255, rounded. They aren't normalised per song,
  so a quiet song has small numbers. Scale for display yourself (Cue-cumber divides by the song's largest peak, but by
  at least 64, so a near-silent song isn't blown up).
- Bucket `i` covers frames `floor(i·F/N)` up to, not including, `floor((i+1)·F/N)`, where `F` is `frames`. The audio
  is decoded once from start to end: loop points are ignored.
- Ignore properties you don't know; later versions may add some.

## Reading it safely

The files come from another program, so validate before you draw:

- Cap the read size (Cue-cumber refuses anything over 64 KiB; a 1024-bucket file is about 10 KB).
- Check `format` and `version` exactly, `sampleRate > 0`, `frames > 0`, both arrays the same length and in range, and
  every item an integer 0–255. Anything else means no waveform.
- Skip a leading UTF-8 BOM if one is there (the editor writes none).
- Read the whole file and close it before parsing, and open it with read/write/delete sharing. The editor replaces
  files atomically (write a temp file, then move it over), and that move fails while a reader holds the file open.
- If a song has no file yet, check again later rather than every frame: Cue-cumber looks again every 5 seconds while
  the song plays.

## Drawing it

Map by time, not by index. The point at time `t` seconds is bucket `floor(t / (frames / sampleRate) · N)`, clamped
to `N − 1`. If your player's idea of the song length differs (Cue-cumber uses the length in the option's name), draw
nothing past the envelope's end. When a column covers several buckets, draw their maximum, so a short loud moment is
never skipped.

## Example (C#)

```csharp
using System.Security.Cryptography;
using System.Text.Json;

static (int SampleRate, long Frames, byte[] Peak, byte[] Rms)? ReadWaveform(string scdPath)
{
    string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(scdPath)));
    string json = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                               "Pickles Playlist Editor", "waveforms", hash + ".json");
    byte[] raw;
    try
    {
        using var fs = new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > 64 * 1024) return null;
        raw = new byte[fs.Length];
        fs.ReadExactly(raw);
    }
    catch (IOException) { return null; }   // no file yet, or being replaced: try again later

    try
    {
        using var doc = JsonDocument.Parse(raw.AsMemory(raw.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0));
        var o = doc.RootElement;
        if (o.ValueKind != JsonValueKind.Object
            || !o.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != "pickles-waveform"
            || !o.TryGetProperty("version", out var v) || !v.TryGetInt32(out int version) || version != 1
            || !o.TryGetProperty("sampleRate", out var sr) || !sr.TryGetInt32(out int sampleRate) || sampleRate <= 0
            || !o.TryGetProperty("frames", out var fr) || !fr.TryGetInt64(out long frames) || frames <= 0
            || !o.TryGetProperty("peak", out var pk) || pk.ValueKind != JsonValueKind.Array
            || !o.TryGetProperty("rms", out var rm) || rm.ValueKind != JsonValueKind.Array
            || pk.GetArrayLength() != rm.GetArrayLength() || pk.GetArrayLength() is < 16 or > 8192)
            return null;
        byte[] Bytes(JsonElement a) => a.EnumerateArray()
            .Select(e => e.TryGetInt32(out int x) && x is >= 0 and <= 255 ? (byte)x : throw new FormatException()).ToArray();
        return (sampleRate, frames, Bytes(pk), Bytes(rm));
    }
    catch (Exception e) when (e is JsonException or FormatException) { return null; }
}
```

Hash on a background thread, and cache the hash per file (path, size, last write time) so an unchanged song isn't
hashed again: song files can be tens of megabytes.
