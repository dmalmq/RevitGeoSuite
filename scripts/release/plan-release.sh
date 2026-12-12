#!/usr/bin/env bash
# Decides whether a Release workflow run may build or publish, and what it publishes.
#
# Inputs come from the environment so that no workflow input is ever pasted into shell source:
#   EVENT_NAME      github.event_name; must be workflow_dispatch
#   REF             github.ref; must be refs/heads/main
#   SOURCE_COMMIT   the commit to build: 40 lowercase hex characters
#   CHANNEL         build | preview | stable
#   VERSION         X.Y.Z, no leading zeros
#   MAIN_REF        git ref of main in the current repository (default: origin/main)
#   LATEST_TAG      tag of the release GitHub serves as latest (clients update from it); empty if none
#   EXISTING_TAGS   file with every tag in the repository, one per line
#
# The source commit must be on main's first-parent history, so an older main commit can be rebuilt
# as a preview or as a higher-numbered stable rollback, but a branch or a merged-in side commit cannot.
# A preview or stable version must be above the latest stable release, because installed add-ins
# only update to a higher version, and its tag must not exist yet.
#
# Prints key=value lines (source_commit, version, tag, prerelease, publish) and appends them to $GITHUB_OUTPUT when set.
set -euo pipefail

fail() {
  echo "::error::$*" >&2
  exit 1
}

# Prints -1, 0 or 1 for X.Y.Z versions a and b.
compare_versions() {
  local -a a b
  IFS=. read -r -a a <<< "$1"
  IFS=. read -r -a b <<< "$2"
  for i in 0 1 2; do
    if (( 10#${a[i]} < 10#${b[i]} )); then echo -1; return; fi
    if (( 10#${a[i]} > 10#${b[i]} )); then echo 1; return; fi
  done
  echo 0
}

[[ "${EVENT_NAME:-}" == workflow_dispatch ]] || fail "Releases run only from an explicit workflow_dispatch, not '${EVENT_NAME:-}'."
[[ "${REF:-}" == refs/heads/main ]] || fail "Releases run only from main (--ref main), not '${REF:-}'."
[[ "${SOURCE_COMMIT:-}" =~ ^[0-9a-f]{40}$ ]] || fail "source_commit must be a full 40-character lowercase commit SHA."
[[ "${VERSION:-}" =~ ^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})$ ]] || fail "version must be X.Y.Z without leading zeros."

IFS=. read -r -a parts <<< "$VERSION"
for part in "${parts[@]}"; do
  (( 10#$part <= 65534 )) || fail "Each assembly version field must be at most 65534."
done

case "${CHANNEL:-}" in
  build) tag="" prerelease=false publish=false ;;
  preview) tag="v$VERSION-preview" prerelease=true publish=true ;;
  stable) tag="v$VERSION" prerelease=false publish=true ;;
  *) fail "channel must be build, preview or stable, not '${CHANNEL:-}'." ;;
esac

main_ref="${MAIN_REF:-origin/main}"
main_sha="$(git rev-parse --verify --quiet "$main_ref^{commit}")" || fail "Cannot resolve $main_ref."
git cat-file -e "$SOURCE_COMMIT^{commit}" 2>/dev/null || fail "Commit $SOURCE_COMMIT is not in this repository."
if ! git rev-list --first-parent "$main_sha" | grep -x "$SOURCE_COMMIT" >/dev/null; then
  fail "Commit $SOURCE_COMMIT is not on main's first-parent history."
fi

if [[ "$publish" == true ]]; then
  [[ -n "${EXISTING_TAGS:-}" && -r "$EXISTING_TAGS" ]] || fail "EXISTING_TAGS must name a readable tag list."
  if grep -qxF "$tag" "$EXISTING_TAGS"; then
    fail "Tag $tag already exists. Releases are never replaced; choose a new version."
  fi

  if [[ "$CHANNEL" == preview ]]; then
    while IFS= read -r existing; do
      if [[ "$existing" =~ ^v([0-9]+\.[0-9]+\.[0-9]+)-preview$ ]]; then
        previous="${BASH_REMATCH[1]}"
        [[ "$(compare_versions "$VERSION" "$previous")" == 1 ]] || fail "Preview must be newer than $existing."
      fi
    done < "$EXISTING_TAGS"
  fi

  latest="${LATEST_TAG:-}"
  if [[ -n "$latest" ]]; then
    [[ "$latest" =~ ^v([0-9]+\.[0-9]+\.[0-9]+)$ ]] || fail "The latest release tag '$latest' is not vX.Y.Z."
    latest_version="${BASH_REMATCH[1]}"
    if [[ "$(compare_versions "$VERSION" "$latest_version")" != 1 ]]; then
      fail "Version $VERSION must be above the latest stable release $latest_version, or installed add-ins will not update to it."
    fi
  fi
fi

{
  echo "source_commit=$SOURCE_COMMIT"
  echo "version=$VERSION"
  echo "tag=$tag"
  echo "prerelease=$prerelease"
  echo "publish=$publish"
} | tee -a "${GITHUB_OUTPUT:-/dev/null}"
