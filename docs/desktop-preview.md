# Desktop preview qualification

Keep the preview blocked until all four rows have evidence from the same revision.
Stop for a crash, frozen input, an unexpected commit or any lost edit.

The original history and comparison work landed through #1 and #4–#7.
The dependent branches #8 through #16 were closed without merging directly.
Their replacement series includes #74–#79 and #81. Use the combined main tree.
The Git reader, trust, hook rejection and selective staging tests exercise it.
The two-edit test verifies the commit and remaining edit through independent Git commands.

## Reproduce the automated checks

Run **Actions → CI → Run workflow** on the candidate. Approve both macOS jobs.
Changes to the preview script or fixture also run this check in CI.
Each runner builds, tests, publishes and extracts its native archive into a new
temporary directory. Download the matching `preview-<runtime>` text artifact.
For a local run use a disposable desktop account with no saved repositories.
Run the README Release build and tests, then `pwsh build/publish.ps1 -Runtime win-x64`
and `pwsh build/preview.ps1 -Runtime win-x64`, substituting the native runtime.

The fixture uses 100,000 commits and 10,000 tracked files. Both parents of row
200 must start the second page. Reports include 20 samples and nearest-rank p95
in milliseconds. Cold means an index rebuilt without stat information. Warm
means the index was refreshed. OS file caches are left intact. History measures
the first 200 commits through GitReader, excluding UI rendering. The smoke test
checks process survival and cleanup. Linux uses Xvfb.

## Interactive release gate

Record the revision, OS version, architecture, Git version and report link for
each row. Use the extracted archive from a desktop session, including Finder on
macOS. Check title bar controls, keyboard navigation and shortcuts, 100% and 150%
scaling, light and dark themes, missing Git feedback and a rejecting pre-commit
hook. Stage one of two tracked edits, commit and check both HEAD and the remaining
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
