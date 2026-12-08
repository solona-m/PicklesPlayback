# ADR 0001: Public releases and the main plugin listing

## Status

Accepted. Replaces the owner-run publish to Solona's unlisted plugin repository.

## Context

Cue-cumber shipped from a private repository: the owner built it locally, checked the package with
`tools/check-package.ps1`, and uploaded it to the unlisted repository on dl.solona.info by hand. Players needed a
private repository URL, and nothing ran the tests in CI.

Solona's other plugins (Proteus, Camera Tools, Milieu) are listed in `https://dl.solona.info/repo.json`, which the
`solona-m/plugins` sync builds from each plugin's newest GitHub releases. The dl.solona.info worker (Proteus repo)
proxies the release zips, so a plugin repository must be public. Milieu's ADR 0007
(`https://github.com/solona-m/milieu/blob/main/docs/adr/0007-plugin-releases-and-listing.md`) set the conventions this
one follows.

## Decision

- **The repository is public**, and Cue-cumber is listed in the main repository like Milieu.
- **Workflows ported from Milieu**, every action pinned to a commit SHA with a version comment, pinned by
  `WorkflowTests`:
  - `test.yml`: the quick suite on push and PR to `test` and `main`, then a Release build and a clean-tree check (so a
    build that dirties the tree fails here, not at tag time in `check-package.ps1`). `contents: read`, no secrets.
  - `release.yml` on `v*`: the tag must be annotated, sit on `main`, and equal `v<the built AssemblyVersion>`, all
    checked before any release exists. Marked "Latest".
  - `testing-release.yml` on `testing-<n>` (`^testing-[0-9]{1,10}$`, the mirror's shape): a prerelease, never "Latest".
  - Both release workflows: staging Dalamud and the API-level check first, then the changelog (the tag message, through
    `GITHUB_ENV` with a random delimiter), the quick suite, the Release build, the version, `tools/check-package.ps1`,
    the release, and a `plugin-released` dispatch to `solona-m/plugins` (`PLUGINS_REPO_TOKEN`; a missing token only
    warns, and the nightly sync lists the release).
- **The mirror:** `https://dl.solona.info/cue-cumber/<tag>/latest.zip` proxies the release asset. The README page
  (`/cue-cumber`) and the icon (`/cue-cumber/icon.png`) come from `main`, the release line, so a push to `test`
  publishes nothing. The listing's `IconUrl` is that mirror icon.
- **The default branch stays `test`.** Tag-triggered workflows run from the tagged commit's own files, so `main`
  doesn't need to be the default branch for releases to work.
- **Versions** stay `yyMM.<commit count>`. The first public build is above the last unlisted one (2612.118.0.0), which
  a test pins.
- **Same `InternalName` (`PicklesPlayback`)**, so settings and saved queues survive the move. Dalamud updates a plugin
  only from the repository it was installed from: players from the unlisted repository uninstall (without deleting
  data) and install from the main list. The README says how.

## Consequences

- Releases need no local publish step, and every push to `test` runs the quick suite.
- The repository's history and issues are public.
- `README.md` and `PicklesPlayback/images/icon.png` on `main` are live surfaces.
- The release workflows build and publish in one job with a write token (the tech debt Milieu's ADR accepted, kept for
  parity).
- Download counts come from both the mirror (solona.art's stats) and GitHub's release counts.
