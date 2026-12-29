# RepoLark

RepoLark is a desktop Git client in early development for Windows, macOS and Linux.
Its first goal is to help developers see which repositories need attention and review
exactly what they are about to commit.

Today you can track several local repositories, create and clone new ones, fetch and
fast-forward several at once, review their changes and history, and stage and commit
files. You can fetch, pull, push and publish a branch from its tab, merge another
branch and resolve conflicts. You can amend the latest commit, and the old one is kept.
Rebasing onto another branch yourself is not available yet.

## Inspect a repository

1. On the home tab (the grid icon), select **Add folder** to list every repository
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
2. Before running Git in a new folder, RepoLark asks whether you trust it, and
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

   **Missing** lists repositories whose folder is gone or now leads elsewhere.
   RepoLark runs no Git there. **Locate…** asks where one is now and shows the trust
   prompt again before reading it. Its display name, pin, group and workflow move with it, and so
   does its commit draft when the Git directory is the same one that moved. One
   found by a trusted folder stays listed after it disappears only while it is
   pinned, renamed, grouped or open.

   **New repository** starts version control in an empty folder. Choose the folder,
   which the folder picker can also make, and the name of the first branch, which
   starts as your `init.defaultBranch` setting or `main`. The panel shows where the
   repository will be, with links followed. **Create and trust** makes it, lists it
   and opens **Changes** without a second trust prompt. The folder has to be empty,
   hidden files included, and outside any other repository. Nothing is committed.

   **Clone** copies a repository into a new folder and opens it in a tab, which asks
   for trust like any other folder.
3. Review the current branch, upstream and working changes. **Fetch** shows when
   the repository was last fetched. With more than one remote it fetches the one
   your branch follows, or `origin`, and the arrow beside it lists them all with their
   addresses and last fetch. RepoLark hides user names, passwords and tokens there, and
   does not fetch from an address that runs a helper program. The next button names the next step:
   **Pull**, **Push** or **Publish branch**. **Pull** fetches, then lists the commits
   and files coming in and waits for you to confirm. It only fast-forwards, to exactly
   the commit you were shown, and is off while files it changes also have changes of
   yours. When you and the remote both have new commits, the button shows what each
   side has and where they parted, and offers to merge or rebase, then push the result.
   Select a commit there to open its details in **History**. **Compare**, beside the
   tabs, shows the same without fetching. Histories that share no commit are not
   combined. **Settings > Git** can make the choice for you. This needs a working
   tree without uncommitted changes to tracked files. The counts are as of the
   last fetch. Hover over **Changes** for the totals, including untracked files
   and conflicts.

   **Push** and **Publish branch** list the commits going out and wait for you to
   confirm. They send exactly the commit you were shown, never by force, and your Git
   hooks run. You can choose the remote when there are several, the name of the branch
   there, and whether your branch follows it, which is set only once the push worked.
   Every push address of the remote is named, without user names, passwords or tokens.
   If one of them runs a helper program, nothing is pushed. Where the remote branch has
   commits yours lacks, both sides are shown instead of a push. If a push is canceled
   or the connection is lost after it began, **Check** asks the remote whether it
   arrived. RepoLark never repeats a push by itself.

   When the remote refuses a push, a notice under the header says so, shows Git's
   message and stays until you deal with it. If the remote has commits you do not,
   which RepoLark fetches to find out, **See the commits** lists them and **Pull,
   then push again** brings them in first. With **Settings > Safety > Allow
   replacing commits on the remote** set to **Ask each time**, **Replace commits**
   overwrites them with yours instead: it lists what will be removed, stops if
   anything new has arrived since, never touches the remote's default branch and
   keeps the removed commits on this computer under `refs/repolark/replaced`.
4. Select **Changes** for one list of changed files. A file's check box shows what
   is in the index: ticked when all of it is staged, a dash when part of it is, and
   empty when none is. The line above the list counts the staged files. Type part
   of a path to narrow the list. Search ignores case and matches either name of a
   renamed file. **Esc** clears the search. The eye button hides untracked files.
   Both settings survive refresh and history navigation. The tree button groups
   files by folder, here and in commit details, and RepoLark remembers the choice.
   Select a folder to close or open it, or use the arrow keys. Select a file to
   read its diff.
5. Tick a file, or press **Space** on it, to stage it, and clear the tick to
   unstage it. The box above the list does the same for every file. While a filter
   or the eye button hides files, it moves only the files shown. A file's diff shows
   each change in a box of its own, with **Stage hunk** or **Staged. Unstage** to
   move only those lines. If the file changed since the diff was read, nothing
   moves and the diff is read again. Binary files, mode changes, links and
   submodules are staged whole. Conflicted files are resolved as described below,
   and nested repositories have to be staged with Git.
   **Discard file** above a diff puts the file back to the last commit, staged and
   unstaged changes alike, and deletes a new file. **Discard** on a box takes back
   only those lines. When a file has both staged and unstaged changes, **Discard
   unstaged** goes back to what is staged and leaves that staged. RepoLark saves
   a copy first and offers **Undo** until you dismiss the message or open another repository. Undo does not overwrite a file
   you have changed since: it writes the old version beside it, ending in
   `.restored`. If no copy can be saved, RepoLark asks before discarding.
   **Settings > Safety** can make it ask every time, and sets how long copies are
   kept (7 days). They are in the `discarded` folder beside RepoLark's settings,
   and you can take files back from there by hand.
6. Write a summary, and a description if you like, then select the commit button
   or press **Ctrl+Enter** (**Cmd+Enter** on macOS). The commit takes every staged
   file, including files a filter hides. You cannot commit while there are
   conflicts. Git hooks and signing apply. If the commit
   fails, RepoLark shows the message and keeps your draft. If the staged files
   changed outside RepoLark, it shows the new list and waits for you to commit again.
   **Cancel** in the status bar stops a slow hook.

   **Commit and push** commits, then lists the commits it would push and where, and
   waits for **Push**. A branch without an upstream is published instead. With several
   remotes to publish to, or several push addresses, the list from step 3 opens. **Not now**
   keeps the commit on this computer. If the branch moved meanwhile, nothing is
   pushed. The button is off when the push would be refused, such as when the branch
   is behind. After a commit, **Undo** in the message at the bottom takes it back
   and stages its changes again. It is not offered once the commit is pushed, or
   for a merge commit. Set **Settings > Git > Titles in repositories without a
   workflow** to **Conventional** to pick a type such as `feat` or `fix` beside the
   summary.

   **Amend** replaces the latest commit. Turning it on shows that commit's message to
   edit, apart from the message you were writing, which comes back unchanged when you
   turn it off. An edited old message is not saved when you close the tab. **Review the
   amend…** then shows the commit it replaces and its parents, what is staged on top,
   the files of the new commit, and which remote branches had the old one at the last
   fetch. If any did, or a push of it was cut off, you have to confirm: the remote then
   has a commit your branch lacks. RepoLark never forces a push for you. Before anything
   is written it checks that the branch, the staged files and the remote branches are
   still as shown, and keeps the old commit (see **Kept by RepoLark** in step 7). Author
   and date stay, and hooks and signing apply. If a hook refuses or you cancel, RepoLark
   reads the branch again to say whether the commit was replaced, and keeps your message.
   **Undo** goes back to the old commit with your changes staged, until the branch moves
   or the new commit is pushed. Amend is off before the first commit and while a merge,
   rebase, cherry-pick, revert or bisect is unfinished. A merge commit keeps all its
   parents. A shallow clone whose latest commit lacks its parents is refused.

   When a merge, rebase, cherry-pick or revert stops on conflicts, whether here or
   in a terminal, **Changes** lists the files to resolve. **Keep mine** and the
   **Take** button replace the whole file with one side, and ask first if you have
   edited it. **Resolve here…** shows your version and theirs side by side with the
   result below. For each conflict, take either version, take both in either order, or
   edit the text; Alt+Down and Alt+Up go to the next and previous one left, and
   **Before** shows the lines as they were. **Save** writes the file, with **Undo**, and
   leaves the last two steps to you: mark it resolved, then finish. It refuses to save
   when the file or its sides changed meanwhile, and **Cancel** leaves the file as it
   was. It works on UTF-8 text up to 5 MiB that no Git filter rewrites, and keeps line
   endings. For other files, take a side or use your editor.
   **Open in editor** opens the file in your text editor; once the conflict
   markers are gone, **Mark resolved** stages it, and asks first while markers remain.
   When one side deleted the file, **Keep file as it is** or, once it is gone from the
   disk, **Accept deletion** takes its place. **Undo choice** brings a conflict
   back. **Finish merge** (or **Continue rebase**, and so on) completes the work,
   and **Abort** returns to where you were. It first names the resolutions and edits
   you would lose, and is refused when it would also lose other work, such as files
   you staged separately. A merge that a Git hook stopped is shown here too, to finish
   or abort. After a pull that conflicted, select
   **Push** once you have finished.

   Until then RepoLark does not switch or create branches, cherry-pick, revert or
   pull, and commits only to finish a merge with every file resolved. It checks
   again just before writing, in case another program stopped something since the
   screen was read, and keeps your commit message. It reads the state again when
   you return to the window. It cannot finish patches being applied with
   `git am`, or a state it does not recognize; it says what to run in a terminal.
7. Select **History** to inspect commits reachable from the current HEAD. Select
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
   Select a commit to see its details beside the list: its full ID, and its
   changed files with the lines added and removed. Opening a file gives its diff
   the whole view. **Copy hash** copies the full ID. **Cherry-pick to…** switches
   to the local branch you choose and commits the change there; **Undo** takes it
   back and switches you back. **New branch…** makes a branch that starts at the
   commit, and **New tag…** tags it, as described under **Branches** below. **Revert** stages the opposite change with Git's
   message, for you to review and commit. For a merge, both ask which parent to
   compare it with. Both need a working tree without
   uncommitted changes to tracked files. If the change conflicts, resolve it in
   **Changes** or abort it.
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
   **Recover lost commits…**, in **Branches** and beside the empty details in **History**, lists what Git's
   logs (reflogs) still know, 100 entries at a time: every commit HEAD was at in this working tree, or that
   a local branch was at. Deleting a branch deletes its log, so look for its commits under HEAD. Each entry
   says whether a branch or tag still has the commit, only the log does, or Git has deleted it. Passwords
   and tokens in recorded addresses are hidden. Select an entry to see how its files differ from the
   commit you are on. **Recover as a new branch…** makes a branch at exactly that commit, as described
   below, and stays where you are unless you tick **Switch to it**.
   **Kept by RepoLark** lists the commits that RepoLark kept before replacing them, with
   **Amend**, **Reset**, **Edit commits** or **Replace commits**, or removing a worktree. They are private refs under `refs/repolark` on this computer, not shown as branches
   or tags and not pushed. **Remove…** deletes one, after asking. RepoLark deletes one by itself only
   when the amend, reset or edit it was made for did not happen.
   Only commits can be recovered this way. Changes you never committed, even staged ones, and untracked files
   are not listed. By default Git drops entries after about 90 days, or 30 for commits that no branch has, and
   may then delete the commit. A repository that keeps its logs in the newer reftable format is not supported.
   **Branches** lists local branches, with names such as `feature/login` grouped in folders.
   The current one shows how it compares with
   the branch it follows, and the others how they compare with the remote's
   default branch. **Switch** checks one out and takes uncommitted changes along;
   Git refuses, changing nothing, when that would write over a file. When local
   branches are already merged into the default branch, **Delete merged branches**
   removes them from this computer only. Both offer **Undo**. When the remote does
   not record a default branch, nothing is offered for deletion.
   A branch whose upstream is gone is highlighted, and **Delete merged branches** leaves it out,
   merged or not. **Review deletion…** beside it opens the same preview as **Delete…**, and
   **Show only affected locals** hides the other local branches. Remote branches,
   tags and submodules follow in a tree. **+** beside a local branch, **New branch…**
   beside a tag and **Check out…** beside a remote branch make a local branch there.
   The form above the views shows the commit it starts at and the branch and changes
   you have now. Choose a name, whether to switch to it, and for a remote branch
   whether to follow it. Nothing is made when the name is taken, when what it starts
   from has moved, or when switching would write over a file. A branch that another
   working tree has checked out cannot be switched to. **Undo** removes the new
   branch and takes you back, unless it has new commits.
   **⋯** beside a branch or tag, or **Shift+F10** on a branch or tag, has the rest.
   **Merge into …**, beside another branch and in the comparison with the remote, shows what
   merging it into the current branch would do: both parents, where they parted, the commits
   and files coming in, whether it is a fast-forward or makes a merge commit, and which files
   will conflict if your Git can tell (2.38 or later). It needs a working tree without uncommitted
   changes to tracked files, writes over no untracked or ignored file, and merges only the commit
   you were shown. It never squashes.
   **Rename…** gives a local branch another name. It keeps its settings, so it still follows
   the remote branch it did, under that branch's own name, and every working tree that has it checked
   out stays on it. **Delete…** first shows the exact tip, the last commit shared with the
   default branch, what it follows and where it is checked out. It deletes only a branch that
   is merged into the remote's default branch, not checked out in any working tree, not the default
   branch and not a workflow stage, and otherwise says why not. **New tag…**, also beside a
   commit in **History**, names that commit. With a message the tag is annotated, and signed if
   your Git settings say so; without one it is lightweight. An existing tag is never moved. The
   list shows the commit each tag comes down to. **Delete tag…** shows the tag and its target
   and waits for you to confirm. All of this stays on this computer: remote branches and tags are
   never renamed or deleted, and tags are not pushed. Each offers **Undo**, and is refused when the
   branch, tag or commit is no longer what you were shown. **Stashes** lists stashes. Both views
   have a filter. Select a stash to see its files, which part was staged, and their diffs.
   **Stash changes…** lists what would be saved before anything is. Untracked files go in only when you
   tick them, and ignored files never do. **Apply…** brings a stash back and keeps it. **Pop…** also
   removes it from the list, but only once all of it is back: after a conflict or a failure the stash
   stays. Both first show the files, the conflicts Git expects, whether staged changes can be staged
   again, and what of yours is in the way. They act on the stash you were shown, wherever it is in the
   list by then. **Undo** is offered when it can restore exactly what was there.
   **Remotes**, a tab of its own, lists under **Remote addresses** where each remote fetches from and pushes to, without user
   names, passwords or tokens. **Add remote…** and the **⋯** beside each add, rename or
   remove one, or change its address. Each shows first which branches and settings it
   touches, and a removal names the commits you would lose. Nothing is contacted: press
   **Fetch** beside the remote afterwards. A stored address with a password in it is never
   shown, only replaced. Remotes with several addresses, mirrors, rules of their own or
   settings from outside the repository are left for Git where a change would lose any of that.
   **Worktrees**, in **Branches**, lists every worktree of the repository in folders that follow its
   branch name, and says whether it is locked or its folder is missing. **Add worktree…**, or **Open in a new worktree…** in the **⋯** of a branch, checks out
   a branch, or a new one, in a folder of its own, and opens it in a tab. Files that Git does not track or
   ignores are not copied. Once Git has started, adding or removing one cannot be stopped part way.
   **Remove…** deletes the folder of a linked worktree after a review, from the tab of another one. Its branch
   stays, and commits on no branch are kept under **Recover lost commits…**. It is refused while the worktree is
   locked or has changes, untracked files, submodules or something unfinished, and files that Git ignores have
   to be confirmed by name. Git is never forced. The repository stays in RepoLark's list as missing until you
   choose **Forget**. **Clear missing entries…** shows and clears only entries whose folder is gone.
   **Submodules** lists each submodule with the commit the repository records, the one checked out, its state and where
   it comes from. Git runs inside one only after you open and trust it, so until then its changes are not looked for.
   **Update…**, or **Update submodules…** for several, shows what would happen first: the commits, every address and
   which one is contacted. Only the ones you tick are cloned or moved to their recorded commit, one after another, and
   never the submodules inside them. One with changes, or files in the way, is left alone, and commits on no branch are
   kept in it. An address that differs from `.gitmodules` needs a tick of its own, and is not changed. A submodule
   that is set to run a command, or whose path or name leads out of the repository, is refused. One from a folder on
   this computer needs `git config protocol.file.allow always` first.
8. Changes made by other programs show by themselves. Select **Refresh** or press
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
9. Use the sidebar beside an open repository to move to another one. Repositories
   are grouped by folder. Search by name, path or branch, or narrow the list to
   pinned or changed repositories. **Esc** clears any search box. Each row shows
   changed files (●) and commits ahead (↑) and behind (↓). The panel button folds
   the sidebar away. On the home tab, **F5** reads every repository again.

The folder button in a repository's header opens it in your file manager or a
terminal, or opens its remote's page in the browser. The page is offered for
GitHub, GitLab, Azure DevOps, bitbucket.org and hosts you gave a type under
**Settings > Hosts**, always over `https` and without any name or password from
the address. **Open** above a diff opens that file in your text editor or shows it
in the file manager; binary and too large files offer both beside the diff. A file
of a commit opens as it is now. RepoLark never runs a file, and refuses a path
that leads outside the repository. If a program is missing, it says which ones it
looked for. On Linux, showing a file opens the folder it is in.

RepoLark draws its own title bar. Drag it to move the window and double-click it to
maximize. **Search repos, branches and commits** (**Ctrl+K**, **Cmd+K** on macOS) searches
every known repository and, for the open tab, its branches and the commits already
loaded in **History**. A repository opens in its tab, a branch opens **Branches**
filtered to it and a commit opens its details. The arrow keys choose a result and
**Enter** opens it.

The **Light** or **Dark** button switches themes. The application menu (**☰** on
Windows and Linux, the menu bar on macOS) adds a repository, refreshes, closes the
tab and can follow the system theme again. RepoLark remembers the choice.
Errors appear next to the area that failed, with Git's own message when a Git
command caused them. RepoLark removes credentials from that message and never runs
a command it suggests. The status bar shows progress with a **Cancel** button. **Activity** beside it lists
what is running, with a **Cancel** for each, and the last 100 operations since RepoLark started,
including those of tabs you closed. One that failed says what to check first. **Outcome unknown**
means a write was stopped after it began, so look before you repeat it: RepoLark never does.
**Tab** moves between controls and the arrow keys move within
a list. It changes a repository only when you create, clone, fetch, pull, merge, push, stage, discard, commit, stash, cherry-pick, revert, reset, edit commits, resolve, finish or abort conflicted work, replace commits on a remote, create, switch, rename or delete branches and local tags, add, remove or clear worktrees, update submodules, edit remotes, or remove a commit that RepoLark kept. RepoLark
limits the output it reads to 16 MiB per Git command. See the [delivery plan](docs/RepoLark-Plan.md) for future work.

The sliders button in the title bar (**Ctrl+,**, **Cmd+,** on macOS) opens **Settings**: what
RepoLark shows when it starts, theme, interface size, how diffs are drawn, the
repositories you trust, and the shortcuts. Changes are saved as you make them. Under **About**
you can export, import or restore your settings. An export holds preferences only, never your
trusted repositories.

**Settings > Git** reads and writes your global Git config, and only these keys: `user.name`,
`user.email`, `commit.gpgsign` and `includeIf "gitdir:…"` rules for a different identity by folder.
Each folder identity is kept in a `.gitconfig-repolark-…` file beside your global config. You can
also choose which Git program RepoLark runs. **Hosts** says what kind of server your own
addresses are.

**Accounts for pull requests**, also under **Hosts**, connects a GitHub account or an Azure DevOps organization. It is optional: without
one RepoLark asks these hosts nothing except through Git, and nothing else depends on it. Paste a fine-grained
personal access token with **Pull requests: Read and write** and **Metadata: Read**; with **Checks** and
**Commit statuses: Read** RepoLark can also show whether checks passed. The token is kept in Windows
Credential Manager, the macOS Keychain or the Linux Secret Service, never in a file, a log or an export.
Where there is none, it can stay until RepoLark closes. **Disconnect** removes it from this computer; revoke
it on the host to end it. A GitHub server of your own is offered once you give its address that type.

On **Azure DevOps** each organization is connected by itself, so several can be at once. Those of repositories
you opened are listed, and **Add organization** takes a name or an address, also one at `visualstudio.com`. Paste a
personal access token with **Code: Read & write**; with **Build: Read** RepoLark also shows pipelines. Azure
DevOps Server, on a host of your own, is not supported.

**Pull requests**, beside **Stashes**, appears for a repository with a remote on a connected host. It asks
the host when you open it or press a button, and never in the background. It lists the open pull requests
with their branches, reviews and checks, each with a link to its page. On Azure DevOps it also names
reviewers and their votes, branch policies and pipeline runs, and says when it may not read them. If a remote leads
to several repositories, you choose which one to show. **New pull request…** needs a branch
whose commits are all pushed and leads to **Push** if they are not. You choose the repository and branch
to merge into, which for a fork is where it came from, and write a title and a description, filled in from
the template in the repository if there is one. On Azure DevOps you can also tick reviewers from the latest
pull requests there. RepoLark checks both ends again and sends it once. If the
answer is lost it looks whether the pull request is there, and does not send it again by itself.

**Workflows**, below the sections in **Settings**, describes how changes reach a release. Start
from a template, or a blank one, and name its stages in order. Tick the repositories that follow
it; a note under each says which stage branches its remote has, as of the last fetch. Changes are
saved as you make them, except while a problem is shown. **Export for your team** writes the
workflows, without your repositories, to a file that **Import** reads.

A repository that follows a workflow takes its commit titles from it. **Delete merged branches**
keeps the stage branches. With **Moving to the next stage** set to **Review request**, the stages
are protected: a lock marks them, **Commit and push** is off, replacing commits is not offered,
and **Move changes to a new branch** takes your uncommitted work to a branch of its own, with
**Undo**. This is RepoLark's own reading of the workflow. It does not set or check any rule on
the server.

**Release flow**, beside **Repositories** on the home tab, shows for each repository that follows a
workflow what waits at each stage and what is not yet released. It compares what was last fetched
from the remote; **Fetch all** in the repository list brings it up to date. A count is flagged once its
oldest commit is older than the stage allows. Select a count to see its commits and **Copy list**.

For the next step, **Create pull request** (or **merge request**) opens your host's page, and
**Draft release** opens its new-release page with the next version filled in; GitHub and GitLab
have one. With **Moving to the next stage** set to **Direct merge**, **Merge into** the next stage
fetches first and asks before it pushes anything. The merge is made in a temporary worktree, so your
branch and files stay as they are and your Git hooks run. A conflict or a hook that refuses stops
it and nothing is pushed. A hook that needs files Git does not track, such as installed packages,
will not find them there.

**Missing commits** are changes made straight on a later stage, such as a hotfix on `main`, that the
first stage lacks, so a later release could undo them. A repository that has any says so under its
name. Select that to list them, then merge the later stage back (as a request or a direct merge,
like any other move) or **Cherry-pick** them to a new branch from the first stage. Cherry-pick
switches that repository to the new branch, needs a clean working tree and pushes nothing. **Not
needed** hides a commit for that repository, with **Undo**. Each commit is tried on the first stage
without touching your files, so changes that were cherry-picked or squashed across are not listed.
A change that was reverted on the stage it was made on still is. Only the newest 500 candidates on
each stage are tried, and the check needs Git 2.40 or later.

## Commit drafts

The summary, description and commit type are saved locally as you type, separately
for each verified worktree. Drafts are plain text in the workspace database.
Avoid putting secrets in them. A failed or uncertain commit keeps the message
for review. A confirmed commit clears only the version submitted.

## Workspace storage

RepoLark saves trusted worktrees, tabs, folder exclusions and preferences in
`RepoLark/workspace.db` under the local application data folder. On first
launch it imports `workspace.json` and `settings.json` in one transaction and
keeps both files unchanged. Later launches use the database. If it cannot be
opened, the app starts with an empty temporary workspace and says why. Before an
upgrade changes the database, it is copied to `workspace.before-upgrade.db`. Removing
the database would also remove newer trust decisions and could restore an old trust
list. See [your data, backup and recovery](docs/data-and-recovery.md) for each file, how
to back up and restore, and what to do after a crash.

## Diagnostics

RepoLark notes each operation in `RepoLark/logs` under the local application data folder: the time, what kind
of operation it was, its state and duration, why it failed as one of a few fixed words, and Git's exit code.
Repositories appear only as numbers that start again at each launch. Paths, names, addresses, messages and
Git's output are never written. There are at most four files of 256 KiB, and you can delete them at any time. If RepoLark closed during an
operation, the next launch notes it as interrupted and says what to check. It repeats nothing.

## Run locally

Install the .NET 10 SDK, and Git 2.25 or later on your PATH. Staging and unstaging
need that version. A desktop launch also looks in standard installation folders
and checks that Git has the required commands. Choose a full Git installation
in Settings if a command is missing. After approval, RepoLark checks Git's
working tree, Git directory and shared directory against the inspected paths.
Open a changed repository again to review where it leads.

From the repository root, run

```sh
dotnet restore RepoLark.sln
dotnet build RepoLark.sln -c Release --no-restore
dotnet test RepoLark.sln -c Release --no-build
dotnet run --project src/RepoLark.Desktop -c Release --no-build
```

The test suite runs headlessly. Integration tests create and remove temporary
repositories with fixed identities and dates. They need no remote or account.
See [accessibility checks](docs/accessibility.md) and [performance](docs/performance.md)
for what is measured and what needs a real desktop.

## Install a test build

Git is not included in any package. Install Git 2.25 or later separately.
RepoLark starts without it and says that it cannot run Git.

These builds are for testing and no developer identity signs them. Check the
download against its `.sha256` file first. After 1.8.0 you can also run
`gh attestation verify <file> --repo bhagavan44/RepoLark`, which shows that the release
workflow of this repository built it.

- **Windows**: run `RepoLark-<version>-win-x64-setup.exe`, or `win-arm64` on an Arm computer. It installs for you
  only, without an administrator, and adds RepoLark to the Start menu. The installer
  is not signed either, so Microsoft Defender SmartScreen can stop it. After checking
  the download, select **More info > Run anyway**. To install nothing, extract the ZIP
  and run `RepoLark.Desktop.exe`.
- **macOS**: open the DMG for your processor (`osx-arm64` for Apple Silicon,
  `osx-x64` for Intel) and drag RepoLark to Applications. The app has only an
  ad-hoc signature and is not notarized, so macOS blocks the first launch. Open
  **System Settings > Privacy & Security** and select **Open Anyway**.
- **Ubuntu 24.04 or Debian 13**: run
  `sudo apt install ./RepoLark-<version>-linux-x64.deb`, or `linux-arm64` on Arm, then start RepoLark from
  the applications menu or with `repolark`. Remove it with
  `sudo apt remove repolark`.
- **Other Linux**: extract the tar.gz and run `RepoLark.Desktop`.

Removing RepoLark leaves your repositories and settings in place. See
[install, upgrade and remove](docs/installation.md) for each system.

Linux needs an X11 session, or Wayland with XWayland. .NET is included. The
Debian package installs these system libraries: the C and C++ runtimes, ICU,
OpenSSL, CA certificates, fontconfig and the X11 libraries libX11, libICE, libSM,
libXext, libXrandr, libXi and libXcursor. It also recommends Git, xdg-utils and libsecret,
which keeps the token of an account.
With the tar.gz, install the same libraries yourself. The exact package names are
in [build/debian-control.in](build/debian-control.in).

## Build packages

With PowerShell 7, run `pwsh build/publish.ps1` on a supported host.
Use `-Runtime` to select a target explicitly. The script writes self-contained
builds under `artifacts/`.

| Target | Runtime | Output | Built on |
| --- | --- | --- | --- |
| Windows | win-x64, win-arm64 | ZIP and installer | Windows with Inno Setup for the installer |
| macOS Apple Silicon | osx-arm64 | DMG with RepoLark.app | macOS |
| macOS Intel | osx-x64 | DMG with RepoLark.app | macOS |
| Linux | linux-x64, linux-arm64 | tar.gz and Debian package | Linux for the Debian package |

The Debian package needs `dpkg-deb`. On another system the script writes the
tar.gz only and says so. The installer needs [Inno Setup](https://jrsoftware.org/isinfo.php)
6.3 or later, and without it the script writes the ZIP only and says so.

After a Release build and `publish.ps1`, `pwsh build/test-packages.ps1 -Runtime win-x64`
or `linux-x64`, or their Arm64 twins on Arm, installs an earlier version, upgrades it, interrupts and repairs that, and
removes it. It compares settings, a commit draft and a repository before and after. On
Windows, use an account that does not have RepoLark. On Linux it changes nothing outside a
temporary folder. CI runs it on both.

## Build and verify a Microsoft Store update

Publishing a stable GitHub release starts the **Store** workflow. It builds a
candidate, waits for your approval and submits it to Partner Center. A manual run
of **Store** only builds. Updates only: the Store must already have a published
RepoLark submission.

### One-time setup

- Keep the `RELEASE_PLEASE_TOKEN` repository secret. A release published with the
  workflow's own token does not start **Store**.
- Create the `microsoft-store` environment. Make `bhagavan44` its only required
  reviewer, leave **Prevent self-review** off (the token publishes releases as
  `bhagavan44`), disable administrator bypass and allow deployments only from
  `v*` tags.
- In that environment, add the secrets `AZURE_AD_TENANT_ID`, `SELLER_ID`,
  `AZURE_AD_APPLICATION_CLIENT_ID` and `AZURE_AD_APPLICATION_SECRET`, and the
  variable `STORE_PRODUCT_ID` with the Product ID from Partner Center.

### Approving an update

1. Check Partner Center for a pending submission of this update.
2. In **Review deployments**, select **microsoft-store**, enter the comment the
   run summary gives, such as `Submit v1.10.0 attempt 1`, and approve.
3. The workflow submits only a version newer than the one the Store has published.
   For a retry, check Partner Center first, then rerun all jobs and approve again.

### Building by hand

Use a clean checkout on Windows x64 with Git, .NET 10, PowerShell 7.4 or later
and MakeAppx from the Windows SDK or the local Microsoft.Windows.SDK.BuildTools
cache.

| Mode | Local command from the repository root | GitHub Actions artifact |
| --- | --- | --- |
| `verification` (default in Actions) | `pwsh build/publish.ps1 -Runtime win-x64 -Store -VerifyOnly` | Validation report only, 14 days |
| `candidate` | `pwsh build/publish.ps1 -Runtime win-x64 -Store` | Unsigned MSIX, self-contained ZIP, release.json and SHA256SUMS, 30 days |

Run `pwsh build/test-store.ps1` for quick offline checks. Both build modes run
the Release tests, require the clone credential regressions, unpack the MSIX
and check the identity, permissions, versions, commit, icons, payload and block
hashes. Local output goes under `artifacts/store/verification/<run>/` or
`artifacts/store/candidate/<version>/`. Never distribute a verification build.

### Choosing an update version

1. Review the release version in Directory.Build.props. The workflow appends
   a zero revision to `major.minor.patch`. Release Please tracks GitHub releases
   separately. Its manifest is not a record of Store uploads.
2. Check all previous Partner Center uploads, including removed or pending
   packages. A candidate must exceed the floor in `build/StoreChecks.ps1`,
   1.0.1.0. Before submitting, the **Store** workflow also compares it with the
   published Store version. That check does not see pending uploads.
3. Keep the approved candidate and its checksums outside the expiring Actions
   artifacts. Verify the MSIX SHA-256 against the run summary and release.json.
   Reuse the exact file for that version. A rebuild may produce different bytes.
   The local candidate directory cannot be overwritten, but independent runners
   do not share it. Unique run names prevent artifact collisions across runs.

The 1.0.1.0 MSIX submitted for certification has SHA-256
`BE4AFE6136E97E6E826303365D9A788BB155AEA10A2945D1BD4DDFCC0BC4F082`.
The committed baseline reproduces its source, including the clone credential
fix. New commit metadata changes the binary hashes. Git remains an external
prerequisite for Git operations. Installation and certification are separate
from package verification.

## Contributing

Read the [contributor guide](CONTRIBUTING.md) and [code of conduct](CODE_OF_CONDUCT.md).
Report sensitive issues using the [security policy](SECURITY.md).

## License

[GNU General Public License v3.0](LICENSE). The downloads contain software of others, see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
