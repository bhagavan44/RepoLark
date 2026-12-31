# Desktop preview qualification

Keep the preview blocked until all four rows have evidence from the same revision.
Stop for a crash, frozen input, an unexpected commit or any lost edit.

The original history and comparison work landed through #1 and #4–#7.
The dependent branches #8 through #16 were closed without merging directly.
Their replacement series includes #74–#79 and #81. Use the combined main tree.
The Git reader, trust, hook rejection and selective staging tests exercise it.
The two-edit test verifies the commit and remaining edit through independent Git commands.

## Reproduce the automated checks

Run **Actions → PR → Run workflow** and **Actions → macOS → Run workflow** on the candidate.
Changes to the preview script or fixture also run this check in CI.
Each runner builds, tests and publishes, then opens its packages in a new
temporary directory: the ZIP, the app from the DMG, or both the tar.gz and the
unpacked Debian package. Download the matching `preview-<runtime>` text artifact.
It lists each package with its size, entry count and SHA-256.
For a local run use a disposable desktop account with no saved repositories.
Run the [Release build and tests](building.md#run-locally), then `pwsh build/publish.ps1 -Runtime win-x64`
and `pwsh build/preview.ps1 -Runtime win-x64`, substituting the native runtime.
With `-LaunchOnly` it opens the packages without the measurements, which is how the
release checks what it built before publishing it.

The fixture uses 100,000 commits and 10,000 tracked files. Both parents of row
200 must start the second page. Reports include 20 samples and nearest-rank p95
in milliseconds. Cold means an index rebuilt without stat information. Warm
means the index was refreshed. OS file caches are left intact. History measures
the first 200 commits through GitReader, excluding UI rendering. The smoke test
checks process survival and cleanup. Linux uses Xvfb.

## Interactive release gate

Record the revision, OS version, architecture, Git version and report link for
each row. Start the extracted or installed build from Explorer, Finder or the
desktop menu, once without Git and once with it. Check the icon there and in the
taskbar or Dock. On Linux cover both X11 and Wayland with XWayland. Install and
remove the package, and check that a repository you opened is unchanged. Upgrade
from the previous release with a commit draft and changed settings, and check that
both are there. On Windows also run the installer and the removal by hand while
RepoLark is open, and note what SmartScreen says. Check
title bar controls, keyboard navigation and shortcuts, 100% and 150% scaling,
light and dark themes, missing Git feedback and a rejecting pre-commit hook.
Stage one of two tracked edits, commit and check both HEAD and the remaining
edit with Git. Cancel a refresh and verify input, the previous snapshot and Git
process cleanup. Check a cold desktop launch separately from the index timings.

| Runtime | Report | Interactive result |
| --- | --- | --- |
| win-x64 | pending | pending |
| linux-x64 | pending | pending |
| osx-arm64 | pending | pending |
| osx-x64 | pending | pending |

Allow another 1–2 hours per desktop for interactive checks and evidence collection,
excluding any fixes or waiting for runners. Record blockers before distributing.
