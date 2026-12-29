# Contributing to RepoLark

Start with the [development plan](docs/RepoLark-Plan.md) and the
[local build instructions](docs/building.md#run-locally). Work on a topic branch and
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
packages with a SHA-256 checksum for each and a record of where they were built: a ZIP and an installer for
Windows, a DMG for macOS, and a tar.gz and Debian package for Linux, each for x64 and Arm64. Approve CI's two macOS jobs first, and those
on the Release run once CI's are done: they then skip the tests that passed. If a CI check failed,
run it again, then run the failed jobs of the Release run again. Windows, Linux and macOS publish independently. To fill in missing
downloads on an existing release, use **Actions → Release → Run workflow** on
`main` and enter the trusted release tag (for example, `v1.2.0`). A published file is
never replaced, and one without a checksum gets that of the published file. A checksum
without its package stops the job, so inspect the release before retrying. An older tag
gets the packages and targets it can build.

The macOS app is signed ad hoc, and macOS blocks its first launch. With an Apple Developer
certificate, set the secrets listed in [package.yml](.github/workflows/package.yml), and the app
is signed and notarized.

`build/publish.ps1` refuses a NuGet package that is not in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Check that its licence allows use in a
GPL-3.0 program, then add it there.

Maintainers should enable GitHub Actions pull request creation and private
vulnerability reporting in repository settings.

## License

By contributing, you agree that your contributions are licensed under the
[GNU General Public License v3.0](LICENSE), the same license as the project.
