#!/usr/bin/env bash
# Tests for plan-release.sh against a throwaway git repository. Run: bash scripts/release/plan-release.test.sh
set -euo pipefail

script="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/plan-release.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

git init -q -b main "$work/repo"
cd "$work/repo"
git config user.email test@example.invalid
git config user.name test
commit() { git commit -q --allow-empty -m "$1"; git rev-parse HEAD; }
old="$(commit old)"
mid="$(commit mid)"
git checkout -q -b side
side="$(commit side)"
git checkout -q main
git merge -q --no-ff -m merge side
head="$(git rev-parse HEAD)"
git update-ref refs/remotes/origin/main "$head"
printf 'v1.6.0\nv1.7.0\nv1.8.0-preview\n' > "$work/tags"

failures=0
# run <expect: ok|fail> <description> [VAR=value ...]; prints the script's stdout into $out.
run() {
  local expect="$1" description="$2"
  shift 2
  local status=0
  out="$(env EVENT_NAME=workflow_dispatch REF=refs/heads/main SOURCE_COMMIT="$head" CHANNEL=stable \
    VERSION=1.8.0 LATEST_TAG=v1.7.0 EXISTING_TAGS="$work/tags" GITHUB_OUTPUT= "$@" \
    bash "$script" 2>"$work/err")" || status=$?
  if [[ "$expect" == ok && $status -ne 0 ]] || [[ "$expect" == fail && $status -eq 0 ]]; then
    echo "FAIL: $description (exit $status): $(cat "$work/err")"
    failures=$((failures + 1))
  else
    echo "ok: $description"
  fi
}
expect_out() {
  if ! grep -qxF "$1" <<< "$out"; then
    echo "FAIL: expected '$1' in output: $out"
    failures=$((failures + 1))
  fi
}

run ok "stable from main head"
expect_out "source_commit=$head"
expect_out version=1.8.0
expect_out tag=v1.8.0
expect_out prerelease=false
expect_out publish=true

run ok "preview from an older first-parent commit" CHANNEL=preview VERSION=1.9.0 SOURCE_COMMIT="$mid"
expect_out tag=v1.9.0-preview
expect_out prerelease=true

run ok "stable rollback: older commit with a higher version" SOURCE_COMMIT="$old" VERSION=1.8.1
run ok "stable may reuse the number of an earlier preview" VERSION=1.8.0
run ok "first release when none is latest" LATEST_TAG= VERSION=0.1.0

run ok "build-only skips release checks" CHANNEL=build VERSION=1.0.0 EXISTING_TAGS=/nonexistent
expect_out publish=false
expect_out tag=

run fail "push events never ship" EVENT_NAME=push
run fail "tag refs never ship" REF=refs/tags/v1.8.0
run fail "branches other than main never ship" REF=refs/heads/feature
run fail "build-only also requires main" CHANNEL=build REF=refs/heads/feature
run fail "commit on a merged side branch" SOURCE_COMMIT="$side"
run fail "short SHA" SOURCE_COMMIT="${head:0:12}"
run fail "uppercase SHA" SOURCE_COMMIT="$(tr a-f A-F <<< "$head")"
run fail "unknown commit" SOURCE_COMMIT=0123456789abcdef0123456789abcdef01234567
run fail "shell metacharacters in version" 'VERSION=1.8.0;id'
run fail "leading zeros in version" VERSION=1.08.0
run fail "pre-release suffix in version" VERSION=1.8.0-preview
run fail "assembly version field too large" VERSION=1.9.65535
run fail "preview below a published preview" CHANNEL=preview VERSION=1.7.5
run fail "unknown channel" CHANNEL=beta
run fail "stable equal to latest" VERSION=1.7.0
run fail "stable below latest" VERSION=1.6.5
run fail "preview not above latest stable" CHANNEL=preview VERSION=1.7.0
run fail "existing preview tag" CHANNEL=preview VERSION=1.8.0
run fail "existing stable tag" VERSION=1.7.0 LATEST_TAG=v1.6.0
run fail "malformed latest tag" LATEST_TAG=v1.7.0-preview
run fail "missing tag list when publishing" EXISTING_TAGS=/nonexistent

# check-release.sh feeds the live tags and latest release to plan-release.sh through the gh CLI.
mkdir "$work/bin"
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
case "$*" in
  *matching-refs*) printf 'refs/tags/v1.7.0\nrefs/tags/v1.8.0-preview\n' ;;
  *releases/latest*) if [[ -n "${FAKE_LATEST:-}" ]]; then echo "$FAKE_LATEST"; else echo 'gh: Not Found (HTTP 404)' >&2; exit 1; fi ;;
  *) exit 2 ;;
esac
GH
chmod +x "$work/bin/gh"
check() {
  local expect="$1" description="$2"
  shift 2
  local status=0
  out="$(env PATH="$work/bin:$PATH" GITHUB_REPOSITORY=o/r EVENT_NAME=workflow_dispatch REF=refs/heads/main \
    SOURCE_COMMIT="$head" CHANNEL=stable VERSION=1.8.0 GITHUB_OUTPUT= "$@" \
    bash "$(dirname "$script")/check-release.sh" 2>"$work/err")" || status=$?
  if [[ "$expect" == ok && $status -ne 0 ]] || [[ "$expect" == fail && $status -eq 0 ]]; then
    echo "FAIL: $description (exit $status): $(cat "$work/err")"
    failures=$((failures + 1))
  else
    echo "ok: $description"
  fi
}
check ok "live check: stable above the latest release" FAKE_LATEST=v1.7.0
check fail "live check: stable at the latest release" FAKE_LATEST=v1.8.0 VERSION=1.8.0
check fail "live check: preview tag already on GitHub" FAKE_LATEST=v1.7.0 CHANNEL=preview VERSION=1.8.0
check ok "live check: no stable release yet" VERSION=0.1.0

git checkout -q --detach "$mid"
git update-ref refs/remotes/origin/main "$mid"
run fail "commit newer than main" SOURCE_COMMIT="$head"

if (( failures > 0 )); then
  echo "$failures test(s) failed"
  exit 1
fi
echo "all tests passed"
