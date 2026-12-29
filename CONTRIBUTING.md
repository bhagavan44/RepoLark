# Contributing to RepoLark

Start with the [development plan](docs/RepoLark-Plan.md) and the
[local build instructions](README.md#run-locally). Work on a topic branch and
keep each pull request focused on a single change.

## Project layout

| Directory under src | Responsibility |
| --- | --- |
| RepoLark.Core | UI-independent models, rules and service contracts |
| RepoLark.Git | Git CLI adapter and parsers |
| RepoLark.Infrastructure | Local storage, watchers and platform integrations |
| RepoLark.Desktop | Avalonia UI, view models and dependency registration |

Git and Infrastructure both reference Core.
Use Core.Tests for rules, IntegrationTests for real disposable repositories
and Desktop.Tests for headless Avalonia interactions.

## Pull requests

Follow .editorconfig and use a conventional title such as
`feat: show the current branch`. Include regression tests and run the Release
build and tests before opening a PR. For UI changes, include screenshots with
synthetic data. Describe the platforms tested.

CI builds and archives each target. The macOS jobs, on pull requests and on main,
wait until a maintainer selects **Review deployments** on the workflow run and
approves them.

On macOS, CI and the Release workflow run tests that fail once more (`build/mac-tests.ps1`),
as hosted Macs have slow runs. A test that passes only then is listed as a warning on the run.
On Intel Macs, only the Release workflow runs the Desktop tests.

A pull request that changes only the version skips the build and tests, and main tests the
commit after the merge. The benchmark runs on main, or when you start CI by hand.

Release Please tracks conventional commits on main, updates the
changelog and version, and creates a GitHub release when the release PR merges.

The Release workflow waits for CI's Linux and Windows checks on the tagged commit, then builds and attaches its unsigned test
packages with a SHA-256 checksum for each: a ZIP and an installer for Windows, a DMG for each Mac
processor, and a tar.gz and Debian package for Linux. Approve CI's two macOS jobs first, and those
on the Release run once CI's are done: they then skip the tests that passed. If a CI check failed,
run it again, then run the failed jobs of the Release run again. Windows and Linux publish independently. To fill in missing
downloads on an existing release, use **Actions → Release → Run workflow** on
`main` and enter the trusted release tag (for example, `v1.2.0`). Existing pairs
are preserved. If only one file of a pair exists, inspect it before retrying.
A tag older than the native packages gets the portable archive it can build.

Maintainers should enable GitHub Actions pull request creation and private
vulnerability reporting in repository settings.
