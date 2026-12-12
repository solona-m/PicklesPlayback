# Title scroller VFX tools

Offline tools that build and check Cue-cumber's song-title scroller effect,
`PicklesPlayback/TitleVfx/title_scroller.avfx`. The plugin embeds that file,
writes a copy per song with the song's texture path patched in, and maps it
through its own temporary Penumbra mod. See `docs/design/title-scroller.md`.

All scripts but `make_test_atex.py` are stdlib-only. Run them with `python -I`.

| Script | What it does |
| --- | --- |
| `avfx_chunks.py` | Reads and writes AVFX chunk trees byte for byte; `python -I avfx_chunks.py <file>` dumps one. |
| `build_title_avfx.py` | Builds the scroller from the two pinned sources below. |
| `check_title_avfx.py` | Checks a build against its sources. A failure blocks committing. |
| `scan_trigger_paps.py` | Read-only: which dance PAPs in a pack call the trigger, and whether any option maps it. |
| `make_test_atex.py` | Builds `test_strip.atex`, the Phase A test texture (dev-only; `pip install -r requirements-dev.txt`). |

```sh
T="<DJ pack>/rainbow adventure/all vfx/vfx/pickles7.avfx"
D="<dj-pickles-vfx>/work/three_heart_laser/DJ_Pickles_Three_Heart_Laser_Volume_Test_22.pmp"
C=PicklesPlayback/TitleVfx/title-vfx.json
python -I tools/title-vfx/build_title_avfx.py --template "$T" --donor "$D" --constants $C --out PicklesPlayback/TitleVfx/title_scroller.avfx
python -I tools/title-vfx/check_title_avfx.py PicklesPlayback/TitleVfx/title_scroller.avfx --template "$T" --donor "$D" --constants $C
python -I tools/title-vfx/scan_trigger_paps.py "<DJ pack>" --constants $C
python tools/title-vfx/make_test_atex.py --constants $C --out tools/title-vfx/test_strip.atex
```

## The slot: `vfx/pickles20.avfx`

Cue-cumber fills the `pickles20` placeholder, which the DJ Pickles dance loops
call but the pack leaves unmapped. It never edits the DJ pack. The slot is
recorded as reserved for Cue-cumber in dj-pickles-vfx's `AGENTS.md`.

Scan of DJ Pickles Base Mod Pack For All V5.0.7 (read-only):

- Options mapping `vfx/pickles20.avfx`: 0.
- PAP files the pack maps: 50. Calling the trigger: 35, all dance loops, each
  once, at frame 1. No intro (`_start`) PAP calls it, so the panel appears
  once the loop starts, not during the intro.
- Dance options covered: 34 of 36. Not covered: TMP: BPM Breakdown and TMP:
  BeatzBunny.
- Loop lengths were not decoded (they live in the Havok data). The effect
  does not depend on them: it creates one particle that lives as long as the
  effect (below).

## Sources (pinned by SHA-256 in `build_title_avfx.py`)

| Part | Source | SHA-256 |
| --- | --- | --- |
| Shell: root, null binder (BPT/BPTP/BPID 0/0/0, Origin), scheduler with its trigger/kill/end/rest timelines, emitter | Rainbow Adventure `vfx/pickles7.avfx`, DJ pack V5.0.7 | `7f079d23adcc94b4a52579d2206ff544dcb43e4f62d4b59e22a6961f77e47832` |
| Particle and material: particle 39, a Model particle with the owner-approved textured-model material (`RMT` 8, TC1 Add/Max, Repeat, `TLst` binding) | `effects/night_100.avfx` in DJ_Pickles_Three_Heart_Laser_Volume_Test_22.pmp | PMP `4c067527e69e5ab12a4f12aa0dac627d13ac6c8038569640c4fb1ebff010393c`; entry `dca778b6a468d73b0449a7ca838f25e0c68e54addd676790e647d80acfe52d8d` |

Each half is confirmed in game on its own. The combination is new.

Other pack files at the time of the scan: `meta.json`
`1aa5bf4f0e0c5eb1b1b37836284a73ee9cffdef8ed65866a76169ed2f95d6c1a`,
`default_mod.json.bak`
`e50cc62de83d72724d8643f5c9e74d5b3b4cd56cc0ba62343f697e14daa994b5`,
the 22 `group_*.json.bak` (hash of their `sha256sum` list)
`27fec9d30e3cb6af20a2a1b1a4d88b49f387920826cabaef8cf8db82ca219309`.

## What the build changes

From the shell:

- Root: counts (1 emitter, 1 particle, 1 texture, 1 model, 4 timelines);
  `DLST` 2 (InGame, the donor root's, so the particle keeps the light it was
  approved under); culling box centre moved to the panel height. Order kept.
- Timeline 0: one item, emitter 0 on binder 0. Timelines 1-3 unchanged.
- Emitter 0: one particle item; life -1 and a single creation (`CrC` 1,
  `CrI` 30, item `CrTm` 1 `CrCn` 1, no life override), copied from the
  donor emitter that creates particle 39. Position and rotation zeroed.

From the donor particle:

- Billboard on Y (`RBDT` 4); position (0, 2.2, 0); scale 1; rotation 0.
- Alpha one constant key, 1.0; no RGB track.
- UV set: the donor's `CUvT`, then scale X = 1024/4096 and a linear scroll X
  0 → 1 over 480 frames, repeating.
- Model 0; TC1 binds texture 0 through `TLst` (the donor's one-byte list);
  every other TC1 field and stage as the donor has them.

Model 0 is a quad, x ±1.0, y ±0.125, z 0, wound like the donor's model,
white, UVs centred (±0.5) in all four sets.

**Lifecycle used:** confirmed from the donor (Test 22, emitter 2 → particle
39): emitter life -1, one creation, particle life -1. One live particle for
as long as the effect runs; no respawn, so no gap.

## Output and evidence

| File | Bytes | SHA-256 |
| --- | --- | --- |
| `PicklesPlayback/TitleVfx/title_scroller.avfx` | 11,344 | `2c51354231ff26de59cf37fe92051f9b2bc4b1f32d65b0508eafca983f55b707` |
| `tools/title-vfx/test_strip.atex` | 699,456 | `9ed4eb2dcacafeeddad91cc459b6d65f458a3fd822b7ddd0157781d696885471` |

- offline parse: PASS (`check_title_avfx.py`, and `TitleVfxAssetTests` re-checks the embedded bytes)
- VFXEditor round-trip: UNVERIFIED
- in game: UNVERIFIED at panelY 2.2. The previous build (panelY 2.7) was checked by the user on 2026-12-12: the test strip showed and scrolled, readable, but far above the name, so it was lowered.
- paired viewer: UNVERIFIED

Pickles' sign-off is needed before a public release that ships this derived
structure.

## Font: Fredoka SemiBold

The scroller draws Latin text in Fredoka SemiBold, bundled as `PicklesPlayback/TitleVfx/Fonts/Fredoka-SemiBold.ttf`
(an embedded resource) with its licence `PicklesPlayback/TitleVfx/Fonts/OFL.txt`, which ships at the package root as
`Fredoka-OFL.txt` (`tools/check-package.ps1` fails a zip without it). Characters Fredoka lacks come from Dalamud's
Noto Sans CJK Medium.

| | Value |
| --- | --- |
| Source | Google Fonts `ofl/fredoka/Fredoka[wdth,wght].ttf` (https://github.com/google/fonts/tree/main/ofl/fredoka), 159,184 bytes, `2ba02e68b152868aef9ba28e24b3648c7d457fe6f25c761f2c2c53fb61a73fc8` |
| Licence | SIL OFL 1.1, no Reserved Font Name; `ofl/fredoka/OFL.txt`, 4,388 bytes, `5c9e7eee5c6b25f4b05b8d53b2e470ea4962f9ced742d044a98f7d95d1375bab` |
| Tool | fontTools 4.66.1 (`requirements-dev.txt`) |
| Command | `python -I -m fontTools.varLib.instancer <src> wght=600 wdth=100 --update-name-table --no-recalc-timestamp -o <out>` (`INSTANCER_ARGS` in `make_font.py`) |
| Output | `Fredoka-SemiBold.ttf`, 50,104 bytes, `2663f28819e41dab4dc7c62dd7526982a024ba443dd3fc87535d955cf44e4cce` |

The output SHA changes only together with the command and the fontTools version. Without `--no-recalc-timestamp` each
run differs (the head table's modified time); without `--update-name-table` the instance is named "Fredoka Light".

```sh
python -m venv .venv && .venv/Scripts/python -m pip install -r tools/title-vfx/requirements-dev.txt
.venv/Scripts/python -I tools/title-vfx/make_font.py --src "<Fredoka[wdth,wght].ttf>" --licence "<OFL.txt>"
```

Metrics (1000 units per em): 'H' ink −9…690, font box −246…986, cap height 700. Coverage: Latin-1 except U+00AD; Latin
Extended-A only 10 of 128 (the rest come from Noto, are built from a base letter and Fredoka's combining marks, or
fall back to the base letter); no Greek, Cyrillic or CJK (Noto). Rejected: Baloo 2 Bold (422 KB, similar look) and
Righteous (Reserved Font Name, so a modified copy can't keep its name).
