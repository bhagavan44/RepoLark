# RepoLark | Desktop Git client delivery plan

20 December 2026 | Windows, macOS and Linux from the first release

## 1. Product decision

Build a local desktop client for a developer who moves between many repositories. The first question it should answer is "Which projects need my attention?" The second is "Exactly what will my next Git operation change?" Use Fork as a workflow benchmark for history, diffs and branch management. Give RepoLark its own interface and shortcuts.

**First useful release** — Register local projects, identify unfinished work, inspect history, stage files, commit, switch branches and synchronize with an existing remote. A developer should be able to open a feature branch, make two unrelated edits in an IDE, commit just one file, publish the branch and verify the remaining edit without opening a terminal.

**Release requirement** - All three desktop platforms must complete the same core workflows before the MVP ships. Assume one experienced C# developer, local repositories, an installed Git CLI and no hosted backend or required account. Validate the proposed OS and CPU targets in phase 0. Revisit estimates after testing real packages.

## 2. User experience

### Repository manager

- Add a folder, clone a remote, initialize an empty folder or scan selected roots. Let the user set depth, exclude paths and review candidates. Skip junction loops, dependency folders and build output. Recognize .git files as well as directories. Never scan an entire drive automatically.
- Organize entries into groups such as Work, Personal and Open Source. Support pins, recent items, path search and filters for changes, conflicts, outgoing commits, missing folders and stale results. Removing an entry only forgets it.
- Show repository name, distinguishing path, branch, staged and unstaged counts, untracked items, conflicts, ahead/behind and last refresh. A file can appear in both staged and unstaged counts. Show "No upstream" or "Unknown" explicitly. Display last successful fetch separately because local tracking refs can be stale.
- Refresh visible rows first. Keep unavailable paths in the list with Locate and Forget actions. A failed refresh retains the previous result with a timestamp and error indicator. Start with manual network access. Later offer Fetch selected with per-project results and cancellation.

### Repository workspace

| Area | Behavior |
| --- | --- |
| Top strip | Searchable tabs with branch and change indicators. Show the absolute path on hover. Restore trusted tabs lazily. |
| Action bar | Fetch, Pull, Push, Branch, Stash, Open in IDE, Terminal. Explain disabled actions. Keep the active repository visible in every confirmation. |
| Left pane | Working changes, local branches, remote branches, tags and stashes with incremental filtering. |
| History | Virtualized graph with branch labels, subject, author, date and abbreviated ID. Selecting a row loads metadata and files. Selecting two commits compares their trees. |
| Changes | Separate staged and unstaged lists with individual checkboxes, file status, diff preview and commit editor. Always identify the compared versions. |
| Detail pane | Resizable unified diff first. Add split view, whitespace controls, hunk controls and image previews in later phases. |
| Activity drawer | Operation, repository, duration, progress and sanitized result. Offer relevant recovery actions, with no automatic retry of writes. |

Windows and Linux keyboard defaults to validate with users include Ctrl+P for repository search, Ctrl+Tab for tabs, F5 for refresh and Ctrl+Enter to submit a focused commit editor. Provide visible focus, scalable text, high contrast, light and dark themes, accessible labels and symbols alongside color. Test at 125% and 200% display scaling.

### Critical flows

1. **Morning review.** Open the manager, filter to changes, select a project, inspect its current state and return to the same filtered list. No repository should fetch or change branches on launch.
2. **Commit with confidence.** Compare worktree to index for unstaged edits and index to HEAD for staged edits. Show new files safely. Keep message drafts per worktree. Recheck staged content before committing. If another tool changed the index, require review. A hook failure preserves the draft and refreshes status.
3. **Publish a branch.** Create from a selected commit or ref, check out, select a remote and target, preview outgoing commits, push and optionally set upstream. On rejection offer fetch and compare. Never escalate automatically to force push.
4. **Handle divergence.** Default to fast-forward-only pull. On divergence show both sides and offer explicit merge once available. Detect existing conflicts even if introduced by the terminal. List unresolved paths, open an external editor, let the user stage resolutions and verify completion. Reserve built-in three-way editing for a later release.
5. **Recover after interruption.** On reopen read actual Git state. Surface merge, rebase or cherry-pick in progress. Offer only supported actions, with terminal guidance for other states. Never replay an interrupted write automatically.

## 3. Architecture

| Component | Proposed choice | Reason |
| --- | --- | --- |
| Desktop | C# and .NET 10, Avalonia UI, CommunityToolkit.Mvvm | Reuse .NET expertise and keep desktop portability. Prototype graph rendering before committing to the UI framework. |
| Git engine | Installed Git CLI behind typed interfaces | Use the developer's Git configuration, credential helpers, signing and hooks. Detect executable and capabilities at startup. |
| Local state | Microsoft.Data.Sqlite with versioned migrations | Persist the workspace, preferences and drafts offline. Rebuild disposable summaries from Git. |
| Diagnostics | Structured local logs with rotation and redaction | Diagnose operations without retaining file content, tokens or commit messages. |
| Quality and delivery | xUnit, real temporary repositories, Avalonia headless tests, GitHub Actions | Verify Git behavior and UI state separately. Publish and launch self-contained builds for every target. |

Start with one desktop process. View models invoke application use cases. The application owns operation scheduling, validation and immutable snapshots. Infrastructure implements Git, storage and platform interfaces. Git remains authoritative for refs, history, index and working files. Avoid a second Git engine until profiling shows a specific bottleneck.
### Desktop support matrix

Use one .NET 10 and Avalonia codebase. Keep shared projects on net10.0. Use platform adapters for Git discovery, file dialogs, data paths, clipboard, shortcuts, terminal and editor launch. Keep Git commands, parsing, repository state and business rules shared.

| Proposed MVP test baseline | .NET runtime | Package | Desktop integration |
| --- | --- | --- | --- |
| Windows 11 x64 | win-x64 | Portable ZIP | Explorer, Windows Terminal or PowerShell, ICO icon |
| macOS 15 and 26 on supported Intel and Apple Silicon Macs | osx-x64 and osx-arm64 | Separate .app bundles in DMGs | Finder, Terminal, application menu, ICNS icon |
| Linux x64, Ubuntu 24.04 LTS and Debian 13 desktops | linux-x64 | Debian package and portable tar.gz | Desktop entry, PNG icons, default file manager and configurable terminal |

These are proposed validation targets. Expand to Windows ARM64, Linux ARM64 and additional distributions after testing on those systems. Verify Linux under X11 and under Wayland with XWayland. Document required system libraries for both Linux packages. Evaluate native Wayland separately.

- **Git and authentication** - Detect Git from the desktop session, check known installation locations and offer a user-selected executable. Test Finder launches without a shell profile and missing Git or Apple command line tools. Use system Git helpers and SSH agents. Self-contained builds include .NET. Git is a separate prerequisite.
- **Paths and state** - Use LocalApplicationData on Windows, ~/Library/Application Support/RepoLark on macOS and XDG_DATA_HOME with ~/.local/share as fallback on Linux. Append RepoLark to Windows and Linux data roots. Respect volume case sensitivity, symlinks, executable bits, Unicode and line endings. Preserve exact Git path bytes. Refuse ambiguous writes.
- **Interaction** - Follow desktop conventions for shortcuts, menus and window closing. Use Cmd on macOS for search and commit, and Ctrl on Windows and Linux. Verify scaling, high contrast, keyboard navigation and clipboard behavior on each desktop.
- **Release gate** - Launch from the desktop, register two repositories, edit in an external editor, stage one file, commit, switch branches, push and fetch from another clone. Restart and verify tabs, draft isolation and the remaining edit. Run the same scenario on every target. Block release if any required platform fails.

### Proposed solution layout

| Path | Responsibility |
| --- | --- |
| src/RepoLark.Desktop | Views, view models, graph drawing, shortcuts and dependency registration |
| src/RepoLark.Core | Repository identity, typed operations, workflow rules, graph layout, service contracts |
| src/RepoLark.Git | Process execution, version checks, parsers, progress and error mapping |
| src/RepoLark.Infrastructure | SQLite, migrations, watchers, IDE and terminal launch, diagnostics |
| tests/RepoLark.Core.Tests | State transitions, queue behavior, graph layout and parser fixtures |
| tests/RepoLark.IntegrationTests | Disposable working copies and bare remotes, persistence, recovery |
| tests/RepoLark.Desktop.Tests | Navigation, keyboard, accessibility and view state tests |
| docs | Decisions, benchmark results, workflows and release checklist |

### Data and execution model

- Store repositories by canonical working path with a separate common Git directory identifier. Linked worktrees have independent index, draft and tab state but share refs. Store groups, memberships, tab order, selected ref, last refresh and fetch timestamps. Keep drafts local and clear on successful commit. Never persist credentials.
- Use a bounded queue with four concurrent background reads initially. Prioritize the active tab. Serialize writes including fetch by common Git directory. Invalidate outstanding reads after writes, and drop late results using a generation number per workspace. External Git clients can still change state, so revalidate immediately before writes.
- Coalesce filesystem events for about 300 ms. Watch the active worktree and relevant Git metadata. Refresh on focus, watcher overflow, command completion or explicit request. Use a slower rotating refresh for inactive trusted projects. Throttle or pause background work when minimized.
- Use ProcessStartInfo.ArgumentList with shell execution disabled. Dispatch typed commands from a trusted executable path. Pass literal paths with option boundaries, validate refs and remote schemes, and keep commit text on stdin. Drain stdout and stderr concurrently. Parse byte streams before decoding paths. Bound capture sizes and distinguish failed, canceled and indeterminate outcomes.
- Use the configured credential helper or SSH agent. Background work must never block on a prompt. For interactive failures, show setup guidance and retry explicitly. Respect hook and signing failures. Do not silently disable user safeguards.

### Git implementation contracts

| Use case | Approach and edge cases |
| --- | --- |
| Discovery | Find filesystem candidates first. After trust, resolve root, git-dir and common-dir via rev-parse. Flag bare repositories as unsupported for editing. |
| Status | Parse git status --porcelain=v2 --branch -z including rename pairs, conflicts, untracked files and an unborn HEAD. Ignore unknown optional headers. |
| History | Stream topologically ordered commits with full IDs, parents and explicit field boundaries. Page in batches of 200 with stable ref tips. Invalidate when tips change. Use for-each-ref for labels. |
| Graph | Track pending parent IDs by lane. Continue first parent, allocate extra lanes for merges, join existing lanes and retain boundary state across pages. Test octopus merges, disconnected roots and shallow history. |
| Diffs | Use git diff and git diff --cached with external diff and text conversion disabled for previews. Specify a parent for merge commits. Cap text rendering at 2 MiB initially and offer external viewing for larger files. |
| Staging | Support whole files including deletions and renames first. Handle unstaging before the initial commit separately. For later hunk staging, regenerate and validate the patch against the current index before applying. |
| Synchronization | Fetch the chosen remote, recompute tracking state and preview the target. Use explicit refs for push. Recheck state on network loss before a user retries. |

## 4. Delivery roadmap

Hours include implementation, tests and documentation for each milestone. Complete phases 0–3 for the personal MVP. The remaining phases can be prioritized independently where dependencies permit.

| Phase | Deliverables | Exit test | Hours |
| --- | --- | --- | ---: |
| 0 · Technical prototype | Solution, three-OS CI, platform adapters, packaged launch tests, Git runner, status parser, basic virtualized graph and fixture generator | Open a large test repository, scroll through a merge across a page boundary and cancel a refresh without freezing | 40-64 |
| 1 · Repository manager | Discovery, trust, persistence, groups, filters, tabs, refresh queue and missing paths | Register 50 projects, restart and find every dirty project without network access | 64-96 |
| 2 · Local workflow | Graph, refs, commit details, unified diff, stage, unstage, commit, initialize and create/switch branches | Commit only selected files and verify the exact tree with independent Git commands | 88-136 |
| 3 · Remote MVP | Clone, fetch, fast-forward pull, push, upstream, credentials, conflict detection, activity drawer and packages for all targets | Two clones exchange commits. A rejected push, conflict and canceled fetch all leave accurate state | 88-136 |
| 4 · Daily-use beta | Merge, stash/apply/pop, tags, rename and safe branch deletion, remote editing, split diff, hunk staging, file history, blame and search | Resolve a merge externally and stage one of two hunks without touching the other | 96-152 |
| 5 · Advanced Git | Interactive rebase, cherry-pick, revert, amend, reset, reflog recovery and built-in three-way resolver | Reorder and squash local commits, handle a conflict, abort and verify restoration on fixtures | 128-216 |
| 6 · Release hardening | Accessibility, performance tuning, migrations, crash recovery, Windows installer, package upgrades, signing and notarization and release documentation | Clean install, upgrade and uninstall preserve repositories. Pass the regression matrix | 80-128 |

**Budget** - MVP 280-432 hours. Through beta 376-584 hours. Through phase 6, 584-928 hours. At 30 focused hours per week, budget 10-15 weeks for MVP or 20-31 weeks through phase 6. At 12 hours per week, budget 24-36 weeks for MVP. Reserve 20% contingency until phase 0. Excludes hardware, hosted runners, certificate fees, external audits, optional integrations and platforms outside the matrix.

### Optional expansion after the core workflow

| Increment | Scope | Additional hours |
| --- | --- | ---: |
| Multi-repository operations | Fetch selected, progress by repository, failed-only retry, group summaries and stale branch reports | 24–40 |
| GitHub | Account connection, PR list, create PR from published branch, review and check status links | 48–80 |
| Azure DevOps | Organization/project selection, PR creation, reviewers, policies and pipeline status | 56–96 |
| Advanced repository formats | Worktree creation/removal, submodule updates, Git LFS diagnostics and image comparison | 64–112 |

Keep provider APIs behind optional adapters. Add browser links to remote repositories before building API integrations. Store provider tokens in the operating system credential vault. Bulk pull is fast-forward only and skips, with a reason, any repository it cannot pull that way. Postpone bulk push, custom scripts, telemetry and cloud sync until a concrete use case warrants them.

## 5. Risk controls and verification

### Protect user work

- Treat discovered folders as untrusted until approved. Git configuration and hooks can run commands. Never invoke Git automatically inside arbitrary discovered directories, bypass ownership checks or add wildcard safe.directory entries. Reassess trust if the target changes.
- Before destructive operations show repository, branch, target ID and affected paths. Block hard reset or discard when the impact cannot be computed. Explain that reflog cannot recover arbitrary uncommitted or untracked content. Do not include permanent file deletion in the MVP.
- For later history rewrites create a recovery ref, check for unpublished work and warn about shared commits. Require a clean worktree for interactive rebase. Only offer force-with-lease with a reviewed expected remote ID. Respect protected branch rules.
- Never delete lock files automatically. If Git reports a lock, stop writes and explain how to inspect concurrent processes. After cancellation refresh state and show incomplete operations. Exclude secrets, URL credentials, patches and raw command output from persistent diagnostics.

### Test matrix

| Area | Required cases |
| --- | --- |
| File handling | Spaces, Unicode, leading hyphens, pathspec syntax, long paths, CRLF, binaries, case-only renames, staged plus unstaged edits |
| Repository states | Empty, detached HEAD, missing upstream, shallow clone, linked worktree, submodule, unreachable path, external checkout |
| Failure behavior | Hook rejects commit, missing identity, signing failure, expired credentials, offline remote, non-fast-forward, concurrent write and app restart |
| History and merge | Multiple roots, many branches, merge parents, pagination, deleted files, conflict abort and rebase continuation |
| UI and storage | Rapid tab switches, stale responses, corrupted cache, database upgrade, keyboard-only use, high DPI and screen reader labels |

On every PR run builds, unit, headless UI and real Git integration tests on Windows, macOS and Linux with isolated configuration and temporary bare remotes. Never run mutating tests against personal repositories. Build each package on its target OS. For release candidates test actual desktop sessions on each architecture, including clean launches with and without Git. Verify upgrades preserve data and uninstall leaves repositories intact. Record tested OS and Git versions. Before public distribution, sign Windows binaries, sign and notarize macOS apps, sign Linux release manifests and publish checksums. Keep signing credentials out of PR jobs.

### Performance targets to measure

On a documented SSD test machine for each platform, capture cold and warm runs separately. Use 50 registered repositories and a large fixture with 100,000 commits and 10,000 tracked files. Record p95 over 20 runs. These are proposed targets.

- Display the cached manager within 1 second of launch and a fresh active status within 2 seconds on the warm fixture.
- Render the first 200 history rows within 2 seconds and keep input responsive during background scans. Avoid UI thread stalls above 100 ms.
- Refresh 50 small local repositories within 15 seconds without network calls. Report stale or failed rows individually.
- After 20 open/close cycles verify that watchers and Git child processes are released. Track memory growth and command timings in CI benchmarks.

## 6. First iteration backlog

| Order | Work item | Hours | Evidence of completion |
| --- | --- | ---: | --- |
| 1 | Scaffold projects, three-OS CI and deterministic fixtures | 6-10 | Builds and tests pass on each OS |
| 2 | Implement Git discovery, process runner and cancellation | 8-12 | Missing Git and canceled commands have explicit outcomes on every OS |
| 3 | Parse status and display a read-only view | 6-10 | Cross-platform fixture counts match Git for combined edits, renames and conflicts |
| 4 | Prototype graph lanes and virtualized history | 8-12 | A merge crossing rows 200-201 renders correctly |
| 5 | Package, launch and benchmark each target | 12-20 | Desktop launch evidence, dependency list, timing report and revised estimate |

**Decision at the end of the iteration** — Demonstrate the read-only workflow with representative repositories. If history rendering misses the target, profile Git execution, parsing, layout and painting separately. If graph work threatens the MVP schedule, release a paged history list first and move graph polishing into beta. Keep status accuracy, isolation and recovery as release requirements.

## References

- [Fork product overview](https://git-fork.com/) — benchmark workflows and feature coverage.
- [Avalonia supported platforms](https://docs.avaloniaui.net/docs/supported-platforms) — desktop platform scope.
- [Git status formats](https://git-scm.com/docs/git-status) — machine-readable records and branch metadata.
- [Git security considerations](https://git-scm.com/docs/git#_security) — repository trust and configuration risks.
- [.NET runtime identifiers](https://learn.microsoft.com/en-us/dotnet/core/rid-catalog) - platform-specific build targets.
