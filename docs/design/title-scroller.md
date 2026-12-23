# Design: the song title scroller

Status: built on branch solona-m/other-features. In-game check 1 (a fixed test strip) passed locally at panel height
2.7, which was then lowered to 2.2; check 2 (the real title in Fredoka and a rainbow, at 2.2) passed locally on
2026-12-12, on the build before the review fixes. The paired-viewer check is still to do (see Open questions).

## Goal

Honorific's 32 characters cut most song titles. While a song plays, a small panel above the DJ's head scrolls the
whole cleaned `Title - Artist` as a marquee, and people synced to the DJ see it too. Off by default (Settings > Song
title scroller): it changes what everyone around the DJ sees.

## The trigger: `vfx/pickles20.avfx`

The effect isn't tied to gear. The DJ Pickles dance loops call a fixed list of `vfx/pickles*.avfx` paths from their
animation (a C012 VFX command in each loop PAP). The DJ Pickles Base Mod Pack V5.0.7 fills some of them and leaves
others empty. Cue-cumber fills `vfx/pickles20.avfx`, which it leaves empty, through its own temporary Penumbra mod.
The DJ mod is never edited and no new mod pack is made. The slot is recorded as reserved for Cue-cumber in
dj-pickles-vfx's `AGENTS.md`.

From the read-only scan (`tools/title-vfx/scan_trigger_paps.py`, numbers in `tools/title-vfx/README.md`): no option
maps the slot; 35 dance loop PAPs call it, each once at frame 1; no intro PAP calls it. So the panel shows during
every dance except TMP: BPM Breakdown and TMP: BeatzBunny, and it appears when the loop starts, not during the intro.
Outside those dances nothing calls the slot and nothing shows.

If a pack ever maps `vfx/pickles20.avfx`, it wins: Cue-cumber's mod has the lowest priority (`int.MinValue`), and
Settings shows the Conflict hint.

## The effect

Built once offline by `tools/title-vfx/build_title_avfx.py`, checked by `check_title_avfx.py` on every build and by
`TitleVfxAssetTests` on every test run, and embedded in the plugin. It is spliced from two confirmed-working sources:

- **Shell** from Rainbow Adventure's `vfx/pickles7.avfx` (DJ pack V5.0.7): the root, the binder (Bind Point Id 0
  "(null)", Origin, as Pickles asked), the scheduler with its trigger and kill/end/rest timelines, and the emitter.
  The binder ties the panel to the character's position, not a bone, so it doesn't bob with the dance.
- **Particle and material** from particle 39 of `effects/night_100.avfx` in the owner-approved Test 22 parent
  (DJ_Pickles_Three_Heart_Laser_Volume_Test_22.pmp): a textured Model particle with the approved material (draw mode
  8, TC1 Add/Max, Repeat, texture bound through `TLst`). Its emitter's lifecycle comes with it: emitter life -1, one
  creation, particle life -1, so exactly one panel lives as long as the effect, with no respawn gap.

The build changes only what it must, and the checker fails on anything else: one emitter, one particle, one quad
model (x ±1.0, y ±0.125, centred UVs copied into all four sets, white), one texture; billboard on Y at height 2.2;
alpha one constant key, no RGB track; the UV set scales X to 1024/4096 and scrolls X linearly 0 → 1 over 480 frames,
repeating. The scrolling is the effect's own UV scroll: the game animates it, and Cue-cumber never touches the
effect during a song.

The texture path inside the effect is `vfx/cuecumber/title-0000000000000000.atex`. Each song's copy has the 16
zeros overwritten in place with that song's id (`TitleVfxAsset.ForId`), so no chunk size changes.

Both sources are Pickles' work. **Before any public release, Pickles' sign-off is needed** to ship the structure
derived from Rainbow Adventure and the particle and material derived from Test 22.

## The text

`TitleTextureFactory` draws the cleaned `Title - Artist` (`SongTitleText.Full` of `ParsedSongName.Display`: the song
file's own tags when it has them, else the base name, see [song-tags.md](song-tags.md); no 32-character cut) on a worker
thread, the song up next ahead of time, so it is normally ready at the switch (a song already playing when its tags arrive keeps its texture until the next
song); the fonts load once, on a background task, when the setting turns on. Until they
are loaded the song waits (it gets its mod on the frame they are ready, with no extra redraw), and if either can't be
read Settings shows the font hint.

- **Fonts.** Fredoka SemiBold (SIL OFL 1.1, bundled; built reproducibly by `tools/title-vfx/make_font.py`, its licence
  shipped as `Fredoka-OFL.txt`), then Dalamud's Noto Sans CJK Medium for anything Fredoka lacks, scaled so its capital
  height matches and on the same baseline. StbTrueTypeSharp draws both.
- **Per text element** (`GlyphShaper`): Fredoka if it has the whole element, else Noto, else the decomposed form from
  one face with its accents placed by their ink boxes (only on Latin, Greek and Cyrillic letters, and kept inside the
  line box), else the base letter alone (ș → s), else the element is left out whole (emoji, flags, keycaps). Joiners and
  variation selectors are never drawn. No kerning. When something is left out, a separator it leaves at either end
  (" - ") goes too. A run of Hebrew is reversed so it reads right to left (no full bidi; Arabic, which neither face has,
  is left out). Lone surrogates are dropped before anything else.
- **Layout** (`TitleStripLayout`): spaces collapsed; a short title repeats k times across the 4096-px strip, so it
  wraps seamlessly, with a gap of one em or more (one more copy when the gap would be over two ems, if that still leaves
  half an em); a long one is squeezed down to 70% width, then cut with
  "…".
- **Rainbow** (`TitleStripRenderer`): each column has the hue HSV(x/1024, 0.75, 1), so the 1024-px panel always shows
  one whole rainbow and the colours ride with the letters as the effect scrolls them (Honorific moves colours through
  still text; that would need a material change, a possible follow-up). A soft glow of the same hue (radius 3 px, at
  most 30% alpha) surrounds the letters. No dark outline.
- **Texels** are premultiplied: RGB = hue × alpha, so everything transparent is black, as Pickles' textures are. The
  mips average those values; Cue-cumber's own BC3 encoder (`TitleTextureCodec.cs`) packs them. `straightRgbFill` in `title-vfx.json`
  switches to the hue everywhere if check 2 shows dark fringes.

All the tuning (strip size, bands, glow, rainbow) is in `title-vfx.json`. Drawing takes about 70–110 ms, off the game
thread. A title not ready at the switch holds that song's redraw for up to 500 ms (`PlaybackEngine.TitleWait`), with the
last song's mod already removed; one that takes longer is dropped for that song. If drawing throws, the song goes without a title (a Warning, once), and if the new title can't
be written or set, the last song's mod is removed rather than left naming the wrong song.

## A new mod for every song

Pickles: replacing a texture under the same path shows white to synced players. So nothing is ever reused. At each
song switch, with the setting on:

1. A new id: 16 lowercase hex characters from the system's cryptographic generator.
2. The title is drawn into a 4096×128 BC3 ATEX with 11 mips (see "The text").
3. `TitleVfxFileStore` writes `scroller-<id>.avfx` and `title-<id>.atex` into
   `<Penumbra mod root>\Cue-cumber title\`, each as `.part` and then renamed. Sync plugins only share files under
   Penumbra's mod folder, as for the seek's cuts (docs/design/song-seek.md).
4. `PenumbraIpc.SetTitleVfx` removes the previous song's temporary mod (`Cue-cumber title <old id>`), then adds
   `Cue-cumber title <id>` in the character's collection at priority `int.MinValue`, mapping
   `vfx/pickles20.avfx` → the new effect and `vfx/cuecumber/title-<id>.atex` → the new texture. If the removal fails,
   nothing is added and the new files are discarded.
5. This happens on the frame of the switch (`PlaybackEngine.TakeSongSwitch`), or once the title is drawn; the song's redraw is always on a later
   frame, so it picks the new mod up. The previous song's files are deleted after that redraw.

When the same text plays again straight after, the mod in place is kept (nothing changed under any path).

Sync tools that keep a list of the paths they've shared see one more path per song for the session. That is the cost
of never reusing a path.

## When it's removed

| Event | Mod | Files |
|---|---|---|
| Stop (also before the switch's redraw) | removed on the Stop frame, before the silence redraw | after the silence redraw |
| End of the queue, every song failing, a song ending with the window closed | removed when the queue goes idle | at once |
| Unticking the setting | removed at once, no redraw (the panel goes at the next redraw; with Switch songs without redrawing on, the next switch redraws for it) | at once; the font is released |
| Logout | removed (no character needed) | at once |
| A zone change | kept | kept |
| Penumbra gone, or a Disposed/Initialized event | forgotten (its temporary mods went with it) | deleted |
| Mods disabled, or an incompatible Penumbra | kept tracked; removed once Penumbra is reachable again | after the removal |
| Unload | every tracked tag removed in Penumbra's cleanup | deleted after; held files swept at the next start |

A file the game still holds is retried at the next cleanup. A refused removal is retried at the next change (a
switch, a song start, a toggle, a Penumbra event) and at unload, never every frame.

## Leftovers from a crash

A crash loses the session's ids, and Penumbra keeps a temporary mod until it restarts. So once per session, at the
first frame with Penumbra and the character there, whatever the setting, Cue-cumber resolves `vfx/pickles20.avfx`.
If it points at `Cue-cumber title\scroller-<x>.avfx` in our folder, it removes `Cue-cumber title <x>` (the id is read
back from the file name). Only then does it sweep leftover `scroller-*`/`title-*` files (and their `.part`) from the
folder. The same resolve after each song-start redraw reports what wins: ours clears the hint; another leftover of
ours is removed and logged as a cleanup, never as a conflict; another file is Conflict; the bare path is NotApplied.

## Settings

A "Song title scroller" section after the Honorific title: the checkbox, help, and one hint for the current problem
(font, folder, path too long, refused, not applied, conflict). The folder is refused when it is a junction or symlink,
a file sits at its path, or it holds a `meta.json`. A local path must stay under Penumbra's 2048-byte game path limit.
Log lines never carry a path or a collection id.

## Open questions (the user's checks)

In-game check 2 (passed locally on 2026-12-12; the paired viewer is still UNVERIFIED): the Fredoka title is readable at height 2.2; the rainbow shows and rides with the scroll;
no seam; no coloured or dark rectangle around the text in daylight (if there is one, the material needs re-planning,
not `straightRgbFill`); readable against a bright sky; the glow is a soft halo with no dark fringe (if there is one,
set `straightRgbFill`); Japanese, Korean and accented Latin ("Őrült Café", "Și") at matching sizes with accents inside
the panel; an emoji leaves no box.

In-game check 1 passed locally on 2026-12-12 (one panel, scrolling, the texture showing) at height 2.7, which was then
lowered to 2.2. Its items below are still open for a paired viewer:

- one panel, not several, after several loops;
- the panel ends when the dance stops;
- the scroll is readable and seamless;
- the texture is not white or grey, locally or for a paired viewer (the Test 22 material on the Rainbow Adventure
  shell is a new combination), and transparent parts stay transparent under the Add blend;
- the next song's new mod shows over sync;
- nothing during the dance intro, the panel appearing once the loop starts, and one panel across the intro→loop
  handoff;
- no blink or flash while it runs.

If the texture shows missing or white for a paired viewer, the documented next step is to map the files in the Default
collection as well. The VFXEditor round-trip of the effect is also unchecked.
