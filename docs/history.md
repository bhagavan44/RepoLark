# History and commits

## Browse and search

Select **History** to inspect commits reachable from the current HEAD. Select
**Load more** below the table for the next 200 commits. The graph follows parents
across pages. Chips mark HEAD, local branches, remote-tracking branches and tags at
their target commits. A chip such as **+2** counts the names that do not fit. Hover
over it to read them, or over an age for the exact time. Labels use
local refs from the first page.
Search loaded commits by subject, author, ID or ref label. Matching ignores
case. Choose **Merges** for commits with multiple parents or **Non-merges**
for commits with one or no parents. **Load more** applies both filters to
another page. **Esc** clears the search. **Clear** resets both filters and restores
the full graph.
Refresh keeps the filters and reloads the first page.
**Search all commits**, or **Enter** in the search box, looks through every
commit reachable from HEAD instead: for the text in messages, or at the start of
an ID. The sliders button adds an author, dates and a changed file or folder.
Everything is matched as typed, not as a pattern. Dates are commit dates. A path
also finds commits on a side branch whose change did not survive the merge.
Results are a flat list without a graph, since commits in between are missing.
Selecting one opens the same details, and **←** returns to the history as you left
it. If the branch moves, RepoLark offers to search again. In a shallow clone it
says that older commits are missing and does not fetch them.

## File history and line authors

**File history** above a diff, here or in **Changes**, lists the commits that
changed that file, following it through renames and showing its name at each one.
There, and in a search by path, a merge is listed only when its result differs
from every parent.
**Line authors** beside it shows the whole file with the commit that last changed
each line, as `git blame` finds it: at the commit you are reading, or from
**Changes** at HEAD, without your uncommitted changes. A run of lines from one
commit names it once. The arrow and page keys move between lines, and the selected
line's commit opens beside them. **←** returns to the same place in the file. In a
shallow clone, lines that may be older are marked. Binary files, and files over
2 MiB or 50,000 lines, are not shown. RepoLark follows a `.mailmap` but ignores
`blame.ignoreRevsFile`. Going to another view or tab stops the read.

## Commit details, cherry-pick and revert

Select a commit to see its details beside the list: its full ID, and its
changed files with the lines added and removed. Opening a file gives its diff
the whole view. **Copy hash** copies the full ID. **Cherry-pick to…** switches
to the local branch you choose and commits the change there; **Undo** takes it
back and switches you back. **New branch…** makes a branch that starts at the
commit, and **New tag…** tags it, as described in [Branches](branches.md). **Revert** stages the opposite change with Git's
message, for you to review and commit. For a merge, both ask which parent to
compare it with. Both need a working tree without
uncommitted changes to tracked files. If the change conflicts, resolve it in
**Changes** or abort it.

## Reset and edit commits

**Reset main to this commit…**, with the name of your branch, here and under **Recover lost commits…**, moves the current branch to the
commit. It first shows both commits, the commits that leave or come in, whether a remote had them as of the last
fetch, and what happens to the branch, what is staged and your files in each of three ways. **Soft** keeps your files
and what is staged. **Mixed** keeps your files and stages nothing. **Hard** makes your files match the commit. It is
never chosen for you, lists every uncommitted change it would throw away, and asks you to confirm that, as no
recovery brings those back. It is refused when it would write over an untracked or ignored file or change a submodule,
or when Git cannot tell everything it would change. The commit the branch was at is kept (see **Kept by RepoLark**
below). **Undo** is offered only when it puts back exactly what was there. A reset never touches a remote.
**Edit commits from here…** reorders, combines or rewords that commit and all after it on the current branch, up to
100. Move a commit with the buttons or **Alt+Up** and **Alt+Down**, and edit the message below the lists. Nothing is
written until you select **Edit commits**. Before that it shows the commits now and afterwards, which get new IDs,
the first conflict it expects, and which branches and tags stay on the old commits. If a remote had any of them at
the last fetch you have to confirm, and RepoLark never forces a push for you. No commit can be dropped. It needs a
working tree without uncommitted changes to tracked files, and refuses merge commits, commits whose parents are cut
off by a shallow clone and plans that would leave a commit empty. On a conflict, continue or abort in **Changes**,
also after a restart. Aborting puts back the branch, what was staged and your files. The commit you were on is kept,
and **Undo** goes back to it until the branch moves or the new commits are pushed.

## Compare commits and read diffs

Merge commits show
changes against the first parent. Hover over the file count for parent IDs.
Filter files by path or change type. Path searches ignore case and include
both names of a rename. The count covers the entire commit. Opening another
commit resets these filters and keeps your history search.
To compare two commits, open the starting commit and select **Compare from this commit**.
Choose a target in history, using search or **Load more** as needed. The file
list shows changes from the starting tree to the target tree. Hover over the
comparison summary for both full IDs. **Cancel comparison** returns to normal
selection. Refreshing or leaving history also clears the starting commit.
Select a changed file in either view to read its unified diff. The two columns
on the left show line numbers before and after the change. Added lines
start with `+` and removed lines with `−`. For a changed image, both versions are shown side by side with
their format, dimensions and size: PNG, JPEG, GIF (first frame), BMP, WebP and ICO, up to 20 MB and 40 megapixels.
**Actual size** works up to 10 megapixels, and the arrow keys then scroll the image. An SVG file stays a text diff. For a
file stored with Git LFS, RepoLark says whether the content is on disk or in the local Git LFS folder, whether it
matches the pointer, and which command gets it when it is missing. It never downloads the content or runs Git LFS
for that. **Show text diff** goes back to what Git reports. For text changes, the **+** and **−** counts above the
diff total added and removed lines across all hunks. Use the arrow buttons to
jump between hunks. Select a line to navigate from its hunk. **Wrap lines** is on
at first. **Settings > Appearance** can also show spaces and tabs, and hide
changes that only affect spacing. Hunks cannot be staged while those are hidden.
**Split view** puts the old lines beside the new ones. Both sides scroll
together, sideways too with **Left** and **Right** when lines do not wrap.
A diff narrower than 600 units stays unified.
Previews are limited to 2 MiB per file. In a wide window a commit's files stay
beside the diff. Otherwise select **← Files** to return to the filtered list.
Use **← History** to return to the loaded list or **Changes** for the working tree.

## Recover lost commits

**Recover lost commits…**, in **Branches** and beside the empty details in **History**, lists what Git's
logs (reflogs) still know, 100 entries at a time: every commit HEAD was at in this working tree, or that
a local branch was at. Deleting a branch deletes its log, so look for its commits under HEAD. Each entry
says whether a branch or tag still has the commit, only the log does, or Git has deleted it. Passwords
and tokens in recorded addresses are hidden. Select an entry to see how its files differ from the
commit you are on. **Recover as a new branch…** makes a branch at exactly that commit, as described in [Branches](branches.md), and stays where you are unless you tick **Switch to it**.
**Kept by RepoLark** lists the commits that RepoLark kept before replacing them, with
**Amend**, **Reset**, **Edit commits** or **Replace commits**, or removing a worktree. They are private refs under `refs/repolark` on this computer, not shown as branches
or tags and not pushed. **Remove…** deletes one, after asking. RepoLark deletes one by itself only
when the amend, reset or edit it was made for did not happen.
Only commits can be recovered this way. Changes you never committed, even staged ones, and untracked files
are not listed. By default Git drops entries after about 90 days, or 30 for commits that no branch has, and
may then delete the commit. A repository that keeps its logs in the newer reftable format is not supported.
