# Effects: browse and add DJ Pickles effects

## Goal

Players with Pickles' slim DJ mod browse every effect of the full mod as preview tiles and add (or uninstall) one
with a click. Seasonal event jars (New Year's) and the game's own effects are browsable too. See ADR 0003.

## Sources (Pickles' site, `https://pickledj.download/v6/`)

- `catalogue/catalogue.json` (schema 1, kind `pickles-v6-catalogue`): the release version and one entry per option:
  ids, menu, `contentHash`, package zip and its sha/size, preview still and clip, description, `kind` (`event` for
  jars). Entries by a creator other than Pickles are the untested game effects. A bad entry is skipped; the cached copy
  is used offline (`CatalogueClient`). A copy under an hour old is used without asking the site; Refresh (at most every
  10 s) downloads it again.
- `packages/<version>/<id>.zip` with its manifest next to it (`.json`), or inside the zip for small packages:
  the option, its own helpers, shared helpers with the options that share them, and files with sha256. The
  `contentHash` is recomputed exactly as Pickles' splitter does (`PyJson`).
- Previews under `previews/files/<option>/<sha16>.{still,clip}.jpg`, cached under a cap and checked against their
  sha (`PreviewCache`, 256 MB, oldest first). A clip is a sprite sheet played on hover (`SpriteSheet`).

## Merge (`EffectMerge`)

Add inserts the option at its release position (relative to options present), adds missing helpers and shared
helpers, prunes their conditions to the options present (as the splitter's `prune_groups`) and re-prunes other
unedited helpers that name the new option. Helpers the player edited are never replaced (refused, unless what is there
still fits the effect). Uninstall removes the option (a release effect) or the recorded groups (a jar), and prunes again. A
helper the player edited since the Add stays, with its condition set to False so it can't apply, and the window names it. A
record whose option was deleted in Penumbra can still be uninstalled, or added again. Both are checked against Pickles'
assemble on real 6.586 data (golden fixtures, `tools/effect-fixtures`).

Event jars (`JarRules`): the base must have the framework menu (by id), every added group must be gated off while
`v6 Event Jars` is Off, and the jar's files stay under its asset root: the manifest's `assetRoot`, or the folder all its
files share when there is none (then nothing of the release or of the player's menus may sit in it). A jar tile on a base
without the framework says "Update your DJ mod to use event jars" before anything is downloaded.

After an Add, once the carried choices are written, a post-flush check puts back any pre-existing group whose choice
Penumbra's clamp shifted onto the added option (one retry, then a warning and one chat line).

## Which copy a record belongs to (`CopyMarker`)

The DJ mod folder holds `cue-cumber-copy.json` with a random id, and every record carries the id of the copy it was made
in. A reinstalled mod has no marker, so records of the old copy no longer offer Uninstall for effects that came with
the new one. Records from before the marker are stamped with the copy they are found in. Add waits until the
copy has been matched to a release (after a reinstall it could otherwise merge against the old one); Uninstall doesn't,
unless an older build's record has no helper hashes and no release is remembered to compare them with.

## Files (`EffectFilePlanner`)

Install writes missing files and records them; a file with different content is kept and listed. Uninstall deletes a
file only if its content is still the recorded or released one, nothing else references it, and it isn't Playlist
Editor's (`ppe-` folders, `eq55`/`eq3` pictures).

## Window

`/pickles effects` (or `vfx`) and the Effects button open it. Tabs: DJ Pickles effects, Event jars (when the catalogue
has any), Untested game effects (with a warning), and Added before (recorded effects the catalogue no longer lists).
Search spans every tab and marks each tile with its section; a menu filter narrows it. Tiles show Installed, Part of
your DJ mod or Files missing. Add is disabled with the reason when it can't work; Uninstall asks first. One change at
a time: the status line says what it waits for, with Cancel, Retry and Apply anyway (after 10 retries or 24 h of
another plugin's temporary setting). Rows off screen aren't drawn; textures come from Dalamud's shared cache.

## Trying an effect (`EffectTry`, `ActorVfxSpawner`)

Clicking a tile's picture plays the effect on your character, as VFXEditor does, with no dance and nothing added to the
DJ mod. Always on (a setting was dropped on 2026-12-22); if a game update moves the functions it calls, trying says
it isn't available with this game version.

- **Files.** The option and the helpers that apply to it (`EffectTryPlan`: the player's settings for the DJ mod's
  groups, else defaults; conditions evaluated; a path in two groups goes to the higher priority, then the lower index).
  From the DJ mod's own files when the option is there, even with the mod off; else from the package, downloaded into
  the updater's object store (`ModUpdater.FetchForTry`: manifest first, no .avfx means nothing to play, space checked,
  one downloader at a time). An Add after a try reuses the download. Texture-only menus can't be tried.
- **Serving.** A hidden Penumbra temporary mod, "Cue-cumber try", in every collection at priority `int.MaxValue - 1`
  (above the DJ mod, below seek), removed before every add. Never saved. While trying, every character's copy of those
  paths changes on your screen.
- **Playing.** Each served .avfx (at most 16) is played on the player with the game's ActorVfxCreate once Penumbra
  resolves its path to the try's own file (30 frames at most; then the ones that resolved play, and "couldn't be loaded
  safely" only when none did). The game's
  ActorVfxRemove is hooked only to learn which effects the game removed; the hook calls the original first, is enabled
  before the first effect and stays until unload.
- **Ending.** Stop trying, the same picture again, closing the window, a song start, a zone change or logout, Penumbra
  reloading, any Add, Uninstall or update apply, and unload. The effects go first, then the temporary mod, so nothing playing loses its files. A leak is better than a call: when the player, the zone or
  Penumbra may have changed (loading screen, zone change, another character, off the framework thread), effects are
  forgotten, not removed. A redraw keeps the try going and its effects tracked, so Stop trying still takes them off, and
  a Penumbra reload removes them: the removal hook tells which ones the game removed itself, and only an effect that is
  still alive is touched. A leftover try mod (a crash) is removed at start, when Penumbra initializes, and at unload.
- **Applies wait.** The apply gate and every object-store clear end the try first; while Penumbra refuses to remove
  the try mod, an apply waits ("Waiting for Penumbra to drop the effect you were trying") and the clear stays pending.
