#!/usr/bin/env bash
# Says what a run of test.yml has to do, as outputs that are true or false:
#   code       build and test
#   preview    measure the preview too
#   workflows  lint the workflows
#   release    this push to main merged a release PR
# BASE is the commit to compare HEAD with. Without it, as in a run started by hand, everything runs.
set -uo pipefail

report() { echo "$1=$2" | tee -a "${GITHUB_OUTPUT:-/dev/null}"; }

if [[ -z "${BASE:-}" ]]; then
  report code true
  report preview true
  report workflows true
  report release false
  exit 0
fi

# A diff that cannot be computed counts as changed.
changed() { ! git diff --quiet --no-renames "$BASE" HEAD -- "$@"; }
flag() {
  local name=$1
  shift
  if changed "$@"; then report "$name" true; else report "$name" false; fi
}

flag preview build/preview.ps1 tests/RepoLark.IntegrationTests/DesktopPreviewTests.cs
flag workflows .github/workflows .github/actions .github/scripts

# Only the release PR changes the manifest. Here a diff that cannot be computed does not count: nothing is published
# by mistake.
release=false
if [[ "$GITHUB_EVENT_NAME" == push ]] &&
  [[ -n "$(git diff --name-only "$BASE" HEAD -- .release-please-manifest.json)" ]]
then
  release=true
fi
report release "$release"

# A pull request that only raises the version, as release-please's does, is tested on main after the merge.
# Not so on main: a release publishes what was tested there.
version=()
if [[ "$GITHUB_EVENT_NAME" == pull_request ]] &&
  lines=$(git diff --unified=0 "$BASE" HEAD -- Directory.Build.props | grep -E '^[-+]' | grep -vE '^(---|\+\+\+) ') &&
  ! grep -qvE '^[-+] *<Version>[0-9.]+</Version> <!-- x-release-please-version -->\s*$' <<< "$lines"
then
  version=(':(exclude)Directory.Build.props')
fi

# Anything not listed here counts as code. publish.ps1 checks THIRD-PARTY-NOTICES.md, so that one does too.
if changed . "${version[@]}" \
  ':(exclude)*.md' \
  ':(exclude)docs' \
  ':(exclude)design' \
  ':(exclude).impeccable' \
  ':(exclude).gitignore' \
  ':(exclude).github/ISSUE_TEMPLATE' \
  ':(exclude).github/CODEOWNERS' \
  ':(exclude).github/FUNDING.yml' \
  ':(exclude).github/dependabot.yml' \
  ':(exclude).github/workflows/macos.yml' \
  ':(exclude).github/workflows/release.yml' \
  ':(exclude).github/workflows/package.yml' \
  ':(exclude).github/workflows/store.yml' \
  ':(exclude)release-please-config.json' \
  ':(exclude).release-please-manifest.json' ||
  changed THIRD-PARTY-NOTICES.md
then
  report code true
else
  report code false
fi
