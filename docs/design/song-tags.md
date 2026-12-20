# Song titles and artists from the song file's own tags

The Pickles Playlist Editor writes clean `TITLE`, `ARTIST` and `ALBUM` Vorbis comments into every song it imports, and
into existing songs through "Rename from tags… → save tags into the songs". Cue-cumber shows a song's title and artist
from those tags. A song without them shows what it always did: its option name split at ` - `. The tags are display
data only. A song is still known by (mod, group, option name), so saved queues, cues, energy overrides and Penumbra
switching don't change.

## What the editor writes (the contract)

- **Where:** an editor-made SCD holds one Ogg Vorbis stream (extradata layout A: `EncodeMode` 0, no XOR,
  `VorbisHeaderSize` 0). The tags are in the Vorbis comment header, the stream's second packet.
- **Keys:** `TITLE`, `ARTIST`, `ALBUM`, upper case; Cue-cumber matches any case. Values are UTF-8, NFC, trimmed, with no
  control characters. Several artists are joined with ", ". `TITLE` can come without `ARTIST`.
- **Order:** the editor keeps the comments already there (`ENCODER`, `LoopStart`/`LoopEnd`, cover art, source tags on
  older imports) and appends its own after them. So a file with cover art has its tags past the picture.
- **Others:** files from other tools, ADPCM SCDs, files with several streams and imports from before June 2026 may
  have no tags or any tags. Every value is untrusted display text.

## Which file

The song's file is found the way seeking and the waveform find it: `SongSource.PickSource` (the source of
`sound/bpmloop.scd`, else of the first `.scd` game path), resolved with `SongSource.TryResolve` (inside the mod folder,
no junction or symlink on the way). A source that fails these rules has no tags.

## The reader (`VorbisCommentReader`)

A small, pure reader, ported from the editor's `VorbisComments`; not NVorbis, which cuts a value at a later "=".

1. **The Ogg stream:** `OggS` at the start is a plain Ogg. `SEDBSSCF` is an SCD: `ScdEntry.TryLocateOgg` runs the same
   header, entry, codec, XOR and layout checks as seeking, on as much of the file as was read, and either gives where
   the Ogg starts or how many bytes it needs. Multi-entry, ADPCM, XOR-encrypted and unknown-layout SCDs have no tags.
2. **The comment packet:** the first page's serial is the stream; pages of other serials are skipped. Packet 1 is
   followed across pages by its lacing values (it may end on a 0 lacing value that opens the next page). Its pieces
   are recorded, not copied, until it is complete; then it is parsed in place (one page) or joined once.
3. **The comments:** `0x03 "vorbis"`, the vendor, the count, then `length + "KEY=value"` entries split at the first
   `=`. An entry with no `=` or an empty key is skipped. The first `TITLE` and the first `ARTIST` win. Keys are compared
   on their raw bytes, so a picture is never decoded.

Caps, so a bad file costs little and never throws:

| What | Cap | Past it |
|---|---|---|
| comment packet | 1 MB | over the cap: no tags |
| comment count | 1,000 | no tags (nothing is allocated from the count) |
| each length (vendor, entry) | what is left of the packet | no tags |
| a value decoded | 800 bytes, cut back to a UTF-8 boundary (at most 3 bytes back) | the rest is ignored |
| bytes read from the file | the Ogg start + 1 MB + one page (65,307), and 2 MB in all | over the cap: no tags |

Any check that misses is caught (`ArgumentException`, `IndexOutOfRangeException`, `OverflowException`): no tags.

## Reading the files (`SongTagFile`)

One pooled buffer per file. The first read is 64 KB; when the data runs out before the comment packet ends, the reader
says how far the page it has already seen goes, and the file is read on to there (at least 64 KB more each step), never
past its end or the cap. A file with cover art before its tags costs about its comment header. Only the bytes read are
handed to the reader, never the rest of the pooled buffer. The handle shares write and delete, so the editor's saves are
never blocked.

## The pass (`SongTagStore`)

- **When:** after each library scan is applied, a pass over every song file of the new library runs in the background
  (`Task.Run`). It never runs on the framework thread. One pass at a time: a newer request cancels the running pass,
  which then publishes nothing, and starts when it has stopped.
- **Cache:** in memory only, by full path, size and last write, with the tags and how the read ended. An unchanged file
  is never read again; the editor writes a temp file and moves it in, so a save always changes the last write. Entries
  for files no longer in the library are dropped. Nothing is ever written to disk.
- **IO errors** (a file locked while the editor saves it, a sharing violation): the file keeps the tags it had, and no
  new size or last write is kept, so the next pass reads it again.
- **A missing file:** no tags.
- **Log:** one Debug line per finished pass, counts only, never a path, a name or a tag:
  `[Pickles] Song tags: N files, N tagged, N read, N reused, N without tags, N over the size cap, N needed a longer read, N read errors.`
- **Unload:** `CancelScan` cancels the pass and returns its task for the bounded unload wait; after that no pass starts.

The cache is not kept between sessions, so on every plugin load the library first shows the option names, then the tags
a moment later (a library sorted by Name or Artist re-sorts once then). Later refreshes start from the last tags. Edits
to `.scd` files alone don't trigger a refresh (the mod watcher follows `.json` files); they show after the next one
(the editor's Penumbra reload, a group file change, or Rescan).

## Display

`ParsedSongName.Tags` holds a song's tags, cleaned once when read (`SongTags.From`): control characters become spaces;
format characters (bidi embeddings, overrides and isolates, zero-width spaces, BOM, tag characters) go, except ZWJ and
ZWNJ; whitespace runs become one space; trimmed; NFC; at most 200 UTF-16 units without splitting a text element. A
`TITLE` that is empty after cleaning, or shows nothing (only joiners, combining marks on nothing, Hangul fillers, the
Braille blank, U+FFFC or private-use characters), means no tags; an `ARTIST` that shows nothing is left out.

| | Tags | No tags |
|---|---|---|
| `Primary` (title) | `TITLE` | first ` - ` part |
| `Rest` (artist line) | `ARTIST`, or "" | the other ` - ` parts |
| `Display` (one line) | `Title - Artist`, or the title | the base name |
| `Base` | the option name's base, always | |
| BPM, key, energy, length | from the option name, always | |

What follows them: Now Playing (full and mini), queue rows and their drag card, Up next, the cue panel, the song list
and its drag label, the headphone-preview label, sort by Name and Artist, and search (Name matches the base name, the tag
title or the tag artist; Artist matches any ` - ` part or the tag artist). The queue row's tooltip keeps the option name,
so two options that use the same file stay apart. The Honorific title and the title scroller use `Display`.

**Mid-song.** When tags arrive while a song plays, Now Playing shows them at once, through a display copy of the playing
song in the controller's snapshot (the same instance frame to frame; when a rename means the library can't find the
song any more, the last copy shown stays). The engine's song is never swapped, so nothing is switched or redrawn, and
the Honorific title and the scroller keep their text until the next song starts.

**ImGui.** Tag text is never a format string: Dalamud's `ImGui.Text`, `TextColored` and `SetTooltip` take it unformatted
(a test checks the bindings), so a `%` shows as it is. `##` in a selectable label is kept visible by `LibraryViewModel.Label`.
