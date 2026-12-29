# Stage and commit

## Review changes

Select **Changes** for one list of changed files. A file's check box shows what
is in the index: ticked when all of it is staged, a dash when part of it is, and
empty when none is. The line above the list counts the staged files. Type part
of a path to narrow the list. Search ignores case and matches either name of a
renamed file. **Esc** clears the search. The eye button hides untracked files.
Both settings survive refresh and history navigation. The tree button groups
files by folder, here and in commit details, and RepoLark remembers the choice.
Select a folder to close or open it, or use the arrow keys. Select a file to
read its diff.

## Stage and discard

Tick a file, or press **Space** on it, to stage it, and clear the tick to
unstage it. The box above the list does the same for every file. While a filter
or the eye button hides files, it moves only the files shown. A file's diff shows
each change in a box of its own, with **Stage hunk** or **Staged. Unstage** to
move only those lines. If the file changed since the diff was read, nothing
moves and the diff is read again. Binary files, mode changes, links and
submodules are staged whole. Conflicted files are resolved as described in [Resolve conflicts](conflicts.md),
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

## Commit

Write a summary, and a description if you like, then select the commit button
or press **Ctrl+Enter** (**Cmd+Enter** on macOS). The commit takes every staged
file, including files a filter hides. You cannot commit while there are
conflicts. Git hooks and signing apply. If the commit
fails, RepoLark shows the message and keeps your draft. If the staged files
changed outside RepoLark, it shows the new list and waits for you to commit again.
**Cancel** in the status bar stops a slow hook.

**Commit and push** commits, then lists the commits it would push and where, and
waits for **Push**. A branch without an upstream is published instead. With several
remotes to publish to, or several push addresses, the [push list](sync.md#push-and-publish) opens. **Not now**
keeps the commit on this computer. If the branch moved meanwhile, nothing is
pushed. The button is off when the push would be refused, such as when the branch
is behind. After a commit, **Undo** in the message at the bottom takes it back
and stages its changes again. It is not offered once the commit is pushed, or
for a merge commit. Set **Settings > Git > Titles in repositories without a
workflow** to **Conventional** to pick a type such as `feat` or `fix` beside the
summary.

## Amend

**Amend** replaces the latest commit. Turning it on shows that commit's message to
edit, apart from the message you were writing, which comes back unchanged when you
turn it off. An edited old message is not saved when you close the tab. **Review the
amend…** then shows the commit it replaces and its parents, what is staged on top,
the files of the new commit, and which remote branches had the old one at the last
fetch. If any did, or a push of it was cut off, you have to confirm: the remote then
has a commit your branch lacks. RepoLark never forces a push for you. Before anything
is written it checks that the branch, the staged files and the remote branches are
still as shown, and keeps the old commit (see **Kept by RepoLark** under [Recover lost commits](history.md#recover-lost-commits)). Author
and date stay, and hooks and signing apply. If a hook refuses or you cancel, RepoLark
reads the branch again to say whether the commit was replaced, and keeps your message.
**Undo** goes back to the old commit with your changes staged, until the branch moves
or the new commit is pushed. Amend is off before the first commit and while a merge,
rebase, cherry-pick, revert or bisect is unfinished. A merge commit keeps all its
parents. A shallow clone whose latest commit lacks its parents is refused.

## Commit drafts

The summary, description and commit type are saved locally as you type, separately
for each verified worktree. Drafts are plain text in the workspace database.
Avoid putting secrets in them. A failed or uncertain commit keeps the message
for review. A confirmed commit clears only the version submitted.
