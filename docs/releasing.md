# Release Kanizu Revit

The Release workflow (`.github/workflows/release.yml`) builds, tests, signs and publishes the Revit 2024 and Revit 2027 installers. It runs only when someone dispatches it on `main`. Pushes and tag pushes never start it.

Preview and stable require the same configured public key on both main and the pinned source.
With a placeholder key, use `build` only. See [signing setup](../install/README.md).

## Run a release

```sh
gh workflow run release.yml --repo kanizu-org/kanizu-revit --ref main \
  -f source_commit="$(git rev-parse origin/main)" -f channel=build -f version=1.7.1
```

| Channel | What it does | Tag | Installed add-ins update to it |
| --- | --- | --- | --- |
| `build` | Builds and tests both installers and uploads them as run artifacts (named with the year, version and source SHA). Signs and publishes nothing. | None | No |
| `preview` | Also signs both installers and publishes a prerelease. It is never marked latest. | `vX.Y.Z-preview` | No |
| `stable` | Also signs both installers, publishes a release and marks it latest. | `vX.Y.Z` | Yes |

The installer files keep the numeric version in every channel: `KanizuRevit-Setup-<year>-X.Y.Z.exe`, signed with the trusted comment `<file name> vX.Y.Z`. Each build job writes the installer's SHA-256 and source commit to the run summary, so a `build` run can be inspected before it is published.

This repository is public. Signed-in GitHub users can download the build artifacts until they expire. Upload only the two installers. Keep private test inputs and results off GitHub.

## Rules

`scripts/release/plan-release.sh` checks each request before anything builds, and again right before publishing. The run fails when any rule is broken:

- The run is a `workflow_dispatch` on `refs/heads/main`.
- `source_commit` is a full 40-character lowercase SHA on main's first-parent history. Older main commits are allowed. Commits only on a branch, or only on the side of a merge, are not.
- `version` is `X.Y.Z` without leading zeros. Each field must be at most 65534.
- For `preview` and `stable`, the tag does not exist yet. A release is never replaced. Choose a new version instead.
- For `preview` and `stable`, the version is above the release GitHub serves at `/releases/latest`, because installed add-ins only update to a higher version.

A preview must also exceed prior previews. Stable may reuse a preview number. Testers who installed the same numeric version must reinstall manually to switch channels.

To roll back, publish an older main commit as `stable` with a version above the current latest release.

The build jobs check out the exact source commit and run the .NET tests for each Revit year and the web tests before they build an installer. The publish job runs only code from `main`. It checks that the artifacts are exactly the two expected installers, signs them, and verifies each signature against `install/kanizu-revit.pub` from `main` and from the source commit. After publishing, it confirms the tag points at the source commit and that `/releases/latest` names the new stable release, or still names the previous one after a preview.

Only one Release run is active at a time.

## Test the rules

```sh
bash scripts/release/plan-release.test.sh
```

The test builds a throwaway git repository and a fake `gh`, so it needs no network access. The workflow runs it on every dispatch.
