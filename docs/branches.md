# Branches, stashes, remotes, worktrees and submodules

## Branches and tags

**Branches** lists local branches, with names such as `feature/login` grouped in folders.
The current one shows how it compares with
the branch it follows, and the others how they compare with the remote's
default branch. **Switch** checks one out and takes uncommitted changes along;
Git refuses, changing nothing, when that would write over a file. When local
branches are already merged into the default branch, **Delete merged branches**
removes them from this computer only. Both offer **Undo**. When the remote does
not record a default branch, nothing is offered for deletion.
A branch whose upstream is gone is highlighted, and **Delete merged branches** leaves it out,
merged or not. **Review deletion…** beside it asks the same as **Delete…**, and
**Show only affected locals** hides the other local branches. If a highlighted branch has
commits outside the remote default branch, the question says how many. Choose **Delete branch**
and RepoLark keeps the tip in **Recover lost commits** and offers **Undo**. Nothing is deleted on the remote. Remote branches,
tags and submodules follow in a tree.

To start a local branch from any local branch, remote branch or tag pointing to a commit,
open **⋯** on its row (or press **Shift+F10**) and choose **New branch…**.
Enter a new name. Following a remote source is optional and starts off.
The **+** shortcut beside a local branch and **New branch…** beside a tag open the same form.
**Check out…** beside a remote branch suggests its name and selects Follow for you.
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
out stays on it. **Delete…** first asks you to confirm, and says why when the branch cannot be deleted.
Except for the missing-upstream
case above, the branch must be merged into the remote's default branch. RepoLark always
protects the default branch, workflow stages and branches checked out in any working tree. **New tag…**, also beside a
commit in **History**, names that commit. With a message the tag is annotated, and signed if
your Git settings say so; without one it is lightweight. An existing tag is never moved. The
list shows the commit each tag comes down to. **Delete tag…** shows the tag and its target
and waits for you to confirm. All of this stays on this computer: remote branches and tags are
never renamed or deleted, and tags are not pushed. Each offers **Undo**, and is refused when the
branch, tag or commit is no longer what you were shown.

## Stashes

**Stashes** lists stashes. Both views
have a filter. Select a stash to see its files, which part was staged, and their diffs.
**Stash changes…** lists what would be saved before anything is. Untracked files go in only when you
tick them, and ignored files never do. **Apply…** brings a stash back and keeps it. **Pop…** also
removes it from the list, but only once all of it is back: after a conflict or a failure the stash
stays. Both first show the files, the conflicts Git expects, whether staged changes can be staged
again, and what of yours is in the way. They act on the stash you were shown, wherever it is in the
list by then. **Undo** is offered when it can restore exactly what was there.

## Remotes

**Remotes**, a tab of its own, lists under **Remote addresses** where each remote fetches from and pushes to, without user
names, passwords or tokens. **Add remote…** and the **⋯** beside each add, rename or
remove one, or change its address. Each shows first which branches and settings it
touches, and a removal names the commits you would lose. Nothing is contacted: press
**Fetch** beside the remote afterwards. A stored address with a password in it is never
shown, only replaced. Remotes with several addresses, mirrors, rules of their own or
settings from outside the repository are left for Git where a change would lose any of that.

## Worktrees

**Worktrees**, in **Branches**, lists the repository's linked worktrees, not the main one, in folders that follow
their branch names, and says whether one is locked or its folder is missing. The section is shown only when there
is one. **Add worktree…** there, or **Open in a new worktree…** in the **⋯** of a branch, checks out
a branch, or a new one, in a folder of its own, and opens it in a tab. Files that Git does not track or
ignores are not copied. Once Git has started, adding or removing one cannot be stopped part way.
**Remove…** deletes the folder of a linked worktree after a review, from the tab of another one. Its branch
stays, and commits on no branch are kept under **Recover lost commits…**. It is refused while the worktree is
locked or has changes, untracked files, submodules or something unfinished, and files that Git ignores have
to be confirmed by name. Git is never forced. The repository stays in RepoLark's list as missing until you
choose **Forget**. **Clear missing entries…** shows and clears only entries whose folder is gone.

## Submodules

**Submodules** lists each submodule with the commit the repository records, the one checked out, its state and where
it comes from. Git runs inside one only after you open and trust it, so until then its changes are not looked for.
**Update…**, or **Update submodules…** for several, shows what would happen first: the commits, every address and
which one is contacted. Only the ones you tick are cloned or moved to their recorded commit, one after another, and
never the submodules inside them. One with changes, or files in the way, is left alone, and commits on no branch are
kept in it. An address that differs from `.gitmodules` needs a tick of its own, and is not changed. A submodule
that is set to run a command, or whose path or name leads out of the repository, is refused. One from a folder on
this computer needs `git config protocol.file.allow always` first.
