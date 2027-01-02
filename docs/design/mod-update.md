# DJ mod updates

## Goal

Pickles changes her DJ mod often. Players shouldn't download the whole pack again for each change, and the changes
they made themselves (songs, dances and pictures added with the Playlist Editor, menu choices) must survive. Cue-cumber
finds the installed DJ mod, downloads only the files that changed and applies them when no song is playing.

## Release format (schema 1)

Pickles' release tool (`tools/v6-split/v6split.py release` in her private repo) writes a content-addressed tree:

- `objects/<aa>/<sha256>`: every file once, meta.json included. Never overwritten.
- `releases/<seq>.json`: one manifest per release: seq, version, identifier, notes, the meta.json object, and every
  file as `{path, sha256, size}`. Immutable.
- `channel.json`: the list of releases (seq, version, manifest, the manifest's sha256) and `latest`. Uploaded last;
  pointing `latest` at an older seq rolls players back.

A release can also have update packs, so that thousands of small files don't cost a request each (the site has a daily
limit on requests). They are optional: without them everything is fetched from `objects/`, which must stay complete.

- `packs/<seq>/<sha256>.pack.gz`: one gzip member; inside, the contents of several files one after another, nothing
  between them. At most 65 MiB, 64 MiB unpacked. Never changed once published.
- `packs/<seq>/index.json` (at most 1 MiB): `schema` 1, `kind` `pickles-update-packs`, `codec` `gzip-concat-v1`,
  `identifier`, `seq`, `version`, `manifestSha256`, `fromSeq`, `fromManifestSha256` (an older release in the channel) and
  `packs`, each with `sha256`, `size`, `rawSize`, `count` and `ranges`: `[start, count]` pairs into the manifest's
  `files`, in the pack's order. No content may be listed twice in the whole index.
- Publish the packs as `application/octet-stream` without `Content-Encoding`, check them, then the index, then
  `channel.json`. Deleting the index switches the packs off.
- A pack may hold any file of its release. Files that changed in recent earlier releases belong in there too, in packs of
  their own: a player who skipped a release would otherwise fetch those one by one.

Pickles' V6 mod needs no setup: Cue-cumber has its public channel built in (`UpdateFormats.BuiltInChannels`,
`https://pickledj.download/v6/update/channel.json`, keyed by the mod's meta.json Identifier). A `pickles-update.json`
(`schema`, `identifier`, `channel`) in the mod root overrides it, for test or unlisted
channels; those links are never shown or logged. While the built-in channel can't be
reached (not online yet), the copy shows as not set up rather than a warning, and is checked again every 6 hours.

## Check (background)

1. Enrol, first source that finds a mod wins: every mod with a pointer whose identifier matches its meta.json; else
   every mod whose meta.json Identifier is in the built-in
   table (any letter case). Several copies: the player picks one. Switching a copy between a test channel and the
   built-in one keeps its install state: reinstall the full pack when you switch.
2. Read the channel and every manifest (cached by sha). The base is the release last installed; on a first run it's
   the release whose files best match the disk (`BaseMatcher`), or nothing (reinstall message). A copy whose Version is
   another published release's was installed again from a full pack: the remembered release is dropped and the copy is
   matched like on a first run (else every older menu would count as the player's edit and stay). Two builds published under the same Version can't be told apart this
   way, so every release needs its own Version, and the channel must keep listing old releases.
3. Three-way merge of meta.json (`MetaMerge`): base, the player's copy, the new release. Groups and options match by
   Id (Id-less items are the player's). The player wins conflicts, what they deleted stays deleted, name clashes
   rename Pickles' item `Name (version)`. DefaultSettings follow option Ids.
4. Plan files (`FilePlanner`): a file is unmodified when its sha matches any published version of its path. Only
   unmodified files are replaced or deleted; the player's files are kept and listed. Missing files are written only
   when the merged meta uses them or they're new. Kept pictures near changed files raise a "redo your picture" line.
5. Check free space on both volumes, download the missing objects (verified, up to 16 at a time), stage `.cu-new` copies
   next to the targets (verified again) and the merged meta.json. An object the site is too busy for (429, 503) is tried
   again for up to 110 s; any other failure stops the rest. Finished objects are kept for the next check.
   Before that, `PackFetcher` fills the store from the release's update packs when at least 16 objects are missing:
   - A pack is used when it is smaller than the missing files in it, each request counted as 64 KiB. Which release is
     installed doesn't matter, only what is missing. Every file is checked against the manifest before it is stored.
   - A broken-off download is tried once more. A missing or bad index or pack is skipped (two bad packs end it), and the
     rest comes from `objects/`.
   - Packs that stay busy fail the check instead: falling back would send thousands of requests to a busy site. After two
     such checks in a row that brought nothing, the next goes without packs. A store that can't be written also fails the
     check, as it does for single files.

### Booth pictures (ADR 0004)

Between 4 and 5, for every changed `.avfx` the release has (`Booth/`):

1. `BoothRebaser.Select` sorts them without the network: a stored verdict (`booth.json`), the editor's record, whether the
   file names an atlas of the editor's that the menus use and that is there, and whether any release changed the file.
2. `BoothRebaser.Run` gets the published files (object store, the editor's clean copies, then a download), proves the
   edit, makes it on the target release's file and stores the result as an object. Old files it fetched are dropped again.
3. The files are planned again with the results: moved booths are written, booths that are right already are neither
   written nor listed as kept.

The object store is locked only when there is something to repair or install, and then until the staging is done. Older
files fetched for the proof are hidden from everyone else in the store until they are dropped.

Verdicts hold for the same file, target, published versions and editor record. Files whose stock couldn't be had, and those left
after three that nothing explains, are tried again after 7 days. When there is no release to install, a network or
disk space problem shows as the check's own failure and is retried; otherwise the release goes ahead without the repair.
The release is recorded before any repair, so effects can be added while one waits.

With automatic updates off, a staged repair waits for *Update now* like a staged update, and a newer release isn't
noticed until then.

### Old wings (ADR 0005)

Last, and only when nothing else is to be done (`Wings/`):

1. `OldWingsStep.Look` finds the player's dances with the old wing event. Settings and one chat line per set of dances
   show them. When it can't read a file, the last offer stays.
2. Dances the player clicked to change, with every file as it was then, go to `OldWingsStep.Make`: it keeps the originals in
   `old-dances/` and puts the new files in the object store. They are staged with `meta.json` as it is.

A removal applies like an update, but doesn't wait for **Update now** and leaves the release's record and open notice alone.
Three failed applies end the approval; the offer stays. After a release or booth repair, a mod with dances of the player's is
checked again right away (at most twice in a row), which also picks up a click that had to wait.

## Apply (framework thread)

Waits while a song plays, the Playlist Editor runs, Penumbra is unavailable, or another plugin holds a temporary
setting on the mod (after 24 h or 10 checks Settings offers *Update now*, which clears it). Then:

1. Re-check the plan without the hash cache; anything changed → plan again.
2. Re-check the gate, then read the editor's `state.json` again; a row that isn't as planned → plan again. Then swap:
   `state.json` when booths with a record are moved (copied, then replaced in one move), and rename-only (`target → .cu-old`, `.cu-new → target`), journaled with
   pre/post sha. meta.json goes last and is never away: it is copied to `.cu-old`, checked, and replaced in one move, and an undo
   replaces it the same way. A file locked through three tries rolls everything back.
3. Reload the mod; Penumbra may write meta.json from memory, so ours is written once more, then the whole swap is
   undone. The `.cu-old` files move to the backup folder only after this check, and only while meta.json is there and readable;
   otherwise the change is undone. When Penumbra dropped the mod meanwhile, it is asked to add it again (`AddMod`).
4. Penumbra keeps choices by group position, so after the reload each collection's own choices are set again by
   Id (`SettingsCarry`), new groups get their default, at most 8 writes a frame. Inheriting collections are left alone.
5. One library rescan, a notice with Pickles' notes and what was kept, and one chat line.
6. meta.json is looked at again 10 seconds later (after an undo also at once), or earlier when the next check or effect change is
   about to start: Penumbra saves late, and virus scanners act late. If it is missing or broken while Penumbra lists the mod, it
   is written back from memory, without a reload. While the journal still has the old copy, a check is asked for instead, which
   undoes the whole change. A readable meta.json is left alone, whatever it holds. Only its two ends are read on the game thread
   (`MetaLooksWhole`): the file is some 30 MB, and parsing it would be felt.

## Crashes

At start, before anything reads the mod: a committed journal rolls forward; an uncommitted one is rolled back file by
file, only where the file is still exactly as the swap left it (anything changed since is left and logged). The
editor's `state.json` is put back last. An undo that stops halfway goes on as an undo, never as a finished update. After a
failed apply with booth repairs, the next check leaves them out once. Stray
`.cu-*` files are removed only when no journal exists. The watcher and library reader ignore `.cu-*` files.

Without its meta.json Penumbra drops the mod, and the player has to install it again. So:

- Recovery also runs before every check and effect change, before the mod is looked for (a mod without meta.json isn't found).
  In a running session an undo waits until no song plays and the Playlist Editor is closed, and so does the reload after it.
- meta.json missing, empty, zero-filled or not a JSON object is put back from `meta.json.cu-old`; a broken one is kept as
  `replaced-meta.json` in the state folder first. That copy is never deleted while meta.json needs it, and a committed journal
  then rolls back instead of forward. A meta.json that can't be read right now is never taken for a broken one.
- A damaged journal (a power cut) is dropped, and meta.json put back as above. The journal and meta.json are flushed to disk.
- It is never rebuilt from the backup folder or from `.cu-new` alone: the player may have deleted the mod. The log then says it
  is missing and no copy is left.

### Two game clients

One client owns the updater, from its first look until it closes: it holds `%LOCALAPPDATA%\PicklesPlayback\mod-update.lock`
open (`UpdaterLock`), which Windows releases when the game ends. The file is outside the config folder because two clients can
have one each. The other client recovers, cleans, stages and swaps nothing, shows "in use", and looks again every 5 minutes.

## Pictures (phase 2)

Phase 1 keeps every picture the player edited and warns when its panel's files changed. Before Pickles moves a picture
panel, phase 2 must record each picture as "this image on that panel" and reapply it to the panel's new files.

## Effects

Effect adds and uninstalls (docs/design/effect-browser.md, ADR 0003) run through this updater: same background slot,
gate, swap, reload check, rollback and settings carry. Recorded effects count as part of their release in checks, so
updates keep them and bring Pickles' fixes to them; a recorded file's sha counts as known, so an update may replace it.

The backup folder after an effect change: `backup/<id>/<seq>` with the installed release's seq (0 when no release was
matched), so an effect change overwrites the files backed up by the last update or change of that seq. The move runs in
the background, stops between files when the plugin unloads, and is finished by the journal at the next start.
