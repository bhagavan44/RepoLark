# Privacy, storage and diagnostics

## Workspace storage

RepoLark saves trusted worktrees, tabs, folder exclusions and preferences in
`RepoLark/workspace.db` under the local application data folder. On first
launch it imports `workspace.json` and `settings.json` in one transaction and
keeps both files unchanged. Later launches use the database. If it cannot be
opened, the app starts with an empty temporary workspace and says why. Before an
upgrade changes the database, it is copied to `workspace.before-upgrade.db`. Removing
the database would also remove newer trust decisions and could restore an old trust
list. See [your data, backup and recovery](data-and-recovery.md) for each file, how
to back up and restore, and what to do after a crash.

## Diagnostics

RepoLark notes each operation in `RepoLark/logs` under the local application data folder: the time, what kind
of operation it was, its state and duration, why it failed as one of a few fixed words, and Git's exit code.
Repositories appear only as numbers that start again at each launch. Paths, names, addresses, messages and
Git's output are never written. There are at most four files of 256 KiB, and you can delete them at any time. If RepoLark closed during an
operation, the next launch notes it as interrupted and says what to check. It repeats nothing.
