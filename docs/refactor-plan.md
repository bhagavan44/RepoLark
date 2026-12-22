# UI v2: refactor plan

Status: approved, all of section 4 included. This replaces the v1 plan, whose steps are built. Work is on
`feature/ui-redesign`, branched from `main`. Screenshots to compare against are rendered from the HTML,
which answers questions 1 to 3. Questions 4 to 25 are asked again before the step that needs them. Question 7: JSON. Question 4: build bulk pull. Question 20: the upstream's remote, then `origin`, then the only remote, otherwise skip and say why. Question 22: keep `GIT_SSH_COMMAND` and `GIT_ASKPASS` for network commands only. Question 24: untracked files do not stop a bulk pull. Question 6: adding a folder asks once, then trusts every repository in it, including ones added later. Questions 14, 18 and 25: keep the extra filter and sorts and count unreadable repositories as Problems; build undesigned input as small overlays; follow the spec where it gives a number and the design elsewhere. Question 5: discard without asking, save a copy first and offer Undo; ask only when the copy cannot be saved. Question 13: the sync button publishes a branch with no upstream, and is off, saying why, when detached or the upstream is gone. Question 11: the type picker also shows without a workflow when Settings says Conventional. In 5d, "move changes to a new branch" moved to 8b, with the protected-branch notice that holds its button. Question 12: without a workflow, the base is the remote's default branch (`origin/HEAD`); with none, no merged notice. In 7a, hook contents use Inter, since JetBrains Mono is for the diff only, and the trust prompt does not list config entries that run programs. In 7b, a cherry-pick or revert that conflicts now stays in place to be resolved, "Mark resolved" and "Undo choice" were added to the conflict screen, and "Open in editor" uses the system's text editor until the setting for it is built (step 9d). Question 16: replacing commits is offered in the refused-push notice, only with "Ask each time", after listing them, and never on the remote's default branch; step 8 extends that to protected stages. In 7c, a refused push is followed by one fetch to count the remote's commits, "Pull, then push again" shows only when there are commits to pull, the replaced commits are kept under `refs/repolark/replaced`, and the setting is left out of export and import. In 8a, a stage's branch follows Git's naming rules, workflow names are unique, a tag format needs all three numbers with something between them, and which repository follows which workflow is left out of settings export and import. Question 10: the template names are editable defaults. In 8b, the Workflows screen opens from the link in Settings (9b adds the other ways in), "Move changes to a new branch" asks for the name in the commit box, new workflows start with any-text titles and release tagging on, as the design shows, "already merged" still compares against `origin/HEAD` and now leaves out stage branches, a branch is also protected when it follows a protected branch under another name, and a workflow file holding one invalid workflow no longer stops the others being saved. Question 23: the last release is the highest version tag matching the format that the last stage holds, and age is from the commit date. In 9a, the reader is part of `GitReader` behind `IReleaseReader`, not a class of its own; "Unreleased" leaves out merge commits, as waiting does; the first suggested version counts from 0.0.0; `git diff --quiet` runs with `--no-renames`, so that it works on a partial clone; and on a partial clone the waiting count can fail with Git's message, since nothing is fetched to compute it. Question 17: "Draft release" opens the host's new-release page with the tag and branch filled in, so RepoLark creates no tags; only GitHub and GitLab have one, and other hosts get "Copy list". Question 19: a direct merge is made in a temporary worktree, so that Git hooks run, and is removed with nothing pushed if a hook or a conflict stops it. On a partial clone, Git's error shows on that repository's row, and nothing is downloaded. In 9b, a relative `core.hooksPath` is passed to the temporary worktree as an absolute path, or Git would run no hooks there; the board has no Fetch button of its own and compares with what each repository last fetched; and the "Missing commits" filter and row flag arrive in 9c. Question 21: a hotfix reverted on its own stage is listed, to be marked "Not needed", and merge commits are left out. In 9c, candidates are tried in one `git merge-tree --stdin` process for each stage, since one process each took over a minute for 500; only the newest 500 on each later stage are tried, and the panel says when there are more; a commit without a parent is reported; a repository that lacks the first stage's branch is checked against its next one; a failed check, as on a partial clone, is said under the repository's name and leaves its counts; "Cherry-pick" takes every listed commit to a new branch from the first stage, switches the repository to it, needs a clean working tree and never pushes, and a conflict is resolved on the conflict screen; and "Not needed" is kept in settings and left out of export and import.

Inputs: [ui-spec.md](ui-spec.md) v2, the HTML files in `design/_runtime/`, [AGENTS.md](../AGENTS.md),
[CONTRIBUTING.md](../CONTRIBUTING.md), [RepoLark-Plan.md](RepoLark-Plan.md) and the source on `main`
at `e3bc072`.

## 0. Before step 1

| Finding | Effect |
| --- | --- |
| The checkout is on `main`, level with `origin/main`. Stage, unstage and commit are merged (#79). | The plan starts from there. |
| `docs/ui-spec.md` (the v2 text) is modified and not committed. | It should be the first commit on the redesign branch (Q1). |
| `feature/ui-redesign` already exists, at the v1 work. It is 16 commits ahead of and 45 behind `main`. `git cherry` finds an equivalent on `main` for all 16. | It cannot be fast-forwarded (Q1). |
| There are no PNGs under `design/`, and the folder is git-ignored. | Nothing to compare screenshots with (Q2). |
| Release build: 0 warnings. Tests: 144 pass (Core 27, Desktop 78, Integration 39), on Windows. | Baseline for every step. |

This version is much more than a restyle. The app has no network code, no discard, no branch
switching, no workflows and no settings screen. Most of the work is new Git behaviour that can lose
data if it is wrong, so those parts get their own steps and tests.

## 1. Current state

| Item | Now |
| --- | --- |
| Runtime | .NET 10, Avalonia 12.2.2, CommunityToolkit.Mvvm 8.4.2, xUnit v3 |
| Theme | Fluent base, `Themes/Tokens.axaml` (Light and Dark), `Themes/Controls.axaml`. System, Light or Dark, remembered. |
| Fonts | Inter from `Avalonia.Fonts.Inter`; JetBrains Mono embedded. |
| Window | Custom 40px title bar on all three platforms. 1100 × 680, minimum 960 × 600. |
| DI | None. `App` creates `MainWindow` with a `JsonWorkspaceStore`; `MainWindow` finds Git and creates `GitReader` and `GitWriter`. |

### Projects

| Project | Contents |
| --- | --- |
| `src/RepoLark.Core` | Records (`Repository`, `RepositoryStatus`, `FileChange`, `Commit`, refs), `DiffLine`, `CommitGraph`, `RemoteHost`, `IRepositoryReader`, `IRepositoryWriter`, `IWorkspaceStore` |
| `src/RepoLark.Git` | `GitReader`, `GitWriter`, `StatusParser`, `GitProcess`, `GitMessage` (removes credentials from Git's output) |
| `src/RepoLark.Infrastructure` | `JsonWorkspaceStore` |
| `src/RepoLark.Desktop` | All UI |

### Views and view models

| View (`Views/` unless named) | View model or owner |
| --- | --- |
| `MainWindow.axaml`, `MainWindow.TitleBar.cs` | `ShellViewModel`, `AppState`, `RepositoryItem` (`ShellViewModel.cs`, `AppState.cs`) |
| `TitleBarView`, `QuickJumpView` | `QuickJumpViewModel` |
| `TabStripView`, `SidebarView` | `ShellViewModel`, `RepositoryListViewModel` |
| `StatusBarView` | None |
| `RepositoriesView` | `RepositoryListViewModel` |
| `RepositoryTabView`, `TrustView` | None |
| `WorkspaceView` | None. Its code-behind (461 lines) loads, writes and holds state. |
| `ChangesView` | `WorkingChangesViewModel`, `ChangeEntry` |
| `DiffView` | `ParsedDiff`, `DiffRow` |
| `HistoryView` | `HistoryViewModel`, `HistoryRow`, `GraphCell` |
| `CommitView` | `ChangesViewModel` |
| `BranchesView`, `StashesView` | `RefsViewModel` |

### How Git runs

- The installed Git CLI, found on `PATH` or in known folders. Arguments go in `ArgumentList`; no shell.
- Every inherited `GIT_*` variable is removed and `GIT_TERMINAL_PROMPT=0` is set.
- Reads: status, `for-each-ref`, `log`, `diff`, `diff-tree`, `remote -v`, `stash list`, `config --file`.
  Output is capped at 16 MiB, or 2 MiB for a diff.
- Writes: `add --all`, `reset`, `commit --file=-`. Paths and messages go in on standard input.
- Failures throw `GitException` with sanitized text. Writes are never retried.
- README asks for Git 2.25 or later.

### Trust and settings

One file, `RepoLark/workspace.json` in the local app-data folder, holds the theme, the tree-view
choice, trusted repositories (path, pin, last use), open tabs and the active tab. A repository is
trusted if it is in that list; **Remove from RepoLark** removes it. Paths are compared by text, and
links are not resolved. The file is replaced atomically, and a damaged one is copied to `.damaged`.
Unknown keys are dropped on save, and one invalid value resets the whole file.

### Test coverage

| Project | Covers |
| --- | --- |
| Core.Tests | Diff parsing, commit graph, repository and status models, remote host |
| IntegrationTests | `GitReader`, `GitWriter`, message sanitizing, workspace store, on disposable repositories |
| Desktop.Tests | Headless window tests in both themes, app state, tab and list behaviour, relative time |

Line coverage is not measured. Nothing covers network operations, because none exist. Headless tests
do not exercise native window chrome.

## 2. Mapping

**Done**: matches v2. **Restyle**: same behaviour, new look. **Rebuild**: structure or behaviour
changes. **New**: does not exist. Paths are under `src/RepoLark.Desktop/`.

| v2 screen or part | Existing | Mark | Files | Step |
| --- | --- | --- | --- | --- |
| Tokens | 26 brushes; `WarnBg`, `MessageBg`, `MessageText` missing | Restyle | `Themes/Tokens.axaml` | 1 |
| Fonts | Inter, JetBrains Mono | Done | `Assets/Fonts/` | 1 |
| Theme follows OS, toggle, remembered | Same | Done | `MainWindow.axaml.cs` | 1 |
| Control styles | No switch, segmented control, tri-state check box or message bar | Restyle | `Themes/Controls.axaml`, `Icons.cs` | 1 |
| Title bar | Quick jump, theme, menu, caption buttons | Restyle; settings button new | `Views/TitleBarView.*` | 2, 3b |
| Tab strip | Home, repository tabs, "+" | Restyle; Settings tab new | `Views/TabStripView.*`, `ShellViewModel.cs` | 2, 3b |
| Status bar | Branch, sync, message, Cancel, counts, versions | Restyle | `Views/StatusBarView.*` | 2 |
| Settings, SettingsAppearance | Theme menu only | New | `Views/SettingsView.*` | 3b, 3c |
| Repositories, Repositories table | Chips, search, sort, pin, open | Rebuild | `Views/RepositoriesView.*`, `RepositoryListViewModel.cs` | 4b |
| Selection, action bar, bulk progress, Fetch all, Clone | None | New | `Views/RepositoriesView.*` | 4b |
| Sidebar | Flat list with search and chips | Rebuild: parent folders, 48px rail | `Views/SidebarView.*` | 5a |
| Workspace header | Name, path, branch, disabled Fetch, Pull, Push | Rebuild: one sync button | `Views/WorkspaceView.*` | 5a |
| View switcher | Changes, History, Branches, Stashes | Restyle | `Views/WorkspaceView.axaml` | 5a |
| Changes: file list | Separate Staged and Unstaged lists | Rebuild: one list | `Views/ChangesView.*`, `WorkingChangesViewModel.cs`, `FileTree.cs` | 5b |
| Changes: diff | One virtualized list, whole-file Stage | Rebuild: hunk cards, wrap | `Views/DiffView.*` | 5b |
| Discard | Disabled button | New | `Views/DiffView.*` | 5c |
| Commit box | Summary, description, commit button | Rebuild: type, count, commit and push, notice | `Views/ChangesView.axaml` | 5d, 8b |
| History (HistoryV2) | Table; details replace the table | Rebuild: details on the right | `Views/HistoryView.*`, `Views/CommitView.*` | 6a |
| Cherry-pick, Revert, Copy hash | None | New | `Views/CommitView.*` | 6a |
| Branches | Ref tree, disabled Checkout | Rebuild: comparisons, Switch, cleanup | `Views/BranchesView.*`, `RefsViewModel.cs` | 6b |
| Stashes | List, filter, empty text | Restyle | `Views/StashesView.axaml` | 6c |
| Trust prompt | Path and two buttons | Rebuild: remote, hooks | `Views/TrustView.*` | 7a |
| First launch | "No repositories yet" | Rebuild | `Views/RepositoriesView.axaml` | 7a |
| Merge conflict | Conflict badge only | New | `Views/ConflictView.*` | 7b |
| Refused push | None | New | `Views/WorkspaceView.*` | 7c |
| Protected branch notice | None | New | `Views/ChangesView.axaml` | 8b |
| ReleaseFlow, WorkflowSetup | None | New | `Views/ReleaseFlowView.*`, `Views/WorkflowSetupView.*` | 8b, 9 |
| Search (Ctrl K) | Flyout: repositories, branches, commits | Rebuild: centred palette with actions | `Views/QuickJumpView.*`, `QuickJumpViewModel.cs` | 10a |
| Platforms | Built | Done, pending checks on macOS and Linux | `Views/TitleBarView.*` | 2 |

## 3. Features the design does not show

All stay, styled with the same tokens.

| Feature | Where it will live |
| --- | --- |
| Pin a repository | Pin button in the home table's repository cell and a small mark in the sidebar. Pinned rows stay first. Filter chip: Q14. |
| Remove from RepoLark | **⋯** menu beside Open in the home table |
| Sorts "Recently used" and "Most changes" | Extra items in the Sort list (Q14) |
| Filter files, tree view, show untracked | One slim row above the file list's header |
| Stage shown and Unstage shown | The header check box acts on the files shown, and its label says so |
| Badges R, T, U and ! | The state word at the right of each row: Renamed, Type changed, New, Conflict |
| Commit description, Ctrl+Enter, "why the button is off" | Commit box, as now |
| Amend (disabled today) | Stays a disabled check box (Q15) |
| Previous and next hunk, +/− counts, diff notices | Diff header, before Discard file. Notices stay centred in the diff pane. |
| History search, commit type, Clear, Load more, count | Toolbar above the commit list; Load more below it |
| Graph lanes, several ref chips with "+n" | Kept in the commit list |
| Compare two commits, commit file filters, commit diff | Details panel. Opening a file widens the panel to show its diff, with "← History" back. |
| Remote branches, tags, submodules, ref filter | Sections under the local branch list |
| Stash filter | Above the stash list |
| Refresh and F5 | Icon button beside Fetch, application menu |
| Cancel a running operation | Status bar, beside the progress text |
| Active branch and sync, Git version, OS | Status bar, between the left and right text the design shows |
| Error notes with Git's message, Try again | Kept inline where they are |
| Application menu (☰ and macOS menu bar) | Kept; gains Settings |
| Resizable sidebar, file list and diff splitters | Kept |
| Tooltips, automation names, live status text | Kept |

## 4. New logic

Core holds types and pure rules. Git commands go in `RepoLark.Git`, files in
`RepoLark.Infrastructure`. All tests use disposable repositories and local bare remotes.

| Area | Core types | Services | Tests |
| --- | --- | --- | --- |
| Settings store (3a) | `AppSettings`, `ISettingsStore` | `JsonSettingsStore` (`settings.json`); theme and tree choice move from `workspace.json` | Unknown keys kept; an invalid value falls back alone; damaged file backed up; migration; export leaves out trust, identities and commands |
| Git identity (3c) | `GitIdentity`, `FolderIdentity` | `GitConfig`: reads and writes only name, email, signing and `includeIf "gitdir:…"` | Against a temporary global config: other keys untouched; folder identity applies; repository config wins |
| Network (4a) | `IRemoteSync`, `FetchResult`, `SyncFailure` (sign-in, refused, offline, other) | `GitRemoteSync`: fetch, fast-forward pull, push, clone, progress | Against bare remotes: each command, cancel, refused push, missing remote, failure classification |
| Bulk pull (4a) | `BulkPullPlan` (pull, or skip with a reason) | Uses `IRemoteSync` | Diverged, dirty, sign-in, no upstream, detached, merge in progress, Stop part way, state changed after planning |
| Repository folders (4c) | `RepositoryFolder`, `TrustRule` | `RepositoryScanner` (finds `.git` without running Git) | Linked folders cannot escape a trusted one; `.git` files; skipped dependency folders; depth limit |
| Watching (5a) | None | `RepositoryWatcher`, 300 ms debounce | Burst gives one event; overflow forces a read |
| Hunk staging (5b) | `DiffHunk`, `PatchBuilder` | `StageHunkAsync`, `UnstageHunkAsync` with `git apply --cached` | One of two hunks; unstage one; CRLF; no final newline; new, deleted and renamed files; non-UTF-8 name; stale diff refused |
| Discard and undo (5c, 5d) | `UndoEntry`, `DiscardRecord` | `DiscardStore` (copies under app data), `DiscardAsync`, `RestoreAsync` | Byte-for-byte restore of staged, unstaged, untracked and binary; expiry; refusal when the file changed since; failed save means no discard |
| Undo commit, switch, move (5d, 6b) | `UndoEntry` | `update-ref` with the expected old value; `switch` | Only when HEAD is still where we left it; first commit; pushed commit |
| Cherry-pick, revert (6a) | None | Writer methods | Clean, conflict aborts until 7b, merge commit |
| Merged-branch cleanup (6b) | `MergedBranches` rule | Read ancestry, delete with the expected tip | Excludes current, base, stage and worktree branches; undo restores tip and upstream; tip moved since the list |
| Conflicts (7b) | `ConflictState`, `GitOperation` | Take a side, finish, abort | Merge and rebase sides; delete against modify; binary; abort restores the start |
| Workflows (8a) | `Workflow`, `Stage`, `ReleaseSettings`, `BranchPattern`, `WorkflowRules` | `JsonWorkflowStore` (`workflows.json`); assignment in settings | Empty and duplicate branches, one `*`, newest match, missing stage, unique ids, version field |
| Import and export (8a) | `WorkflowImport` | Same store | Round trip; no paths or repository names; invalid file changes nothing; replace or keep both; size limit |
| Waiting counts (9a) | `StageWaiting`, `ReleaseState` | `GitReleaseReader`, with the spec's two commands | The spec's seven: new commits; merge; new after merge; cherry-pick; squash (0); one new after squash; merge after squash (0) |
| Releases (9a) | `TagFormat`, `NextVersion` | Newest matching tag, count, age | No tag; non-matching tags; `feat`, breaking and other; limit boundary |
| Missing commits (9c) | `MissingCommit` | `merge-tree --write-tree --merge-base`, cached by (commit, first-stage commit); Git 2.40 check | The spec's seven, plus a commit without a parent and old Git leaving the check out |
| Review request (9b) | `ReviewRequestUrl` | Needs owner and repository from the remote URL, without credentials | Each host type, self-hosted, branch names that need encoding, unknown host |
| Search and shortcuts (10) | `Shortcut`, conflict rule | None | Order (current repository actions first), duplicates refused, reserved keys |

I ran the spec's waiting and missing commands in disposable repositories with Git 2.56. They behave as
described, with two things to note:

- After a squash, one new commit shows **3**: the two squashed ones and the new one. The spec expects
  old commits to be counted again, and the test will assert 3.
- A hotfix that is later reverted on the same stage is still listed as missing, although its net effect
  is nothing (Q21).

## 5. Data safety

| Action | What could lose work | Prevention |
| --- | --- | --- |
| Discard file or hunk | Git keeps no copy of uncommitted or untracked content. A new file is deleted. | Copy the file and its index blob to app data **before** acting; if the copy fails, ask to confirm and offer no Undo. Rebuild the diff and refuse if the file changed since it was shown. Keep copies 1, 7 or 30 days. |
| Undo of a discard | Restoring over edits made afterwards | Restore only if the file still matches what discard left. Otherwise ask, or write the copy beside it. |
| Undo of commit, switch or move | Moving a branch that has since changed, or has been pushed | `update-ref` with the expected old value. No Undo once pushed. Never `reset --hard`. |
| Switch branch | Git overwrites **ignored** files without warning | Do not force. Pass the no-overwrite-ignore option where the command has one, and prove it in a test. |
| Bulk pull | Merging over local work; autostash from the user's config; pulling a repository that changed since it was listed | Fetch, read status again, then `merge --ff-only` with autostash and ignore-overwrite off. Skip dirty, diverged, sign-in, detached and mid-merge repositories, each with its reason. One at a time per repository. Stop never kills a merge part way. |
| Pull with merge or rebase | Conflicts left half done; rebase rewrites local commits | Enabled only once the conflict screen exists (7b). Record the old HEAD. Abort is always available. |
| Keep mine / Take the other | During a rebase Git's "ours" and "theirs" are swapped | Map the buttons by operation and test both. Keep the conflicted content so a choice can be redone until Finish. |
| Direct merge | Pushing to a shared branch; merging an outdated branch | Fetch, then confirm, naming both branches, the count and the exact commits. Plain push, so the remote refuses if it moved. Never delete the source. How to merge without touching the working copy: Q19. |
| Delete merged branches | Deleting the only reference to commits | Local branches only. Verify ancestry at deletion time and delete with the expected tip. Exclude current, base, workflow stages and branches checked out in a worktree. Undo restores tip and upstream. |
| Force push | Overwriting other people's commits. A background fetch moves the tracking ref, which would defeat a bare `--force-with-lease`. | Off by default. Pass the exact commit shown in the confirmation as the lease. Never plain `--force`, never a protected branch. |
| Stop trusting, Remove, settings restore | Losing lists the user built | Nothing on disk is deleted. Undo in the message bar. |
| Git identity | Damaging the user's global config | Write only the named keys through `git config`; tests use a temporary config file. |
| Clone, Cancel | Removing an existing folder | Clone only into a folder that does not exist, and clean up only what this clone created. |

## 6. Platform risks: custom title bar

The bar is built, using `WindowDecorationProperties.ElementRole` and `WindowDecorations`. I have not
checked it by hand on any platform for this plan, and I can only run Windows.

| Platform | Risk | How it will be checked |
| --- | --- | --- |
| Windows | Snap layouts on the custom maximize button; content cut off when maximized; top-edge resize; mixed-DPI monitors; more title bar buttons crowding 960px | You or I on Windows 11 at 100%, 125% and 200% |
| macOS | Spec §8 names `ExtendClientAreaChromeHints`, which Avalonia 12 does not have; full decorations are used instead. Traffic lights may sit off centre in a 40px bar. Full screen hides them. ⌘, needs a menu bar item. | Needs your Mac |
| Linux | Drawn decorations on X11 are marked experimental (`AVALONIA_X11_CSD`). The app uses the X11 backend, so Wayland means XWayland. Resize edges and double-click differ by window manager. | Needs GNOME and KDE, on X11 and Wayland |

Other platform limits outside the title bar, for the same "stop and ask" rule:

- Avalonia has in-window notifications but no operating system notifications (Q9).
- "Interface size" needs a layout scale, which does not scale pop-ups and menus by itself.
- A native Git credential window can appear during a fetch. A background fetch must suppress it.

## 7. Questions

### Needed before step 1

1. **Branch.** May I commit `docs/ui-spec.md` and this plan, and point `feature/ui-redesign` at `main`?
   That discards the old branch's 16 commit hashes (their content is on `main`). Or should I use a new
   name, such as `feature/ui-v2`?
2. **PNGs.** AGENTS.md and your instructions say to compare with `design/*.png`, and there are none.
   Will you export them, or shall I render screenshots from the HTML? Should `design/` stay ignored?
3. **Scope.** The spec needs much new Git and service logic, listed in section 4. AGENTS.md allows that
   only if this plan says so. Do you approve all of section 4, or should some move to a later release?

### Conflicts with CONTRIBUTING.md, RepoLark-Plan.md and AGENTS.md

4. RepoLark-Plan postpones bulk pull; the spec includes it. Is the spec right, and should the plan and
   PRODUCT.md be updated?
5. RepoLark-Plan requires naming the branch and paths before a destructive operation, and excludes
   permanent file deletion from the MVP. The spec discards without asking by default and relies on
   Undo. Which applies?
6. RepoLark-Plan says never to run Git automatically in discovered folders. The design says RepoLark
   "lists every repository it finds inside these folders, including new ones". Does adding a repository
   folder also trust it, after a confirmation, or are found repositories listed without status until
   trusted?
7. RepoLark-Plan names SQLite; the spec says JSON, which the code already uses. Confirm JSON.
8. AGENTS.md says errors never use modal dialogs, and it points to "spec section 6" for chrome, now
   section 8. Should confirmations (direct merge, trust a folder, force push) be overlays inside the
   window? May I fix the section number?

### Conflicts and gaps in the spec and design

9. **Notifications, updates, logs, diagnostics.** None exist. OS notifications need platform code
   (options: per-platform code, a new package, or in-window only). Update checks need a network call to
   GitHub. Are all of these in this refactor?
10. **Branch names in templates.** The spec forbids hard-coding `dev`, `qa`, `uat` or `main`, but its
    templates (Trunk, Gitflow, Environments) need suggested names. Are editable template defaults
    allowed? The design's Environments template uses `dev`, `staging`, `production`.
11. **Commit titles without a workflow.** Spec §3 shows the type picker only when the workflow uses
    conventional titles. Settings offers "Conventional" for repositories without one. Should the picker
    show there too?
12. **Base branch.** Without a workflow, "already merged" needs a base. Use the remote's default branch
    (`origin/HEAD`)? With a workflow, is it the first stage?
13. **Sync button states.** The spec has none for no upstream, detached HEAD or a gone upstream.
    RepoLark-Plan requires publishing a branch. Should the button read "Publish branch"?
14. **Home filters and sorts.** The spec lists five filters and three sorts. The app also has a Pinned
    filter and "Recently used" and "Most changes" sorts. Keep them as extras? Does "Problems" include
    "Folder not found" and "Cannot read status"?
15. **Amend.** It is a disabled check box today and the spec does not mention it. Keep it disabled, or
    build it?
16. **Force push.** There is a setting but no screen says where force push is offered. In the refused
    push state, when "Ask each time" is on?
17. **Release action.** The design has "Draft release 2.4.0"; spec §4 describes no tagging or release
    notes. What should the button do?
18. **Undesigned input.** Clone (URL and folder), Cherry-pick (new branch name), "Cherry-pick to…"
    (target), Import's replace-or-keep, and the direct-merge confirmation have no design. May I build
    them as small overlays with the same tokens?
19. **Direct merge.** Merging without touching the working copy (`merge-tree` and `commit-tree`) does not
    run merge hooks, and AGENTS.md says to respect hooks. A temporary worktree runs them, but hooks may
    fail there. Which?
20. **Remote name.** The spec's commands say `origin/`. Which remote should a repository without
    `origin`, or with several, use?
21. **Missing commits.** Is listing a reverted hotfix acceptable (Not needed hides it)? Merge commits are
    excluded, so a fix made only while resolving a merge is not reported. Acceptable?
22. **Git environment.** The app removes every `GIT_*` variable, including `GIT_SSH_COMMAND` and
    `GIT_ASKPASS`. Some people sign in that way. Keep those two for network commands?
23. **Unreleased.** Is the "newest" matching tag the highest version or the latest one reachable from the
    last stage? Is age measured from the commit date?
24. **Uncommitted in bulk pull.** Do untracked files alone count as uncommitted changes?
25. **Sizes.** The design differs from the spec or the app: diff line 21 against 22; sidebar second line
    12 against 11; sidebar group names not upper case; history row 48 (app 40); home row 54 (app 60).
    Follow the spec where it gives a number and the design elsewhere?

## 8. Steps

Each step is one conventional commit. After each: Release build, all tests, a light and dark comparison,
then I stop and report. Core tests come before the UI that uses them. A setting appears in Settings only
in the step that makes it work, so there are no dead switches.

| Step | Build | Tests to add | How you check |
| --- | --- | --- | --- |
| **1** Tokens, fonts, theme, control styles | Three tokens; switch, segmented control, tri-state check box, message bar, warning box; missing icons. Fonts and theme switching exist. | Every token in both themes; contrast of text pairs; new control states | Toggle the theme; hover, focus and disabled states |
| **2** Title bar, tab strip, status bar | v2 sizes, texts and status layout | Layout per platform style; status left and right text | Drag, double-click, snap and resize on your OS; many tabs |
| **3a** Settings store | `AppSettings`, JSON store, migration (Q7) | Section 4 | No visible change; theme and tabs survive the upgrade |
| **3b** Settings screen | Tab, title bar button, Ctrl ,, sections, search, Reset, message bar with Undo. General (startup), Appearance, Safety (trusted list), Shortcuts, About (version) | Open and close; search; Reset; each appearance setting applies | Change each setting, restart, compare with both Settings designs |
| **3c** Git settings and hosts | Identity, identity by folder, signing, Git program, hosts | Temporary global config; host types | Your global Git config changes only in the named keys |
| **4a** Remote operations (no UI) | Fetch, fast-forward pull, push, clone, failure types, bulk plan | Section 4 | Test results only |
| **4b** All repositories | New table, filters, sort, selection, action bar, Fetch all, bulk pull with progress and Stop, Clone | Filters, sorts, selection; skip reasons | Pull several throwaway clones, including a diverged and a dirty one |
| **4c** Repository folders | Scanning, folder trust (Q6), Add folder, clone target | Section 4 | Add a folder holding several clones |
| **5a** Workspace shell | Sidebar groups and rail, header, Fetch with time, sync button (push; fast-forward pull), file watcher | Button states; rail remembered; external edit appears | Edit in another editor; push and pull a throwaway clone |
| **5b** Changes and hunk staging | One list, tri-state boxes, hunk cards, wrap, spacing options | Section 4, then list and card states | Stage one of two hunks and check with `git diff --cached` |
| **5c** Discard and undo | Discard file and hunk, discard store, retention setting | Section 4 | Discard staged, unstaged and new files, then Undo |
| **5d** Commit box | Type, count, commit and push, undo commit | Message building; undo rules | Commit, Undo, commit and push |
| **6a** History | Details panel, Copy hash, Cherry-pick to…, Revert (a conflict aborts until 7b) | Section 4; kept search, filters, compare | Compare with HistoryV2 |
| **6b** Branches | Comparisons, Switch with Undo, cleanup with Undo | Section 4 | Delete merged branches in a throwaway clone, then Undo |
| **6c** Stashes | Restyle | Empty and filtered states | Light and dark |
| **7a** Trust and first launch | Trust panel with remote and hooks, read without running Git; View hooks; three first-launch choices | Nothing runs before trust | Open an untrusted clone with a hook |
| **7b** Conflicts | Conflict screen; merge or rebase pull for diverged branches; pull setting | Section 4 | Make a conflict, resolve it, and abort another |
| **7c** Refused push | Notice under the header, "Pull, then push again", "See the commits", force push setting and replacing (Q16) | Section 4 | Push from two clones |
| **8a** Workflow model | Types, validation, store, import, export | Section 4 | Read an exported file |
| **8b** Setup screen | Templates, stages, repository assignment, Undo; protected-branch notice and lock, with move changes to a new branch; commit types per workflow | Autosave, Undo, notes per repository | Compare with WorkflowSetup; edit on a protected branch |
| **9a** Waiting counts | Git reader, releases, next version | The spec's cases | Test results only |
| **9b** Release flow | Tables, filters, details, Copy list, review request, direct merge, release action (Q17) | Cell texts; no push without confirmation | Compare numbers with `git rev-list` on a throwaway repository |
| **9c** Missing commits | Check, flag, Not needed, merge back, cherry-pick, note beside Git program | The spec's cases | Add a hotfix on the last stage |
| **9d** Editor setting | Settings > General "Open files and repositories in": system default, detected editors, custom command; "Open in editor" uses it | Detection; a custom command is run with an argument list, never imported | Open a conflicted file in the chosen editor |
| **10a** Search | Centred palette with actions and views | Order, arrows, Enter, Esc | Ctrl K from each screen |
| **10b** Shortcuts and accessibility | Rebinding, focus order, focus ring, names, scaling; notifications and About extras (Q9) | Keyboard-only paths | Use the app without a mouse, at 125% and 200% |
| **10c** Final pass | Compare every screen; update README, DESIGN.md, PRODUCT.md, RepoLark-Plan; run `build/publish.ps1` | Full run | Walk each design in both themes, on each OS |
