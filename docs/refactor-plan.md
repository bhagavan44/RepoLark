# UI redesign: refactor plan

Status: waiting for review. No code has changed.

Inputs: [ui-spec.md](ui-spec.md), `design/Main.dc.html`, `design/Repositories.dc.html`,
`design/Platforms.dc.html`, [AGENTS.md](../AGENTS.md) and the current source at `48e0d2b`.

**Read this first.** RepoLark today is a read-only, single-repository prototype. It has no code
for stage, unstage, discard, commit, checkout, fetch, pull, push or clone. It also has no list of
repositories, no saved settings and no file watcher. The design assumes all of these. Restyling
alone therefore gives the new look with many disabled controls. The decisions below set how far
this refactor goes.

## Decisions needed

| # | Question | Recommendation |
| --- | --- | --- |
| D1 | Do Git writes (stage, unstage, discard, commit, checkout, fetch, pull, push, clone) belong in this refactor? | No. Show the controls disabled with a "not available yet" tooltip, as Stage All and Commit already do. Plan the writes separately afterwards. |
| D2 | May we add a small local store for known repositories, pins, open tabs, active tab and theme? | Yes. Tabs, sidebar, home tab and theme memory cannot work without it. Use one JSON file behind an interface in `RepoLark.Infrastructure`. The product plan names SQLite, which is heavier than this needs. |
| D3 | May we add read-only data to Core and Git: ahead/behind numbers, commit time, remote host, last commit time? | Yes, additive only, with tests (step 5). Otherwise Sync relies on parsing display text, "When" shows only a date, and Remote and Last commit stay empty. |
| D4 | The spec sets a 960 minimum width but collapses the sidebar below about 900, which can never happen. Which one wins? | Keep 960 × 600 and drop the collapse. The three panes fit at 960 (280 + 320 + 360). The current minimum is 640 × 420, so very small windows are lost. |
| D5 | Do the file watcher, background fetch setting, Scan a folder and "last fetch" time belong here? | No. Each is new service logic. Refresh stays manual, and the status bar shows the last refresh time where the design shows the fetch time. |

The steps in section 7 assume the recommendations. If D2 is refused, tabs last only for the session.
If D3 is refused, step 5 loses its Core and Git part.

## 1. Current state

| Item | Now |
| --- | --- |
| Runtime | .NET 10 (`net10.0`), Avalonia 12.2.2, CommunityToolkit.Mvvm 8.4.2 |
| Theme | Stock `FluentTheme`, added in code. There is no `App.axaml`. |
| Theme choice | System, Light or Dark in a settings flyout. Applied to the window and lost on exit. |
| Fonts | None bundled. UI text uses the Avalonia default; the diff uses system monospace fonts. |
| Styles | All in `Window.Resources` and `Window.Styles` of `MainWindow.axaml` |
| Icons | 14 path geometries in `Icons.cs`, 16 × 16 with a 1.4 stroke |
| Window | Native title bar, 1100 × 680, minimum 640 × 420 |

### Projects

| Project | Contents |
| --- | --- |
| `src/RepoLark.Core` | Records, diff parser, commit graph and `IRepositoryReader` |
| `src/RepoLark.Git` | `GitReader` (runs the Git CLI) and `StatusParser` |
| `src/RepoLark.Infrastructure` | Project file only, no code |
| `src/RepoLark.Desktop` | All UI, flat folder |
| `tests/` | Core, Integration and Desktop. `WindowTests.cs` has 13 test methods, 11 of which run in both themes. |

### Views and view models

| View | View model | Notes |
| --- | --- | --- |
| `MainWindow.axaml` (529 lines) | None. Code-behind holds the state. | Contains every screen, toggled with `IsVisible` |
| Sidebar region | `SidebarViewModel`, `RefNode` | Ref tree with filter and remembered expansion |
| Local Changes region | `WorkingChangesViewModel`, `ChangeEntry` | Staged and unstaged lists |
| All Commits region | `HistoryViewModel` | Paging, search, commit kind, graph width |
| Commit files region | `ChangesViewModel` | One instance per opened commit |
| `DiffView.axaml` | None. Uses `ParsedDiff`. | UserControl used for working and commit diffs |
| `GraphCell.cs` | `GraphRow` from Core | Custom-drawn graph lanes |

### How Git and services are wired

There is no dependency injection. `MainWindow` finds Git with `GitReader.Discover()` when it opens
and keeps one `IRepositoryReader`. Tests pass a fake through an internal constructor.
`MainWindow.LoadAsync` handles all five reads (status, history page, commit files, commit diff and
working diff), one at a time, with cancellation. Results and errors go to the status bar text. Git
runs only after the user selects **Trust and open**.

## 2. Screen mapping

Line numbers refer to `src/RepoLark.Desktop/MainWindow.axaml` unless another file is named.

| Existing | New design | Action | Target file |
| --- | --- | --- | --- |
| App header (136) | Tab strip, later the title bar | Remove | `Views/TabStripView.axaml` |
| Settings flyout (33) | Theme toggle and app menu | Move | Tab strip until the title bar exists |
| Welcome (152) | Home tab with no repositories, and "No repository open" | Rebuild | `Views/RepositoriesView.axaml`, `MainWindow.axaml` |
| Trust prompt (160) | Panel inside the new tab | Move, restyle | `Views/TrustView.axaml` |
| Sidebar header: name, branch, tracking, Refresh (180) | Workspace header | Move, restyle | `Views/WorkspaceView.axaml` |
| Nav list: Local Changes, All Commits (202) | View switcher: Changes, History, Branches, Stashes | Rebuild | `Views/WorkspaceView.axaml` |
| Ref tree and filter (223, 232) | Branches view and Stashes view | Move, keep logic | `Views/BranchesView.axaml`, `Views/StashesView.axaml` |
| None | Repository sidebar | New view | `Views/SidebarView.axaml` |
| File lists (267) | Changes view, left column | Keep logic, restyle; Staged moves above Unstaged | `Views/ChangesView.axaml` |
| Commit panel (378) | Bottom of the left column | Move from under the diff, restyle | `Views/ChangesView.axaml` |
| `DiffView.axaml` | Diff pane | Keep logic, restyle | `Views/DiffView.axaml` |
| History toolbar and compare prompt (408–432) | Toolbar above the history table | Keep logic, restyle | `Views/HistoryView.axaml` |
| History list and graph (439) | History table | Keep logic, rebuild row template | `Views/HistoryView.axaml` |
| Commit details and files (476, 488) | Opens inside History | Keep logic, restyle | `Views/CommitView.axaml` |
| None | All repositories (home tab) | New view | `Views/RepositoriesView.axaml` |
| Status bar (520) | 28px status bar | Rebuild | `Views/StatusBarView.axaml` |

## 3. Features the design does not show

All stay, styled with the same tokens.

| Feature | Place in the new layout |
| --- | --- |
| Trust prompt | Fills the tab until the user trusts the folder. No Git command runs before that. |
| Refresh | Icon button beside Fetch, plus F5. Fetch and Refresh stay separate actions. |
| Cancel a running read | Status bar, beside the progress text |
| Git version | Status bar, right side, before the OS name |
| Follow system theme | Menu with System, Light and Dark. The visible toggle only switches Light and Dark. |
| Filter files, clear filter, show untracked | One slim row above the Staged list |
| Counts such as "3 of 4" while filtering | Section labels: "Staged · 3 of 4" |
| Badges R, T, U and ! (renamed, type changed, untracked, conflict) | Same 18px badge. R uses `AccentFg`, T `Modified`, U `Added` and ! `Deleted`. |
| Amend, Commit and Push (disabled today) | Checkbox above the commit button; menu on the button |
| Hunk position, previous and next | Diff header, before Stage and Discard |
| Diff notices (untracked, no text change, 2 MiB limit) | Centered in the diff pane |
| Graph lanes | Left side of the Message column, replacing the design's plain dot |
| History search, commit kind, Clear, Load more, loaded count | Toolbar above the table; Load more below it |
| Commit details, file filters, commit diff | Opened from a history row, with a back link. Files and diff stay side by side when there is room. |
| Compare two commits | Button in commit details; prompt above the table |
| Remote branches, tags, submodules, folder grouping, ref filter | Sections in the Branches view, in one tree with local branches |
| Draggable splitters | Kept: sidebar, file lists and diff |
| Tooltips, automation names, live status text | Kept on the new controls |

The compact mode for windows under 520px high goes away, because the new minimum height is 600.

## 4. Reuse and view model changes

These stay as they are: `GitReader`, `StatusParser`, all Core models (except the D3 additions),
`HistoryViewModel`, `ChangesViewModel`, `WorkingChangesViewModel`, `ParsedDiff` and `GraphCell`
drawing.

| Change | Why |
| --- | --- |
| New `ShellViewModel`: `Tabs`, `ActiveTab`, `Repositories`, open and close commands | The app holds one repository today; the design needs several |
| New `RepositoryItem`: name, path, branch, changes, ahead, behind, pinned, open | One row model shared by the tab strip, sidebar and home table |
| New `RepositoryListViewModel`: query, filter, sort, counts | Search and chips. The sidebar and the home tab each get an instance. |
| Rename `SidebarViewModel` to `RefsViewModel`; expose stashes separately | It feeds the Branches and Stashes views, not the sidebar |
| Diff row: separate sign and text | The design has a sign column; `DiffLine.Text` includes the sign |
| History row: ref chips, HEAD flag, relative time | `Commit.Labels` is one joined string. Splitting it is UI-only work. |
| `WorkingChangesViewModel`: commit button text and staged total | "Commit n files to <branch>" |

**Moving state out of `MainWindow`.** The loading code moves almost unchanged into the
`WorkspaceView` code-behind, with one view instance per open tab. Hidden tabs stay alive, so
switching tabs or themes reloads nothing. Turning that code into a pure view model would be
cleaner, but it rewrites the riskiest 140 lines for no visible gain.

**New non-UI code, only if approved:**

- D2: `IWorkspaceStore` in Core and a JSON implementation in Infrastructure. Paths follow the product
  plan: `LocalApplicationData` on Windows, `~/Library/Application Support` on macOS and
  `XDG_DATA_HOME` on Linux. A repository is saved only after the user trusts it. Startup reads local
  status for saved repositories, a few at a time, and never fetches.
- D3: upstream, ahead and behind on `RepositoryStatus`, a full commit timestamp, and one summary read
  for the remote host and last commit time.

## 5. Styling approach

| File | Contents |
| --- | --- |
| `App.axaml` (new) | `FluentTheme`, then tokens, controls and icons. Replaces the code-only setup in `Program.cs`. |
| `Themes/Tokens.axaml` | Light and Dark `ThemeDictionaries` with all 21 tokens from spec §2 as brushes, always used through `DynamicResource` |
| `Themes/Controls.axaml` | Fluent resource overrides first, then styles where a resource key is not enough |
| `Assets/Fonts/` | JetBrains Mono Regular and its license |

**Controls to restyle:** Button (primary, secondary, danger, link, icon), ToggleButton, SplitButton,
CheckBox, TextBox, ComboBox, ListBox, TreeView, ScrollBar, GridSplitter, ToolTip, Flyout, MenuFlyout.
Also new classes for chips, count pills, status badges and the 2px focus ring.

**Fonts.** Inter comes from the `Avalonia.Fonts.Inter` 12.2.2 package. It embeds Regular, Medium,
SemiBold and Bold, and includes tabular figures. JetBrains Mono is added as a file, with ligatures
turned off in the diff so `!=` and `=>` show the characters that are in the file.

**Extra tokens to add:**

- `FocusRing`: `#5B95FF` in dark, `#2563EB` in light. The design uses `#5B95FF` in both, which has only
  2.9:1 contrast on white. A focus ring needs 3:1.
- `CloseHover` and `ControlSoft` (round Linux buttons) come with the title bar step.

### Values that move to tokens

| Current | Where | New token |
| --- | --- | --- |
| `CanvasBrush` `#F6F8FA` / `#15191E` | `MainWindow` 13, 23; `DiffView` 24 | `Bg`, `Chrome`, or `Panel` in the diff |
| `Surface` `#FFFFFF` / `#1F252C` | 14, 24 | `Panel` |
| `Line` `#D9E0E6` / `#37424C` | 15, 25; `DiffView` 42 | `Border`, or `Panel2` for the count pill |
| `Ink` `#006B60` / `#6BE2C4` | 16, 26 | `AccentFg`, or `Added` for additions |
| `Removed` `#AB2636` / `#FF9FA7` | 17, 27 | `Deleted` |
| `Modified` `#8A5A00` / `#F2C265` | 18, 28 | `Modified` |
| `Renamed` `#1F5FBF` / `#8DB8FF` | 19, 29 | `AccentFg` |
| `IconBrush` `#57606A` / `#B6C0CA` | 20, 30 | `Muted` or `Faint` |
| `#007568` and `White` on primary buttons | 130, 131 | `Accent`, `OnAccent` |
| `Opacity` 0.72 to 0.8 for secondary text | 156, 199, 231, 297–373, 389, 460–480, 525; `DiffView` 23, 37, 39 | `Muted` or `Faint` |
| `Consolas, Menlo, DejaVu Sans Mono, monospace` | `DiffView` 36 | JetBrains Mono resource |
| Font sizes 12, 13, 15, 16, 19, 24, 26 | Throughout | Type styles from spec §2 |

`Transparent` backgrounds stay. The logo watermark keeps its opacity because it is an image.

## 6. Window chrome

**Deferred to the last step, as you asked.** Until then the app keeps the native title bar, and the
tab strip is an ordinary row at the top of the window. Tabs, sidebar and views do not depend on it.

Three things normally live in the title bar:

- The **theme toggle** and settings menu sit at the right end of the tab strip for now.
- **Quick jump** (Ctrl K / ⌘K) arrives with the title bar.
- The **app menu** (☰, or the macOS menu bar) arrives with the title bar.

One finding for later: spec §6 names `ExtendClientAreaChromeHints`, which Avalonia 12.2.2 does not
have. Its replacement is `WindowDecorationProperties.ElementRole`, with roles for the title bar and
each caption button. I will bring per-platform options before starting that step.

## 7. Steps

Work happens on `feature/ui-redesign`, branched from `feat/history-ref-labels`. Each step is one
conventional commit. After each one I build, run the tests, run the app, tell you what to check and
stop. Desktop tests are updated in the same step as the view they cover.

| # | Step | What to check |
| --- | --- | --- |
| 1 | Tokens, fonts, `App.axaml`, saved theme and toggle (theme part of D2) | Same layout in new colors and fonts; the theme survives a restart |
| 2 | Control styles and icon set | Buttons, inputs, lists, hover, focus and disabled states in both themes |
| 3 | Split `MainWindow` into `WorkspaceView` and child views, with no visual change | Everything works exactly as before |
| 4 | Workspace header, view switcher, Branches and Stashes views | All refs from the old sidebar are reachable |
| 5 | Repository list, saved state and D3 reads, with unit and integration tests | No visible change; the new tests pass |
| 6 | Tab strip, a basic home tab, tab shortcuts and restore | Open, focus, close and restore several repositories |
| 7 | Repository sidebar | Search, chips, counts, selected row |
| 8 | Changes view: lists, commit box, diff | Staged and unstaged diffs, filters, hunk navigation |
| 9 | History view and commit details | Graph, chips, search, load more, compare |
| 10 | All repositories view | Search, chips, sort, pin, open and go to tab |
| 11 | Status bar and inline errors | Progress, Cancel, errors next to the area that failed |
| 12 | Leftovers: remove old styles, keyboard and contrast pass, update `README.md`, `DESIGN.md` and `PRODUCT.md` | Both themes at 100%, 125% and 200% scaling |
| 13 | Custom title bar, quick jump and app menu | Drag, maximize, snap and resize on each OS |

After step 12, as a separate task: [show Git's message with errors](git-error-messages-plan.md).

**Changes from your suggested order:**

- The title bar is last.
- The workspace header and Branches view come before the sidebar. The ref tree lives in today's
  sidebar, so replacing the sidebar first would remove branches and tags for several steps.

## 8. Risks and conflicts

### Conflicts between the spec, the design and the app

| Conflict | Proposal |
| --- | --- |
| There are no PNGs in `design/`, though `AGENTS.md` and the spec refer to them | Compare against the HTML in a browser, or you export the PNGs |
| `design/` is now in `.gitignore`, so other clones and CI do not get the source of truth | Your call. I will not change it. |
| `DESIGN.md` and `.impeccable/design.json` still describe the old teal design | The new spec wins; both are updated in step 12 |
| The spec says all color pairs reach 4.5:1, but some do not (table below) | Use the fixes below |
| The spec disables the commit button when nothing is staged; the design leaves it blue | Follow the spec |
| The spec colors ↑ and ↓ separately in Sync; the design colors the whole cell | Follow the spec |
| The design's home tab has no "+", close buttons or dirty dots in its tab strip | Use one tab strip everywhere, as in `Main` |
| The home status bar says "Watching ~/code for new repositories" | Leave it out; the spec has no such feature |
| The status bar uses a ⎇ character | Use the branch icon |
| "Up to date" could hide a missing upstream | Show "No upstream" when there is none, as the product plan requires |
| The design shows a generic logo and "[App name]" | Keep the RepoLark logo and name |

Token pairs below 4.5:1:

| Pair | Contrast | Fix |
| --- | --- | --- |
| `Faint` on `Selection`, dark | 4.23 | Use `Muted` for the second line in selected rows |
| `Faint` on `AddedBg`, dark | 4.46 | Use `Muted` for line numbers on changed lines |
| `Added` on `Selection`, light | 4.09 | Give badges a `Panel` fill |
| `Deleted` on `Selection`, light | 4.46 | Give badges a `Panel` fill |
| `Added` on `Chrome`, light | 4.37 | Do not use this pair |

### Risks

| Risk | Handling |
| --- | --- |
| Desktop tests refer to controls by name on `MainWindow`, so splitting views breaks them | Step 3 changes structure only, so failures point to the move and not to the design |
| Many disabled buttons may make the app look broken (D1) | Tooltips on every disabled control; the follow-up plan covers Git writes |
| Several repositories load at once | Each tab has its own operation and cancellation; startup reads are limited to a few at a time |
| Saving trusted folders changes today's "trust per session" behavior | Save only folders the user approved, and offer Remove in the home tab's ⋯ menu |
| Fluent styles can override ours for hover, selected and disabled states | Step 2 checks every state in both themes before any layout work |
| Diff row colors may stop short when long lines scroll sideways | Test with long lines in step 8 |
| I can run only Windows here | You or CI need to check macOS and Linux, above all in step 13 |

The current build and tests have not been run for this plan. Step 1 starts by running both, so any
existing failure is known before changes begin.
