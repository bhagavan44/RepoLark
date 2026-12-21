# Plan: stage and commit

Status: done. It is the first part of phase 2 in [the delivery plan](RepoLark-Plan.md) and fills in
controls that [the redesign](refactor-plan.md) left disabled.

## Scope

In: stage and unstage whole files, and commit with a summary and description.

Out, and still disabled: discard, amend, commit and push, hunk staging, checkout and sync. Discard
comes later because it destroys uncommitted work and needs its own confirmation design.

## Design

- `IRepositoryWriter` in Core keeps writes apart from reads. `GitWriter` implements it.
- Paths go to `git add` and `git reset` on standard input, as literal names. A long list cannot
  overflow the command line, and an empty list runs nothing.
- The commit message goes to `git commit` on standard input. Hooks and signing run as usual.
- Writes are never retried. Closing a tab does not stop one; only **Cancel** does. A canceled commit
  is checked against HEAD before RepoLark says whether it was made.
- Before a commit, RepoLark reads the status again. If the branch, HEAD or a staged entry changed,
  it shows the new list instead of committing.
- **Stage all** takes only the listed files. Conflicts and nested repositories are left to Git.

## What to check

In a throwaway repository, edit two files, stage one and commit it. The other edit should remain.
Add a failing `pre-commit` hook and commit again: its output should appear under the commit button,
with your message still in the box. Try both themes.
