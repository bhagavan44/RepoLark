# UI spec: RepoLark (v2)

Build target: Avalonia UI on .NET, one codebase for Windows, macOS and Linux.
This replaces the first version of this spec. Visual source of truth: the exported v2 design in `design/`. Where this spec and the design disagree, ask; do not guess.

All repository names, branches, commits and workflows in the design are sample data. Never hard-code a branch name such as `dev`, `qa`, `uat` or `main` anywhere in the app.

---

## 1. Screens

| Screen | Design file | Purpose |
|---|---|---|
| Workspace | `WorkspaceV2` | One repo per tab: Changes, History, Branches, Stashes, Pull requests, Remotes |
| History | `HistoryV2` | The History view of the workspace, in the light theme |
| All repositories | `RepositoriesV2` | Home tab, first page: every repo, with actions on several at once |
| Release flow | `ReleaseFlow` | Home tab, second page: what is waiting at each stage, grouped by workflow |
| Set up workflows | `WorkflowSetup` | Define workflows and choose which repos follow them |
| Settings | `Settings`, `SettingsAppearance` | App preferences. The two files show the Git section in light and Appearance in dark; open the HTML to reach the other sections |
| States | `StatesV2` | Trust prompt, merge conflict, refused push, first launch, bulk progress, protected branch |
| Platform chrome | `Platforms` | Title bar on macOS, Windows and Linux (unchanged from v1) |

The home tab (grid icon) is always first and cannot be closed.

---

## 2. Design tokens

Put these in `Themes/Tokens.axaml` as `ThemeDictionaries` keyed `Light` and `Dark`. Every color in the app comes from a token; no hex values in views.

| Token | Dark | Light | Used for |
|---|---|---|---|
| `Bg` | `#0E1014` | `#F4F5F7` | Window background, inputs in dark |
| `Chrome` | `#14171D` | `#ECEEF2` | Title bar, tab strip, sidebar, status bar |
| `Panel` | `#181B22` | `#FFFFFF` | Main content area, active tab, table body |
| `Panel2` | `#1F232C` | `#F5F6F8` | Table headers, count pills |
| `Input` | `#0E1014` | `#FFFFFF` | Text boxes, search |
| `Border` | `#2A2F3A` | `#D9DDE4` | All 1px dividers and outlines |
| `Text` | `#E7E9EE` | `#171A21` | Primary text |
| `Muted` | `#A0A7B6` | `#4D5464` | Secondary text, labels |
| `Faint` | `#8A92A3` | `#5A6272` | Paths, hints, placeholders |
| `Accent` | `#2F6FEB` | `#2563EB` | Primary buttons, active tab underline |
| `AccentFg` | `#7AA7FF` | `#1D4ED8` | Links, selected text and icons, refs |
| `OnAccent` | `#FFFFFF` | `#FFFFFF` | Text on Accent |
| `Selection` | `#22304A` | `#DCE7FD` | Selected list row / file / filter chip |
| `Added` | `#3FB950` | `#1A7F37` | "Added", + diff sign |
| `Modified` | `#E3B341` | `#8A5A00` | "Modified", changed counts, dirty dot, past-limit ages, diverged |
| `Deleted` | `#FF7B72` | `#C9252D` | "Deleted", − diff sign, Discard, errors. Not for "to pull": being behind is not an error |
| `AddedBg` | `#3FB950` @ 13% | `#E6F6EA` | Added diff line |
| `DeletedBg` | `#F85149` @ 13% | `#FDECEC` | Deleted diff line |
| `HunkBg` | `#1B2333` | `#EEF3FD` | `@@` hunk header line |
| `ButtonBg` | `#232833` | `#FFFFFF` | Secondary buttons |
| `ButtonBorder` | `#353B48` | `#CDD2DB` | Secondary button outline |
| `FieldBorder` | `#707B90` | `#788291` | Resting text field outline, at least 3:1 against the field and surrounding surface |
| `WarnBg` | `#2B2618` | `#FFF6DF` | Protected-branch notice |
| `MessageBg` | `#E7E9EE` | `#1F232C` | Undo message, bulk action bar |
| `MessageText` | `#171A21` | `#FFFFFF` | Text on MessageBg |

All text/background pairs above meet WCAG AA (4.5:1). Keep it that way if you add tokens.

### Typography
- **Inter** for all UI text, including branch names, paths, hashes and counts. Use tabular figures (`font-feature-settings: tnum`, Avalonia `FontFeatures="+tnum"`) wherever numbers line up in columns.
- **JetBrains Mono** only for the diff body.
- Bundle both as embedded font resources (`avares://`); never rely on system fonts.

| Style | Size | Weight |
|---|---|---|
| Page title (All repositories) | 26 | Bold |
| Repo title (workspace header) | 20 | Bold |
| Section label (sidebar header) | 12, uppercase, 0.04em tracking | SemiBold |
| Body / list item name | 13 | SemiBold for names, Regular otherwise |
| Secondary line (branch, path) | 11 | Regular |
| Diff | 12, line height 22 | Regular (mono) |

### Spacing and shape
- 4px base grid. Common gaps: 4, 6, 8, 10, 12, 16, 20, 32.
- Radius: 4 (badges), 6 (small buttons, list rows), 7 to 8 (inputs, buttons), 10 to 12 (cards, tables), 13 to 16 (pill chips).
- Borders are always 1px `Border`.
- No shadows, gradients or blur. Flat surfaces separated by borders.

---

## 3. Layout

| Region | Height | Notes |
|---|---|---|
| Title bar | 40 | Custom-drawn, see section 8. Holds the search button, theme toggle and settings button |
| Tab strip | 44 | Home tab (44 wide), repo tabs (210 wide), "+" (44 wide); scrolls when full |
| Body | fill | See below |
| Status bar | 28 | Last fetch or current progress on the left, open count on the right |

Minimum window size: 960 × 600.

### Workspace
- **Sidebar**, about 264 wide, collapses to a 48 rail with the panel button; remember the choice. Filter box, then repos grouped by parent folder. Each row: name, branch, ↑ahead ↓behind in `Muted`, ● and changed-file count in `Modified`. Click opens the repo or focuses its tab.
- **Header**: name and path, branch button (lock icon when protected; opens Branches), Fetch with the time of the last fetch (and, with several remotes, a menu to fetch another), and one sync button that names the next step:

| State | Button | Style |
|---|---|---|
| Behind only | Pull 3 commits | Primary |
| Ahead only | Push 2 commits | Primary |
| Both | Pull 1, then push 1 (merges or rebases as set in Settings) | Primary |
| Neither | Up to date | Disabled |

- **Changes**: file list and commit box on the left (about 370 wide), diff on the right.
  - One list of files. The checkbox shows the Git index: ticked = fully staged, dash = some hunks staged, empty = not staged. The header checkbox stages or unstages everything.
  - The diff is split into hunk cards, each with "Stage hunk" / "Staged. Unstage" and Discard. Staged cards have an `Accent` border. "Wrap lines" is on by default and remembered. "Split view" shows old and new lines side by side, is off by default and remembered, and needs a diff at least 600 wide.
  - Commit box: type picker (only when the repo's workflow uses conventional titles), summary with characters left out of 72, description, "Commit n files" and "Commit and push".
  - On a protected branch with changes, show the notice with "Move changes to a new branch" and disable "Commit and push".
  - A binary file or Git LFS pointer shows its versions in place of the lines: what changed in words, then both sides next to each other, or stacked under 520 px. Images lie on squares of `Panel` and `Border`, with Fit and Actual size. A side without an image says why. A notice names the command for Git LFS content that is missing. "Show text diff" switches back.
- **History**: commit graph, title, ref labels, author, time; the selected commit's details on the right with Copy hash, Cherry-pick to… and Revert.
- **Branches**: a notice listing local branches already merged, with "Delete merged branches"; then local branches in a tree of folders that follow their names, each with its comparison and Switch. Branches whose upstream is gone are highlighted, counted in a notice with "Show only affected locals", and left out of "Delete merged branches"; "Review deletion…" on each opens the Delete dialog. When the local branch has commits outside the remote default branch, the dialog says how many. Keep the tip in Recover lost commits and offer Undo. A ⋯ menu per row holds Rename, New tag and Delete. Rename and New tag open a form under the header. Deleting a branch asks in a small dialog, with no commit details, and says why when it cannot be deleted; a failure closes it and shows in the view. Deleting a tag opens a preview under the header. Local branch rows are as compact as remote branch and tag rows. Below them, shown only when there is a linked worktree, Worktrees lists each one but not the main one, in folders that follow its branch name, with what it has checked out, its path, and whether it is this one, locked or missing. Add worktree… (also "Open in a new worktree…" in a branch's ⋯ menu) opens a form that shows the real folder, branch, commit and what is not copied. Remove… opens a review that says what goes and what stays, names ignored files before they can be deleted, and otherwise says what blocks it. Clear missing entries… lists exactly the entries that go. Then Submodules lists each with its state in words, recorded and checked-out commit and source, and Update… and Open; it says when changes were not looked for because the submodule is not trusted. The review under the header has a checkbox per submodule, none ticked when there are several, with what is contacted, addresses that differ and what is left behind, or what blocks it. While it runs, each shows its own progress and result, with Stop this one and Stop all. "Try failed ones again…" opens a new review. Remote branches and tags follow in a tree.
- **Stashes**: list; empty state "No stashes in this repository." The selected stash's files and diffs are on the right with Apply… and Pop…. These and Stash changes… open a review under the header with the exact files, and for the first two the conflicts to expect, whether staged changes are staged again, and what blocks it.
- **Pull requests**: shown once a remote is on a host with an account. Open pull requests with branches, draft, review and checks, and Load more. On Azure DevOps each also has its reviewers with their votes, and its policies and pipeline runs, those with a run as links. With several repositories and no clear default, the user chooses one first. Read only when the view opens or on a button. New pull request… opens a review under the header; a branch that is not fully pushed leads to Push there. On Azure DevOps it has a checkbox for each reviewer to offer.
- **Remotes**: the last tab. Remote addresses lists each remote with its fetch and push address, Fetch and a ⋯ menu for Rename, Change address and Remove, and Add remote… adds one; the form shows what is touched, says that nothing is contacted, and never shows a stored secret.
- **Recover lost commits…**, a link in Branches and beside the empty History details: takes the place of the commit list and shows what Git's logs still know, or the commits RepoLark keeps. Each entry says whether a branch has the commit, only the log does, or it is deleted. The selected one is compared with HEAD and recovered as a new branch without switching to it.

### All repositories
- Page switch (Repositories / Release flow), Fetch all, Clone, Add folder.
- Search by name, branch or host. Filters: All, Pinned, Uncommitted, To push, To pull, Problems (sign-in expired, diverged or unreadable), Conflicts, Missing (folder gone or changed), Stale (not read, or the last read failed). A group box appears once a group exists. Sort: Needs attention first (default), Name, Last commit.
- Columns: checkbox and repository (group and folder below), branch, local changes (file count, kinds below, or the last check time when stale; "Unknown" before a read), remote (state in words, host below), last commit, Open / Go to tab / Locate.
- Selecting rows shows the action bar: Pull, Fetch…, Open in tabs, clear.
- Fetch… opens a panel with one row per repository (linked worktrees share one): the remote, its address without credentials and the last fetch, or why it is left out. Results stay in the corner panel, what needs attention first, with a summary in words. "Try the failed ones again…" opens a new review.

### Release flow
- One table per workflow, under the workflow's name and stage path, with an Edit link. Columns come from that workflow's stages: "Waiting on <stage>" for each stage, "Unreleased on <last stage>" and "Last release" when the workflow tags releases.
- A cell shows the count and its destination ("4 for main") and the age. Past the stage's limit, the age reads "Waiting 16 days" in `Modified`.
- Other cell texts: "Nothing", "All released", and "No branch" when the repo lacks that stage's branch.
- Under a repo's name, "1 commit not on dev" with a warning icon in `Modified` when a later stage has a change the first stage lacks (see Missing commits in section 4). Selecting it lists those commits on the right, each with Not needed, and offers the merge back or Cherry-pick.
- Fetch all, beside Edit workflow, fetches every repo of the open workflow tab from the remote it is compared with, without sign-in windows. It reads Stop while it runs.
- Filters: All, Past limit and Missing commits. Repos without a workflow are listed in one row at the bottom with Assign.
- Selecting a cell lists its commits on the right, with the next action and Copy list.

### Set up workflows
- Left: the user's workflows and templates (Trunk, Two branches, Gitflow, Environments, Start blank).
- Middle: name, stages (branch, days before flagging, move earlier or later, remove), Add stage, how changes move, commit titles, and release tagging with a tag format and live example.
- Right: every repo with a checkbox and a note: "All branches found", "No uat branch", "Uses Gitflow", "No workflow yet", or "No workflow yet, branches match".
- Changes save as they are made. Deleting a workflow, removing a stage or moving a repo out of another workflow offers Undo.

---

## 4. Workflows

A workflow describes how changes reach a release. A repo follows one workflow or none, and everything else in the app must work with none.

```json
{
  "version": 1,
  "workflows": [
    {
      "id": "b0c7…",
      "name": "Test environments",
      "stages": [
        { "id": "s1", "branch": "dev", "flagAfterDays": 14 },
        { "id": "s2", "branch": "qa", "flagAfterDays": 7 },
        { "id": "s3", "branch": "main", "flagAfterDays": 14 }
      ],
      "moveBy": "reviewRequest",
      "commitTitles": "conventional",
      "release": { "enabled": true, "tagFormat": "v{major}.{minor}.{patch}" }
    }
  ]
}
```

`moveBy` is `reviewRequest` or `directMerge`. `commitTitles` is `conventional` or `any`. Which repo follows which workflow is stored in the user's settings, not in this file.

### Rules
- **Stages:** at least one, in order, with unique ids. A branch is a full name or contains one `*`. Block empty and duplicate branch names with an inline message.
- **Patterns:** when `*` matches several branches in a repo, use the one with the newest commit and show its real name in the details panel.
- **Missing stage:** show "No branch" and compare with the next stage that does exist.
- **Waiting:** compare the fetched remote branches, never local ones.
  1. If `git diff --quiet origin/<next> origin/<stage>` finds no difference, nothing is waiting. This also covers a squash that brought everything across.
  2. Otherwise count `git rev-list --count --cherry-pick --right-only --no-merges origin/<next>...origin/<stage>`, and list the same commits in the details panel.
  - This is exact when stages move by merge commit or fast-forward, and it leaves out commits that were cherry-picked unchanged.
  - After a squash between stages, older commits are counted again until the next normal merge. Show that count as it is; do not guess which commits to hide.
  - Core tests, each in a disposable repository: new commits; merge; new commits after a merge; cherry-pick; squash (0); one new commit after a squash; normal merge after a squash (0).
- **Missing commits:** changes made directly on a later stage, such as a hotfix on `main`, that the first stage lacks. Without a merge back, a later release can undo them. Workflows with one stage skip this check.
  1. Candidates: `git rev-list --no-merges origin/<first>..origin/<later>` for each later stage.
  2. For each candidate, try it on the first stage without touching any files: `git merge-tree --write-tree --merge-base=<commit>^ origin/<first> <commit>`. If the resulting tree equals the tree of `origin/<first>`, the change is already there: leave it out. A different tree or a conflict means it is missing.
  - Do not use a plain commit count here. It wrongly reports commits that were cherry-picked or squashed between stages.
  - List a commit once, under the earliest later stage that has it.
  - If the first stage has since changed the same lines, a commit can be reported although it was dealt with. Not needed hides that commit for that repo, with Undo; store its hash in the user's settings.
  - The main action merges the later stage back into the first one, as a review request or a direct merge according to the workflow. Cherry-pick creates a new branch from the first stage with the commit on it; never commit to a stage directly.
  - Run it after a fetch, off the UI thread, and cache each result by commit and first-stage commit.
  - `--merge-base` needs Git 2.40 or later. With an older version, leave the check out and say so beside Git program in Settings.
  - Core tests, each in a disposable repository: normal merge; cherry-pick forward; squash forward; a real hotfix (reported); hotfix brought back by cherry-pick or squash; first stage changed the same line differently (reported); after a merge back.
- **Between stages, merge; do not squash.** Under "Moving to the next stage", the help text for Review request ends with "Use a merge commit, not a squash, so the counts stay exact." Squashing a feature branch into the first stage is fine.
- **Never delete a stage branch:** merged-branch cleanup leaves out every workflow stage, and Direct merge keeps its source branch.
- **Unreleased:** commits on the last stage since the newest tag that matches the tag format. With no matching tag, count from the first commit and show "No release yet".
- **Age:** days since the oldest waiting commit was committed. Flag it when it is greater than the stage's limit.
- **No release tagging:** leave out the last stage's column and "Last release". Changes count as delivered when they reach the last stage.
- **Next version:** suggest one only for conventional titles. A breaking change raises major, `feat` raises minor, anything else raises patch. The user can always change it.
- **Review request:** opens the host's new-request page in the browser with both branches filled in. Say "merge request" for GitLab and "pull request" for GitHub, Azure DevOps and Bitbucket. For an unknown host, offer Copy list only.
- **Direct merge:** confirm first, naming both branches and the commit count. Never push without that confirmation.
- **Protected branches:** treat every stage of a "review request" workflow as protected. Repos with no workflow get no warning; if the remote refuses a push, show the refused-push state.
- **Commit titles set to `any`:** hide the type picker and make no version suggestion.

### Import and export
- Export writes every workflow to one file in the format above, with no repo names, paths or credentials.
- Import is data only and never runs anything. Validate the whole file first; if it fails, name the problem and change nothing.
- If an imported name already exists, ask whether to replace it or keep both.

---

## 5. Behaviour

- **Trust:** before running any Git command in a repo for the first time, show the trust prompt with folder, remote and hooks. Without trust, run nothing.
- **Undo:** discarding, committing, switching branch, moving changes and deleting merged branches show a message with Undo. Save what is needed to restore before acting, and keep discarded work for the period set in Settings; if that is not possible, ask for confirmation instead and do not offer Undo.
- **Recovery refs:** before a write that leaves a commit without a branch, such as an amend, reset, rebase, removing a worktree or updating a submodule, keep that commit under `refs/repolark/recovery/<UTC time>-<short id>-<kind>`. Create the ref only if it does not exist, read it back, and stop the write when either fails. Never push these refs or show them as branches, tags or history labels. List them under Recover, with what made them. Never remove one automatically, unless the write it was made for certainly did not happen and the branch still has the commit; the user can, after confirming.
- **Amend:** a check box beside the commit button, off with the reason when there is no commit or something is stopped part way. While on, the message boxes hold the message of the latest commit; the draft stays apart and comes back unchanged. The button opens a review under the header with the commit it replaces, its parents, what is staged on top, the resulting files and the remote branches that have it as of the last fetch. A commit that a remote may have needs its own confirmation. Never offer to force a push.
- **Reset:** a button on a commit in History and on an entry in Recover, never one click. It opens a review under the header with three ways in plain words: soft, mixed and hard. Each says what happens to the branch, what is staged and the files. Start with the one that keeps the most; never choose hard for the user. Show both full commit IDs, the commits that leave and come in, the affected files, and whether a remote had the leaving commits as of the last fetch. For hard, list every uncommitted change that would be lost, say that no recovery ref brings it back, and ask for its own confirmation. Block hard, with the reason, when an untracked or ignored file is in the way, a submodule would change, or the effect is uncertain. Offer Undo only when it restores exactly the earlier state.
- **Edit commits:** a button on a commit in History, for that commit and all after it. Opens a review under the header with the commits now and afterwards side by side, the latest first. Reorder, combine and reword only; a commit never disappears. Show what it stands on, the first commit that changes, the first conflict expected or that it is not known, refs that stay behind and signatures that are lost. Commits a remote may have need their own confirmation. Never offer to force a push. Keep the old commit before writing, read the result back, and say when it is not as planned. Conflicts go to the conflict screen, where continue and abort work from what Git has, also after a restart.
- **App notice:** a line above every tab for what concerns the whole app: a workspace that cannot be opened, or an operation that a crash interrupted. Say what happened and what to do. It stays until dismissed, with a button that has a name and works from the keyboard.
- **Leftover lock:** when Git names a lock file, the error where it happened adds that another Git may be running and that RepoLark does not remove the lock. Offer no button that deletes it.
- **Bulk pull:** fast-forward only. Skip repos that have diverged, have uncommitted changes or need sign-in, and name each skipped repo with its reason. Show progress per repo, with Stop.
- **Pull:** fetches, shows the incoming commits, the changed files and any overlap with local changes under the header, and fast-forwards to the commit shown once confirmed. When both sides have commits, it shows both and the last commit in common first; merging or rebasing is a separate choice there, unless Settings makes it.
- **Push and publish:** show the destination, the commit and the outgoing commits under the header, with the remote (when there are several), the branch name there and whether to follow it on one line, and push that commit once confirmed. A destination with commits of its own is compared instead. A push cut off after it began says that its outcome is unknown and offers to check the remote.
- **Refused push:** stays under the header until resolved, says that nothing was lost, shows Git's message, and offers "Pull, then push again".
- **Merge:** a branch's ⋯ menu and the comparison with the upstream offer "Merge into" the current branch. A review under the header shows both parents, the merge base, the commits and files coming in, and any conflicts Git expects, before anything is merged.
- **Merge conflict:** replaces the file list. Per file: Keep mine, Take the other branch (by name), Resolve here…, Open in editor. Mark resolved stages a file as it is, and asks first while conflict markers remain. Finish merge is enabled only when every file is resolved. Abort names what it loses, and is refused when it cannot restore the start.
- **Resolve here:** takes the place of the diff. Yours and theirs side by side, the result below, all level when they scroll. One pane at a time under 640 px, and the result as a pane of its own under 470 px of height. Per conflict: Take yours, Take theirs, Take both, Edit, Undo. Saving, marking resolved and finishing stay separate. Cancel asks before choices are lost. Refuse a save once the file or its sides changed, and any file that cannot be written back byte for byte.
- **Search (Ctrl K / ⌘K):** repos, branches of the current repo, actions and views. Actions for the current repo come first. Arrow keys move, Enter runs, Esc closes.
- **Tabs:** closing focuses the tab to the left. Restore open tabs on launch.
- **Theme:** follows the OS until the user picks one, then remembers it.
- **Refresh:** watch open repos for file changes (debounced about 300 ms). Fetching in the background is a setting, off by default, and covers open repos only.
- **Long operations:** never block the UI thread. Disable the button that started the work and show progress in the status bar.
- **Keyboard:** Ctrl Tab / Ctrl Shift Tab for tabs, Ctrl W to close, Ctrl Enter to commit (⌘ on macOS). Everything is reachable by Tab with a visible 2px focus ring. When the control with the focus goes away, the focus returns to what opened it, or to the nearest list or field still shown, never to a button. Opening a card or panel puts the focus inside it.

---

## 6. Settings

Opens as a closable tab from the title bar button or Ctrl , (⌘ , on macOS). Sections on the left, one column of settings (max 820 wide) on the right, and a link to Workflows below the sections.

- Changes save as they are made; there is no Save button. A setting that differs from its default shows Reset.
- Search covers every section and shows results grouped as "Section: group".
- Removing a folder, identity, host or trusted entry offers Undo.
- Store settings as JSON in the platform app-data folder. Unknown keys are kept, invalid values fall back to the default, and a damaged file is backed up before it is replaced.

| Section | Setting | Options | Default |
|---|---|---|---|
| General | Repository folders | Add, remove | None |
| General | Clone new repositories into | Folder | First repository folder |
| General | When RepoLark opens | Restore my tabs, All repositories | Restore my tabs |
| General | Open files and repositories in | System default, detected editors, Custom command | System default |
| General | Open a terminal in | System default, detected terminals, Custom command | System default |
| General | Notify: a fetch, pull, push or clone finishes | On, off | On |
| General | Notify: a background fetch finds new commits | On, off | Off |
| General | Notify: commits wait past a workflow's limit | On, off | Off |
| Appearance | Theme | System, Light, Dark | System |
| Appearance | Interface size | 90%, 100%, 110%, 125% | 100% |
| Appearance | Code text size | 11, 12, 13, 14, 16 | 12 |
| Appearance | Tab width | 2, 4, 8 | 4 |
| Appearance | Wrap long lines | On, off | On |
| Appearance | Show spaces and tabs | On, off | Off |
| Appearance | Hide changes that only affect spacing | On, off | Off |
| Git | Name, Email | Text | From global Git config |
| Git | Different identity by folder | Folder, name, email | None |
| Git | Fetch in the background | Off, every 5 or 15 minutes, every hour | Off |
| Git | Forget branches deleted on the remote | On, off | On |
| Git | When you and the remote both have new commits | Ask me, Merge, Rebase | Ask me |
| Git | Titles in repositories without a workflow | Any text, Conventional | Any text |
| Git | Count characters up to | Off, 50, 72, 100 | 72 |
| Git | Sign commits | On, off | From global Git config |
| Git | Git program | Choose another | Detected |
| Hosts | Your own hosts | Address and type: GitHub, GitLab, Azure DevOps, Bitbucket, Other | Unknown hosts found in repos, with no type |
| Hosts | Accounts for pull requests | Connect, Replace token, Disconnect; Add organization for Azure DevOps | Not connected |
| Safety | Trusted repositories and folders | Trust a folder, Stop trusting | None |
| Safety | Keep discarded work for | 1, 7 or 30 days | 7 days |
| Safety | Also ask before discarding | On, off | Off |
| Safety | Allow replacing commits on the remote | Never, Ask each time | Never |
| Shortcuts | One per action | Any free key combination | See the design |
| About | Check for updates automatically | On, off | On |

Folders, names, hosts and version numbers in the design are sample data.

### Rules
- **Git config:** name, email, identity by folder and signing are read from and written to the user's global Git config (`includeIf "gitdir:…"` for folders). Change only those keys. Everything else is passed as arguments and does not change Git config. A repo's own config always wins; when it overrides the identity, show the identity in use beside the commit box.
- **Pull choice:** applies to one repo at a time. Bulk pull stays fast-forward only.
- **Forget deleted branches:** prunes remote-tracking branches only, never local branches.
- **Hosts:** the type decides link formats and "pull request" or "merge request". `Other` offers no links. Sign-in for Git belongs to the Git credential manager; never ask for or store a password. An account for pull requests is optional. Its token is typed by the user, kept only in the credential vault of the system, and never written to a file, a setting, a log or an export. Without an account, make no request to a host. Check sign-in runs a read-only request against one repo on that host.
- **Trust a folder:** confirm first, saying that repositories added there later are trusted too. Compare resolved paths, so a link cannot place an outside folder inside a trusted one. Stop trusting takes effect on the next Git command.
- **Force push:** always `--force-with-lease` against the last fetched commit, never plain `--force`, and never to a protected branch.
- **Hooks:** there is no setting to skip hooks.
- **Shortcuts:** refuse a combination that is already used and name the action that has it. Esc cancels. Block keys that the OS reserves.
- **Export settings:** leave out trusted repositories, identities and custom commands. Import never adds trust and never sets a command to run.
- **Restore all settings:** keeps folders, identities, hosts, accounts, trusted repositories and workflows.
- **Diagnostic report:** let the user read it before saving. Remove credentials from remote addresses in it and in the logs.

---

## 7. Icons

Line icons, 1.8 stroke, round caps, 14 to 16 px, colored by `Muted` / `Faint` unless selected. Use one icon set throughout (Lucide or Fluent System Icons as path geometry); never emoji. Needed: search, folder, branch, lock, plus, close, grid, side panel, sliders (settings), arrow-right, check, refresh (fetch), arrow-down (pull), arrow-up (push), chevron-down, sun, moon, menu.

---

## 8. Platform chrome

All platforms: `ExtendClientAreaToDecorationsHint="True"`, custom 40px title bar, the tab strip directly below it. Mark the empty title bar area as the drag region.

| | macOS | Windows | Linux |
|---|---|---|---|
| Window buttons | System traffic lights, left; keep 78px clear for them | Custom caption buttons, right, 46 × 40 each; Close hover `#C42B1C` with white glyph | Custom round buttons (24px) on the right |
| App menu | Native menu bar (`NativeMenu`) | ☰ button left of the app name | ☰ button left of the app name |
| Shortcut key | ⌘ | Ctrl | Ctrl |
| Notes | Use `ExtendClientAreaChromeHints` that keep system buttons | Test maximized state: caption buttons must stay visible | Enable Avalonia's drawn decorations on X11; test GNOME and KDE, X11 and Wayland |

Test early on each OS: drag, double-click to maximize, Windows snap layouts, resize edges.

---

## 9. Out of scope for v2

Dropping or splitting commits in an interactive rebase, pipeline status beyond the checks of a pull request, checks of host settings, saved workspaces, settings that differ per repo, and multiple windows. Keep any existing RepoLark feature that this spec does not mention; restyle it with the same tokens.
