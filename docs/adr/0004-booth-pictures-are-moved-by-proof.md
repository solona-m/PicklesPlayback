# ADR 0004: Booth pictures are moved onto the new booth, by proof

## Status

Accepted. Widens ADR 0002.

## Context

The Playlist Editor puts an animated picture on the V6 booth by editing the booth's effect files (`.avfx`). ADR 0002
keeps every file the player changed, so such a booth stayed at the old release's place while the gear and displays
moved, and once the release was recorded nothing even mentioned it. The editor can't put it right: it has no release
files, and it clears and reapplies from its own clean copy of the old booth.

## Decision

A changed booth file is replaced only on proof: a published file plus the editor's edit must give the file on disk byte
for byte (`BoothEdits.Read`). The same edit is then made on the target release's file (`BoothEdits.Apply`), and that is
what the update writes. The edit is: the atlas textures, the texture slot and UV steps of the screen and laptop
particles, the laptop quad's corners, and a hidden laptop feed. Anything else in the file, or a target whose screen or
laptop quad differs from the one the edit was made on, and the file stays as it is and is counted in Settings.

This also runs on copies already recorded as up to date.

The editor knows its files by `state.json` in
`%LOCALAPPDATA%\PicklesPlaylistEditor\backups\textures\<mod folder>\laptop-feed\`. For a repaired file with a row there,
Cue-cumber puts the target release's file in `pristine\` and changes that row: `OriginalSha` (the new clean copy),
`AppliedSha` (the file it writes), `PriorSha` (the file it replaces) and the layer fields. The editor then clears and
reapplies from the new booth without a change of its own.

- Rows are changed only with the editor closed, only for files whose hash the row names, in the same journaled swap as
  the mod: `state.json` first, and put back last, so at every step the editor's row names the file that is there.
- A row's `AppliedSha` says what its file was built on. A match on `PriorSha` alone doesn't: after a crash the old booth
  can be back under a row that names the new one, so what it was built on is proved again.
- A `state.json` that is locked, over 16 MB or not of the shape we know, or a folder that is a junction, stops all
  repairs for that check. Nothing is written there.
- Without a row (a copy from someone else, records lost) the file is repaired too, but the editor still can't clear it.
- A repair never holds back a release: when it can't be done, the release is installed without it.

What was found out about each file is kept in `booth.json`, so later checks download nothing again.

## Consequences

- Cue-cumber depends on where the editor keeps its records, their shape, and the exact bytes of its booth edit. The
  editor's `BoothContractTests` and the files in `PicklesPlayback.Tests/Fixtures/Booth` pin all three. When the editor
  changes its edit, files it makes are no longer recognised here (kept and counted, never damaged) until `BoothEdits`
  follows.
- Booths made on a release from before 6.54 aren't published anywhere, so they are only counted.
- The V5 table and laptop animations edit files in another way and stay kept, as before.
- A repair on the installed release backs up into that release's own backup folder: a second repair of the same file
  replaces the first backup, and the next release removes both.
- Players who don't use Cue-cumber aren't repaired. For them it's the full DJ mod again, then the picture again.
