# Effect browser test fixtures

`make_golden.py` rebuilds `PicklesPlayback.Tests/Fixtures/Effects` from Pickles' public V6 site
(https://pickledj.download/v6/): the release meta.json and file list, the slim base's meta.json, every effect package's
manifest, Jar 1's manifest, the catalogue (Pickles' effects and jars only) and `golden.json`.

`golden.json` holds, for random selections of effects, the hash of what Pickles' own splitter (`assemble()` in
dj-pickles-vfx `tools/v6-split/splitlib/build.py`, imported read-only) builds over the slim base. The C# merge must
produce the same meta.json one effect at a time, in any order (`EffectMergeGoldenTests`).

    python -I tools/effect-fixtures/make_golden.py <dj-pickles-vfx checkout> PicklesPlayback.Tests/Fixtures/Effects [--version 6.586] [--slim meta.json]

The site doesn't always honour byte ranges on the ~1 GB slim base, so the script may download it whole (to a temporary
folder) to read its meta.json; `--slim` takes a copy you already have.
