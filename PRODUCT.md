# Product

<!-- impeccable:product-schema 1 -->

## Platform

adaptive

RepoLark is an Avalonia desktop Git client for Windows, macOS and Linux.
All three desktops must support the same core workflows before release.
Follow each OS's conventions for shortcuts, menus, dialogs and window behavior.

## Users

Developers who move between many local repositories need to find unfinished
work, pick up the right branch and check which edits belong in the next commit.
They may change files or Git state in an IDE or terminal while RepoLark is open.

## Product Purpose

Answer two questions in order. Which projects need attention? Exactly what
will the next Git operation change?

The first release succeeds when a developer can make two unrelated edits in
an IDE, commit one file, publish the feature branch and verify that the other
edit remains in the working tree, all without opening a terminal.

## Positioning

RepoLark aims to connect a cross-repository review of unfinished work with
precise inspection of the files and commits affected by an operation. It uses
the installed Git CLI and the developer's existing Git configuration, credential
helpers and hooks. No hosted backend or RepoLark account is required.

## Operating Context

Today, the developer adds local working trees, reviews each full path and
selects **Trust and open** before Git runs. A working tree can have a `.git`
file or directory. RepoLark remembers trusted repositories, pins, open tabs and
the theme between launches.

The developer can filter repositories by changes or by commits behind, inspect
one in its own tab and return to the same filtered list. Opening the app must
never trigger a fetch or branch switch.

## Capabilities and Constraints

### Current prototype

- List known repositories with branch, local changes, sync state, remote and last
  commit. Search, filter, sort and pin them. Open several in tabs.
- Inspect the branch, upstream and working changes in staged and unstaged lists.
  A file edited after staging appears in both. Conflicts have their own count.
- Filter changes by path and hide untracked files. Commit totals cover every
  staged file.
- Browse local and remote branches, tags, submodules and stashes.
- Search loaded history reachable from HEAD, follow graph parents across pages,
  inspect a commit or compare two commit trees. Merge details use the first parent.
- Read unified diffs and navigate hunks. Binary changes omit contents. Previews
  are limited to 2 MiB per file and Git output to 16 MiB per command.
- Refresh manually after external edits. Failed or canceled refreshes preserve
  the previous snapshot and timestamp. Ahead and behind counts use local
  tracking refs that may be stale.
- Stage and unstage whole files and commit them with a summary and description.
  Recheck the staged files before committing, run Git hooks and keep the draft
  when a commit fails.
- Discard, amend, checkout, fetch, pull, push, clone and folder scanning are
  shown as unavailable.

### First release goals

- Register and organize local projects. Show distinguishing paths, branch,
  changes, conflicts, upstream state and freshness across repositories.
- Support file staging, commits, branch switching and sync with an existing
  remote. Compare the working tree to the index for unstaged changes and
  the index to HEAD for staged changes.
- Recheck the index before committing. Require review if it changed. Preserve
  drafts per worktree through hook failures. Preview outgoing commits and
  the remote target before pushing.

## Brand Commitments

Use the name RepoLark. Fork is a workflow benchmark for history, diffs and
branch management. RepoLark has its own interface and shortcuts.

## Evidence on Hand

- [README](README.md) and the guides it links describe the current workflow and limits.
- [Delivery plan](docs/RepoLark-Plan.md) defines release scenarios and platform validation.
- [Desktop views](src/RepoLark.Desktop/Views/) and
  [headless tests](tests/RepoLark.Desktop.Tests/WindowTests.cs) show the current interactions.
- [UI spec](docs/ui-spec.md) and [design system](DESIGN.md) define the look.
- [Repository fixtures](tests/RepoLark.IntegrationTests/RepositoryFixture.cs)
  provide disposable Git data. Use synthetic data in UI screenshots.

## Product Principles

1. Keep the active repository, branch and comparison endpoints clear before
   the developer acts.
2. Treat Git as authoritative. Distinguish unknown state, missing upstreams
   and stale results from a confirmed clean or synchronized state.
3. Keep the developer in control. Require trust before running Git, respect
   hooks, redact credentials and never automatically retry a write.
4. Preserve review context through navigation and failure. After interruption,
   read the actual Git state before offering recovery actions.

## Accessibility & Inclusion

Support keyboard navigation, visible focus, accessible labels, scalable text,
high contrast and system, light and dark themes. Pair color with symbols or
text so changes remain identifiable without color. Validate at 125% and 200%
display scaling on each desktop. Specific shortcut assignments remain open
pending user validation.
