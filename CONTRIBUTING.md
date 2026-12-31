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

Three workflows run one after the other. They share the tests in
[test.yml](.github/workflows/test.yml) and the steps in `.github/actions`.

| Workflow | Starts on | Does |
| --- | --- | --- |
| **PR** | A pull request that is not a draft | Tests on Linux and Windows, and builds and installs the packages |
| **Main** | A push to main | The same with the benchmark. It keeps the release PR up to date, and publishes a release when that PR merges and its tests pass |
| **Release** | A published release | Builds and attaches the packages, then submits to the [Microsoft Store](docs/store.md) |

The main ruleset requires one check, `test / required`. It passes when every Linux and Windows job
that the change needs has passed.

To test macOS before a merge, use **Actions → macOS → Run workflow** on the branch. It starts at once, and no
other run waits for it. The macOS jobs on a release wait until a maintainer selects **Review deployments** on the run
and approves them. Both run tests that fail once more (`build/mac-tests.ps1`), as hosted Macs have slow runs. A test that
passes only then is listed as a warning on the run.

A pull request that changes only the version skips the build and tests, and main tests the
commit after the merge.

Release Please tracks conventional commits on main and updates the changelog and version in the release PR. If a
test fails after that PR merges, nothing is published: run the failed jobs of the **Main** run again. If the commit
itself is broken, merge the fix and wait for its **Main** run to pass. Then publish the release by hand, with the
version of the release PR as its tag and the fix as its target, and change the label of the release PR from
`autorelease: pending` to `autorelease: tagged`.

The Release workflow attaches unsigned test packages with a SHA-256 checksum for each and a record of where they were
built: a ZIP and an installer for Windows, a DMG for macOS, and a tar.gz and Debian package for Linux, each for x64
and Arm64. It skips the tests that passed on main. Main does not test on macOS, so the macOS jobs run every test
first. Windows, Linux and macOS publish independently. To fill in missing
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
