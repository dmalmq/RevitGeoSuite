#!/usr/bin/env bash
# Runs plan-release.sh with the repository's live tags and latest release from the GitHub API.
# Needs GH_TOKEN, GITHUB_REPOSITORY and a checkout with origin/main, plus plan-release.sh's inputs.
set -euo pipefail

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

gh api --paginate "repos/$GITHUB_REPOSITORY/git/matching-refs/tags/" --jq '.[].ref' \
  | sed 's|^refs/tags/||' > "$work/tags"

# /releases/latest is what installed add-ins read. It answers 404 when there is no stable release.
if ! LATEST_TAG="$(gh api "repos/$GITHUB_REPOSITORY/releases/latest" --jq .tag_name 2> "$work/err")"; then
  if ! grep -q 'HTTP 404' "$work/err"; then
    cat "$work/err" >&2
    echo "::error::Cannot read the latest release." >&2
    exit 1
  fi
  LATEST_TAG=""
fi

echo "Latest stable release: ${LATEST_TAG:-none}"
EXISTING_TAGS="$work/tags" LATEST_TAG="$LATEST_TAG" MAIN_REF=origin/main \
  bash "$(dirname "${BASH_SOURCE[0]}")/plan-release.sh"
