# Tabs, window and activity

## Refresh and tabs

Changes made by other programs show by themselves. Select **Refresh** or press
**F5** if one does not. Canceling or failing a refresh keeps
the previous snapshot and its timestamp. Up to four reads share the available
slots, with the active tab and visible rows first. The other repositories
then take turns, one every 30 seconds, and coming back to the window reads the
rows on screen again. The eight tabs used last watch their files. An older one
reads everything again when you return to it. While the window is minimized
nothing is read in the background. None of this contacts a remote. Writes from linked
tabs wait for one another. Closing a tab drops queued writes and lets a Git
write already in progress finish. Each repository opens in
its own tab. **Ctrl+Tab** and **Ctrl+Shift+Tab** switch tabs and **Ctrl+W**
(**Cmd+W** on macOS) closes one. Open tabs return at the next launch.

## Sidebar

Use the sidebar beside an open repository to move to another one. Repositories
are grouped by folder. Search by name, path or branch, or narrow the list to
pinned or changed repositories. **Esc** clears any search box. Each row shows
changed files (●) and commits ahead (↑) and behind (↓). The panel button folds
the sidebar away. On the home tab, **F5** reads every repository again.

## Open files and folders

The folder button in a repository's header opens it in your file manager, a
terminal or VS Code. **Open in VS Code** opens the current worktree folder.
The same menu opens the remote's page in the browser. The page is offered for
GitHub, GitLab, Azure DevOps, bitbucket.org and hosts you gave a type under
**Settings > Hosts**, always over `https` and without any name or password from
the address. **Open** above a diff opens that file in your text editor or shows it
in the file manager; binary and too large files offer both beside the diff. A file
of a commit opens as it is now. RepoLark never runs a file, and refuses a path
that leads outside the repository. If a program is missing, it says which ones it
looked for. On Linux, showing a file opens the folder it is in.

## Title bar, search and themes

RepoLark draws its own title bar. Drag it to move the window and double-click it to
maximize. **Search repos, branches and commits** (**Ctrl+K**, **Cmd+K** on macOS) searches
every known repository and, for the open tab, its branches and the commits already
loaded in **History**. A repository opens in its tab, a branch opens **Branches**
filtered to it and a commit opens its details. The arrow keys choose a result and
**Enter** opens it.

The **Light** or **Dark** button switches themes. The application menu (**☰** on
Windows and Linux, the menu bar on macOS) adds a repository, refreshes, closes the
tab and can follow the system theme again. RepoLark remembers the choice.

## Errors, activity and keyboard

Errors appear next to the area that failed, with Git's own message when a Git
command caused them. RepoLark removes credentials from that message and never runs
a command it suggests. The status bar shows progress with a **Cancel** button. **Activity** beside it lists
what is running, with a **Cancel** for each, and the last 100 operations since RepoLark started,
including those of tabs you closed. One that failed says what to check first. **Outcome unknown**
means a write was stopped after it began, so look before you repeat it: RepoLark never does.
**Tab** moves between controls and the arrow keys move within
a list. RepoLark
limits the output it reads to 16 MiB per Git command.
