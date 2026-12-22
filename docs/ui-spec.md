# UI spec: Git repo manager (desktop)

Build target: Avalonia UI on .NET, one codebase for Windows, macOS and Linux.
Visual source of truth: the exported design in `design/` (`Main.html`, `Repositories.html`, `Platforms.html` plus PNG screenshots). Where this spec and the design disagree, ask; do not guess.

App name is RepoLark.

---

## 1. Screens

| Screen | Design file | Purpose |
|---|---|---|
| Workspace | `Main.html` | One repo per tab: sidebar of all repos, repo header, Changes / History / Branches / Stashes views |
| All repositories | `Repositories.html` | The pinned home tab: searchable, filterable table of every repo, add / clone / scan |
| Platform chrome | `Platforms.html` | How the title bar differs on macOS, Windows, Linux |

The home tab (grid icon) is always the first tab and cannot be closed.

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
| `Added` | `#3FB950` | `#1A7F37` | A badge, + diff sign |
| `Modified` | `#E3B341` | `#8A5A00` | M badge, "n changed", dirty dot |
| `Deleted` | `#FF7B72` | `#C9252D` | D badge, − diff sign, Discard, behind count |
| `AddedBg` | `#3FB950` @ 13% | `#E6F6EA` | Added diff line |
| `DeletedBg` | `#F85149` @ 13% | `#FDECEC` | Deleted diff line |
| `HunkBg` | `#1B2333` | `#EEF3FD` | `@@` hunk header line |
| `ButtonBg` | `#232833` | `#FFFFFF` | Secondary buttons |
| `ButtonBorder` | `#353B48` | `#CDD2DB` | Secondary button and input outline |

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

## 3. Window layout (top to bottom)

| Region | Height | Notes |
|---|---|---|
| Title bar | 40 | Custom-drawn, see §6 |
| Tab strip | 44 | Home tab (44 wide) + repo tabs (210 wide each) + "+" (44 wide); scrolls horizontally when full |
| Body | fill | Sidebar + main, see below |
| Status bar | 28 | Branch, sync, last fetch on the left; open count and OS on the right |

Minimum window size: 960 × 600. Body below ~900 px wide: the sidebar collapses to a toggle (design shows it stacking; a collapsible pane is fine on desktop).

### Workspace body
- **Sidebar** 280 wide, `Chrome` background, right border.
  - Header: "REPOSITORIES · n" + "Manage" link (opens home tab).
  - Search box, 32 high, magnifier icon, placeholder "Search name, path or branch". Filters live as you type (name, path, branch; case-insensitive).
  - Filter chips: All / Pinned / Changed with counts. Single select.
  - Repo rows: folder icon, name (+ pin icon if pinned), branch on second line; right side shows "n changed" in `Modified` and ↑ahead ↓behind. Selected row uses `Selection`. Click opens the repo in a tab (or focuses its existing tab).
  - Empty state: `No repositories match "<query>".`
- **Main** fills the rest, `Panel` background.
  - Header (padding 16/20): repo name + path, branch picker button, Fetch, Pull (shows ↓n when behind), Push (shows ↑n when ahead; becomes the Accent primary button only when ahead > 0).
  - View switcher: Changes (with count pill) / History / Branches / Stashes. 44 high, active one has a 2px `Accent` underline.
  - **Changes view:** left column 320 min (Staged list, Unstaged list, commit box pinned to the bottom); right column is the diff.
    - File row: 28 high in the Changes view and 36 in a commit, status badge (M / A / D in a 15px outlined square, colored by kind, with a tooltip "Modified" etc.), file name, folder in `Faint`.
    - "Unstage all" / "Stage all" links per section.
    - A "Tree view" toggle beside the filter lists files under their folders. Commit details have the same toggle. The choice is shared by both and remembered; the flat list is the default. Folders come first and start open, and a folder holding only another folder shares its line.
    - Commit box: Summary (required), Description (multi-line), button "Commit n files to <branch>" (disabled, text "Stage files to commit", when nothing is staged).
    - Diff: header with path, +n −n, Stage/Unstage and Discard buttons; body with old/new line numbers (44 wide each), sign column, code. Horizontal scroll, no wrapping.
  - **History view:** table with Message (with ref chips like `HEAD`, `origin/dev`, `v2.3.0`), Author, Commit (short hash), When.
  - **Branches view:** one tree with Local, Remotes, Tags and Submodules sections. Branch names with `/` group into folders, folders first. Folders start closed, except those leading to the current branch. The current local branch is marked "Current", other local branches get "Checkout".
  - **Stashes view:** list; empty state "No stashes in this repository."
  - No tab open: centered "No repository open" with an "All repositories" button.

### All repositories (home tab) body
- Centered content, max width 1360, padding 32.
- Title "Repositories" + summary line: "n repositories · n with local changes · n behind their remote".
- Actions: Scan a folder, Clone, Add existing repository (primary).
- Toolbar: search (name, path, branch, remote), chips All / Pinned / With changes / Behind remote, Sort dropdown (Recently used, Name, Most changes, Last commit).
- Table columns: Repository (pin toggle, name, path), Branch, Local changes ("n files" in `Modified` or "Clean"), Sync (↑ in `AccentFg`, ↓ in `Deleted`, or "Up to date"), Remote (GitHub / GitLab / Azure DevOps / Local only), Last commit, actions ("Go to tab" if open, else "Open in tab", plus a ⋯ menu).
- Pinned repos sort to the top.

---

## 4. Behaviour

- **Tabs:** clicking a repo opens it in a new tab or focuses the existing one. × closes a tab; focus moves to the tab on its left. The dirty dot (`Modified`) shows when the repo has uncommitted changes. Tab state (which repos are open, which is active) is restored on next launch.
- **Theme:** default follows the OS (`ThemeVariant.Default`). The title bar button toggles Light/Dark and remembers the choice. Switching must not reload views.
- **Search:** filters as you type, no search button. Esc clears.
- **Refresh:** watch each open repo's working tree with a file watcher (debounced ~300 ms) to update changes and the dirty dot. Fetch is manual, plus an optional background fetch interval (setting, default off).
- **Long operations** (fetch, pull, push, clone, scan): disable the triggering button, show progress in the status bar, never block the UI thread.
- **Errors:** show inline in the area that failed (for example under the commit box, or in the header for a failed push), with the git message. No modal error dialogs.
- **Keyboard:** quick jump `⌘K` / `Ctrl K`; next/previous tab `Ctrl Tab` / `Ctrl Shift Tab`; close tab `⌘W` / `Ctrl W`; commit `⌘Enter` / `Ctrl Enter` in the summary box. All controls reachable by Tab, visible 2px focus ring.

---

## 5. Icons

Line icons, 1.8 stroke, round caps, 14 to 16 px, colored by `Muted` / `Faint` unless selected. Use one icon set throughout (Lucide or Fluent System Icons as path geometry); never emoji. Needed: search, folder, pin, branch, plus, close, grid, refresh (fetch), arrow-down (pull), arrow-up (push), chevron-down, sun, moon, menu, more (⋯).

---

## 6. Platform chrome

All platforms: `ExtendClientAreaToDecorationsHint="True"`, custom 40px title bar, the tab strip directly below it. Mark the empty title bar area as the drag region.

| | macOS | Windows | Linux |
|---|---|---|---|
| Window buttons | System traffic lights, left; keep 78px clear for them | Custom caption buttons, right, 46 × 40 each; Close hover `#C42B1C` with white glyph | Custom round buttons (24px) on the right |
| App menu | Native menu bar (`NativeMenu`) | ☰ button left of the app name | ☰ button left of the app name |
| Shortcut key | ⌘ | Ctrl | Ctrl |
| Notes | Use `ExtendClientAreaChromeHints` that keep system buttons | Test maximized state: caption buttons must stay visible | Enable Avalonia's drawn decorations on X11; test GNOME and KDE, X11 and Wayland |

Test early on each OS: drag, double-click to maximize, Windows snap layouts, resize edges.

---

## 7. Out of scope for v1

Merge conflict editor, interactive rebase, blame, pull requests, multiple windows. Do not add screens or settings that are not in this spec.
