# Your data, backup and recovery

RepoLark keeps what it needs on this computer. Your commits, branches and files stay in your repositories,
and a backup of RepoLark's data does not include them.

## Where it is

One folder for each user:

| System | Folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\RepoLark` |
| macOS | `~/Library/Application Support/RepoLark` |
| Linux | `$XDG_DATA_HOME/RepoLark`, or `~/.local/share/RepoLark` when that is not set |

| Name | What it holds | Without it |
| --- | --- | --- |
| `workspace.db` | Trusted repositories, folders, pins, groups, tabs, commit drafts, settings and the names of connected accounts, without their tokens | Lost, see below |
| `workflows.json` | Release workflows | Lost |
| `discarded/` | Copies of files you discarded, for as many days as Settings says | Those copies are lost |
| `workspace.before-upgrade.db` | The workspace as it was before the last upgrade | Nothing changes |
| `workspace.json`, `settings.json` | What versions before the database saved. Read once and never changed | Nothing changes once `workspace.db` is there |
| `workflows.json.damaged` | A copy of workflows that RepoLark could not read in full | Nothing changes |
| `logs/` | A few words and numbers for each operation, never names or messages. A `.running` file marks a RepoLark that is open | Starts again |

`workspace.db` also remembers when each repository was last checked and fetched. Those times are only a cache. When
that part is damaged, RepoLark starts it again and leaves everything else as it is.

## Back up and restore

1. Close every RepoLark window.
2. Copy the whole folder. It has the paths of your repositories, your drafts and files you discarded, so keep the
   copy as private as they are.

To restore, close RepoLark, move the folder away and put the copy in its place. To restore only the workspace, replace
`workspace.db` and move away `workspace.db-journal` if there is one, as it belongs to the file you replaced. A backup
also brings back what was trusted then. RepoLark still checks that each repository leads where it did.

Do not just delete `workspace.db`. RepoLark would read an old `workspace.json` again, and with it an old list of trusted
repositories. To start with nothing, move the whole folder away.

## Upgrades

[Install, upgrade and remove](installation.md) has the steps for each system. This is what happens to your data.

A new version can change how the workspace is saved. It does so in one step that either happens in full or not at all,
so a crash, a full disk or a power cut leaves the old workspace, and the next launch tries again. Before the first change
RepoLark copies the database to `workspace.before-upgrade.db`. There is one such copy, and the next upgrade
replaces it. If there is no room for the copy, the upgrade still goes ahead.

An older RepoLark does not open a workspace that a newer one has changed, and leaves the file alone. To go back to the
older version, restore the copy as `workspace.db`. What you changed since the upgrade is not in it.

## When the workspace cannot be opened

RepoLark starts with an empty list, trusts nothing and says why at the top of the window. The file stays as it was, and
what you change in that window is not saved.

- **In use:** close the other program, then restart RepoLark.
- **No access or a full disk:** check the permissions of the file and its folder, or free some space, then restart.
- **Saved by a newer version:** install that version again, or restore an earlier copy.
- **Damaged:** restore a backup. Keep the damaged file until you are sure that you do not need it.

## After a crash

RepoLark does not repeat anything by itself. If it closed during an operation, the next launch says which kind it was
and what to look at. The log has no names, so it cannot say which repository.

Open the repository to see what Git has now. A merge or an edit of commits that stopped part way is shown with the ways
to finish or abort it. Before an amend, a reset, or an edit of commits, RepoLark keeps the commit the branch was at. Find it
under **Recover lost commits**.

**Lock files.** A Git that was stopped can leave a file such as `.git/index.lock`, and Git then refuses to change the
repository. RepoLark shows Git's message with the path. It never deletes the file, because another program could be using
it. Close every Git program first, terminals and editors included, then delete the file yourself.

**Half a worktree.** If RepoLark or the computer stops while a worktree is being added, **Worktrees** can list it as locked
with the reason "initializing", and a new branch can be there already. Look at the folder first. If it has nothing of yours, run
`git worktree unlock` with its path, then delete the folder and choose **Clear missing entries…**. RepoLark never does this by itself.

**Half a submodule.** A submodule is cloned beside its place first, so what is stopped or fails before that is taken away again.
If RepoLark or the computer stops after it, **Submodules** can show it with changes, or as not initialized while Git has its
repository under `.git/modules`. Run `git submodule update --init` with its path in a terminal.

**Temporary files.** At launch, RepoLark deletes its own folders in the system's temporary folder when they are more than
a day old and no other RepoLark is at work. It does not look through your own folders, so these can stay after a
crash:

- `name.repolark-` and 32 letters or digits, beside where a clone was to go: an unfinished clone.
- `.repolark-` and 32 letters or digits, in the folder where a new repository was to go: an unfinished repository.
- `.name.` with 8 letters or digits and `.tmp`, beside a file you resolved: text that was being saved.
- `repolark-submodule-` and 32 letters or digits, in `.git`: an unfinished clone of a submodule.

Delete them once RepoLark is closed. `git worktree prune` clears the record of a temporary merge folder that is gone.
