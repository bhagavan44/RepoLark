# Add and organize repositories

## Add repositories

On the home tab (the grid icon), select **Add folder** to list every repository
inside a folder, or **Add repository** to choose one working tree, a folder
containing a `.git` directory or file. Adding a folder trusts everything in it,
including repositories added later, so choose one that only holds your own
projects. RepoLark looks four levels down, and skips hidden folders, dependency
folders such as `node_modules` and linked folders. To stop, remove the folder under
**Settings**. Use **Scan** to review individual working trees across one or
more folders, including nested projects. Select the ones to inspect and choose
**Review selected**. Each tree has its own trust prompt. **Skip** leaves it
untouched. **Esc** cancels the rest. Scanning runs no Git commands and never
grants trust to the parent folder.

## Trust

Before running Git in a new folder, RepoLark asks whether you trust it, and
shows the folder, the remote and the names of its hooks. **View hooks** shows
what they say. These are read from the repository's files, so nothing in it
runs. Hooks are not the only way: Git settings in the folder can also run
programs, and the prompt does not list them. Select **Trust and open** only for
a repository you trust. RepoLark remembers trusted repositories and opens them
without asking again. The home tab lists them all with their branch,
local changes, remote and last commit. Search there by name, path, branch or
host, filter with the chips, or change the sort order. The pin keeps a
repository at the top. When repositories share a name, Home and the sidebar
show enough of the parent folders to tell them apart. Tab enters the table once.
Down moves from Select All to the first row. Up and Down move between rows,
and Left and Right move between Select, Pin, Open and More. Tab or Shift+Tab
leaves the table.

**Remove from RepoLark** in the **⋯** menu forgets a
repository, its trust and its saved commit draft. The folder stays on disk. One inside a trusted
folder stays off the list until you add it again.

Trust covers where a repository leads, not only its path. If a repository you
trusted by itself now leads to another working tree or Git directory, such as
through a changed link or `.git` file, RepoLark runs no Git in it and asks again
when you open it. It also refuses bare repositories, and folders where Git would
work on other files.

## Fetch and pull several

**Fetch all** fetches every repository. Tick repositories to **Pull**, **Fetch…**
or **Open in tabs**. A pull only fast-forwards: it skips, with the reason, a
repository that has diverged, has uncommitted changes to tracked files, needs you
to sign in, or has no remote branch to follow. Fetching a single ticked repository
may open your credential manager. Fetching all or several never does. When **Fetch all**
did not reach some, or you stop it, **Fetch … again** tries only those. Linked
worktrees that follow the same remote are fetched once.

**Fetch…** first shows, for each ticked repository, which remote it would ask, that
remote's address without user names or passwords, and when it was last fetched. You can
choose another remote for each. Linked worktrees of one repository share a row. A
repository that is missing, not trusted, changed or without a usable remote is left out,
with the reason. Nothing is contacted until you start. Up to four are fetched at a
time, each with its own progress, result and stop button, and one that fails does not
stop the others. The results stay until you close them. **Try the failed ones again…**
ticks only those that failed or were stopped, and shows the review again. A fetch never
changes your branches or files.

## Names and groups

To change a repository's display name, choose **Rename…** in its **⋯** menu.
The name is local to RepoLark. The folder and remote stay unchanged.
Choose **Use folder name** to restore the default.

To organize the list, select **Set group…** in a row's **⋯** menu, or tick
several repositories and select it below the table. A repository is in one group
at most, and a group lasts while it has a member. The group box beside **Sort**
combines with the chips and the search.

**Local changes** counts files, then conflicts, staged, unstaged and untracked
ones. A file staged and then edited counts as both staged and unstaged.
**Unknown** means the repository has not been read, which is not the same as
**None**. When a read fails, the last result stays with the time it was taken;
**Stale** lists these and the repositories not read yet.

## Missing repositories

**Missing** lists repositories whose folder is gone or now leads elsewhere.
RepoLark runs no Git there. **Locate…** asks where one is now and shows the trust
prompt again before reading it. Its display name, pin, group and workflow move with it, and so
does its commit draft when the Git directory is the same one that moved. One
found by a trusted folder stays listed after it disappears only while it is
pinned, renamed, grouped or open.

## Create and clone

**New repository** starts version control in an empty folder. Choose the folder,
which the folder picker can also make, and the name of the first branch, which
starts as your `init.defaultBranch` setting or `main`. The panel shows where the
repository will be, with links followed. **Create and trust** makes it, lists it
and opens **Changes** without a second trust prompt. The folder has to be empty,
hidden files included, and outside any other repository. Nothing is committed.

**Clone** copies a repository into a new folder and opens it in a tab, which asks
for trust like any other folder.
