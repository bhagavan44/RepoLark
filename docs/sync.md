# Fetch, pull and push

## Fetch and pull

Review the current branch, upstream and working changes. **Fetch** shows when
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

## Push and publish

**Push** and **Publish branch** list the commits going out and wait for you to
confirm. They send exactly the commit you were shown, never by force, and your Git
hooks run. You can choose the remote when there are several, the name of the branch
there, and whether your branch follows it, which is set only once the push worked.
Every push address of the remote is named, without user names, passwords or tokens.
If one of them runs a helper program, nothing is pushed. Where the remote branch has
commits yours lacks, both sides are shown instead of a push. If a push is canceled
or the connection is lost after it began, **Check** asks the remote whether it
arrived. RepoLark never repeats a push by itself.

## Refused pushes

When the remote refuses a push, a notice under the header says so, shows Git's
message and stays until you deal with it. If the remote has commits you do not,
which RepoLark fetches to find out, **See the commits** lists them and **Pull,
then push again** brings them in first. With **Settings > Safety > Allow
replacing commits on the remote** set to **Ask each time**, **Replace commits**
overwrites them with yours instead: it lists what will be removed, stops if
anything new has arrived since, never touches the remote's default branch and
keeps the removed commits on this computer under `refs/repolark/replaced`.
