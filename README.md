# RepoLark

RepoLark is a desktop Git client in early development for Windows, macOS and Linux.
Its first goal is to help developers see which repositories need attention and review
exactly what they are about to commit.

Today you can track several local repositories, create and clone new ones, fetch and
fast-forward several at once, review their changes and history, and stage and commit
files. You can fetch, pull, push and publish a branch from its tab, merge another
branch and resolve conflicts. You can amend the latest commit, and the old one is kept.
Rebasing onto another branch yourself is not available yet.

## Install

Follow the [installation guide](docs/installation.md) for [Windows](docs/installation.md#windows),
[macOS](docs/installation.md#macos) or [Linux](docs/installation.md#linux). It covers package selection,
[download verification](docs/installation.md#check-a-download) and first launch. All packages include .NET.
Git is not included, so install Git 2.25 or later separately.

## Using RepoLark

1. On the home tab (the grid icon), select **Add folder** or **Add repository**. Trust only repositories you know.
2. Open a repository, select **Changes** and tick the files to stage.
3. Write a summary, commit, then **Push**.

It changes a repository only when you create, clone, fetch, pull, merge, push, stage, discard, commit, stash, cherry-pick, revert, reset, edit commits, resolve, finish or abort conflicted work, replace commits on a remote, create, switch, rename or delete branches and local tags, add, remove or clear worktrees, update submodules, edit remotes, or remove a commit that RepoLark kept.

| Guide | Topics |
|---|---|
| [Repositories](docs/repositories.md) | Adding, trust, fetching several, groups, creating and cloning |
| [Fetch, pull and push](docs/sync.md) | Pull review, publishing and refused pushes |
| [Stage and commit](docs/changes.md) | Changes, hunks, discard, commit, amend and drafts |
| [Resolve conflicts](docs/conflicts.md) | Merges, rebases and the conflict editor |
| [History and commits](docs/history.md) | Search, line authors, reset, edit commits, diffs and recovery |
| [Branches and more](docs/branches.md) | Branches, tags, stashes, remotes, worktrees and submodules |
| [Tabs, window and activity](docs/window.md) | Refresh, sidebar, opening files, search, themes and errors |
| [Settings](docs/settings.md) | Preferences, Git identity and hosts |
| [Pull requests](docs/pull-requests.md) | GitHub and Azure DevOps accounts |
| [Workflows](docs/workflows.md) | Stages, release flow and missing commits |

## Privacy

Read about [what RepoLark saves and logs](docs/privacy.md) and [how to back it up](docs/data-and-recovery.md).

See the [changelog](CHANGELOG.md) for release history and the [delivery plan](docs/RepoLark-Plan.md) for future work.

## Contributing

Read the [contributor guide](CONTRIBUTING.md) and [code of conduct](CODE_OF_CONDUCT.md).
Report sensitive issues using the [security policy](SECURITY.md). To run RepoLark from source, see
[build and run](docs/building.md). Maintainers publish to the Store as described in [Microsoft Store updates](docs/store.md).

## License

[GNU General Public License v3.0](LICENSE). The downloads contain software of others, see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
