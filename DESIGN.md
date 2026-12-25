---
name: RepoLark
description: A desktop Git workspace for inspecting repositories and reviewing changes.
colors:
  bg: "#F4F5F7"
  bg-dark: "#0E1014"
  chrome: "#ECEEF2"
  chrome-dark: "#14171D"
  panel: "#FFFFFF"
  panel-dark: "#181B22"
  panel2: "#F5F6F8"
  panel2-dark: "#1F232C"
  input: "#FFFFFF"
  input-dark: "#0E1014"
  border: "#D9DDE4"
  border-dark: "#2A2F3A"
  text: "#171A21"
  text-dark: "#E7E9EE"
  muted: "#4D5464"
  muted-dark: "#A0A7B6"
  faint: "#5A6272"
  faint-dark: "#8A92A3"
  accent: "#2563EB"
  accent-dark: "#2F6FEB"
  accent-fg: "#1D4ED8"
  accent-fg-dark: "#7AA7FF"
  on-accent: "#FFFFFF"
  on-accent-dark: "#FFFFFF"
  selection: "#DCE7FD"
  selection-dark: "#22304A"
  added: "#1A7F37"
  added-dark: "#3FB950"
  modified: "#8A5A00"
  modified-dark: "#E3B341"
  deleted: "#C9252D"
  deleted-dark: "#FF7B72"
  added-bg: "#E6F6EA"
  added-bg-dark: "#3FB95021"
  deleted-bg: "#FDECEC"
  deleted-bg-dark: "#F8514921"
  hunk-bg: "#EEF3FD"
  hunk-bg-dark: "#1B2333"
  button-bg: "#FFFFFF"
  button-bg-dark: "#232833"
  button-border: "#CDD2DB"
  button-border-dark: "#353B48"
  focus-ring: "#2563EB"
  focus-ring-dark: "#5B95FF"
  hover: "#171A210F"
  hover-dark: "#E7E9EE0F"
  button-hover: "#EDF0F4"
  button-hover-dark: "#2D3340"
  accent-hover: "#1D4ED8"
  accent-hover-dark: "#2560D0"
  close-hover: "#C42B1C"
  close-hover-dark: "#C42B1C"
typography:
  page-title:
    fontSize: "26px"
    fontWeight: 700
    fontFamily: "Inter"
  trust-title:
    fontSize: "24px"
    fontWeight: 600
    fontFamily: "Inter"
  repo-title:
    fontSize: "20px"
    fontWeight: 700
    fontFamily: "Inter"
  subject:
    fontSize: "16px"
    fontWeight: 600
    fontFamily: "Inter"
  body:
    fontSize: "13px"
    fontWeight: 400
    fontFamily: "Inter"
  label:
    fontSize: "12px"
    fontWeight: 600
    fontFamily: "Inter"
  secondary:
    fontSize: "11px"
    fontWeight: 400
    fontFamily: "Inter"
  diff:
    fontSize: "12px"
    fontWeight: 400
    fontFamily: "JetBrains Mono"
rounded:
  badge: "4px"
  small: "6px"
  input: "7px"
  control: "8px"
  card: "10px"
  table: "12px"
spacing:
  tight: "4px"
  chips: "6px"
  actions: "8px"
  inset: "16px"
  panel: "20px"
  page: "32px"
components:
  button-primary:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
    height: "36px"
    padding: "0 16px"
  button-secondary:
    backgroundColor: "{colors.button-bg}"
    textColor: "{colors.text}"
    rounded: "{rounded.control}"
    height: "32px"
    padding: "0 12px"
  input:
    backgroundColor: "{colors.input}"
    rounded: "{rounded.input}"
    height: "32px"
  repository-tab:
    width: "210px"
    height: "44px"
  sidebar:
    backgroundColor: "{colors.chrome}"
    width: "280px"
  file-row:
    height: "36px"
    rounded: "{rounded.small}"
  history-row:
    height: "40px"
  home-row:
    height: "60px"
  diff-line:
    typography: "{typography.diff}"
    height: "22px"
  status-bar:
    backgroundColor: "{colors.chrome}"
    height: "28px"
---

# Design System: RepoLark

## Overview

**Creative North Star: "The Git Workbench"**

RepoLark keeps every repository one click away. Tabs hold the repositories you
are working in, the sidebar lists the rest and the workspace moves between
changes, history, branches and stashes.

The interface is flat, compact and calm. Surfaces are told apart by tone and
one-unit borders. Blue marks what you can act on and what is selected. Green,
amber and red describe the state of files and lines.

The [UI spec](docs/ui-spec.md) is the source of truth for tokens and layout.
This file records what is built.

**Key Characteristics:**

- Flat surfaces separated by one-unit borders.
- Every color comes from a light and dark token.
- Signed changes that remain readable without color.

## Colors

[Tokens.axaml](src/RepoLark.Desktop/Themes/Tokens.axaml) holds each color in a
light and a dark theme dictionary. In the frontmatter the dark value carries a
`-dark` suffix.

| Token | Use |
| --- | --- |
| `Bg` | Window and home page background |
| `Chrome` | Title bar, tab strip, sidebar and status bar |
| `Panel` | Workspace, tables, active tab, pop-ups |
| `Panel2` | Table headers, count pills, disabled controls |
| `Input` | Text boxes, drop-downs and check boxes |
| `Border` | Dividers and outlines of surfaces |
| `Text`, `Muted`, `Faint` | Primary text, secondary text, paths and hints |
| `Accent`, `AccentHover`, `OnAccent` | Primary button, check mark, active underline |
| `AccentFg` | Links, selected icons, ref chips, graph, ahead count |
| `Selection` | Selected row, file and filter chip |
| `Added`, `Modified`, `Deleted` | File badges, diff counts, dirty dot, behind count, errors |
| `AddedBg`, `DeletedBg`, `HunkBg` | Diff rows. `DeletedBg` also backs error notes |
| `ButtonBg`, `ButtonBorder`, `ButtonHover` | Secondary buttons and control outlines |
| `Hover` | A 6% tint of `Text` for hovered rows |
| `FocusRing` | Keyboard focus |
| `CloseHover` | Windows close button under the pointer, with an `OnAccent` glyph |

Text and background pairs reach 4.5:1 in both themes. `Faint` is too weak on
`Selection` and on the diff change colors, so those places use `Muted`. Status
badges have a `Panel` fill for the same reason. Outlines from `ButtonBorder`
follow the spec and reach only 1.5:1, below the 3:1 that WCAG asks of a control
boundary.

**The Signed Change Rule.** Keep the sign or letter beside every color that
reports a change: + and − in diffs, M, A, D, R, U, T and ! on files.

**The Token Rule.** Views name a token through `DynamicResource`. Hex values
live only in the token file.

## Typography

Inter carries all UI text, including branch names, paths, hashes and counts.
Columns of numbers use tabular figures. JetBrains Mono is for the diff body
only, with ligatures off so the characters match the file. Both fonts ship with
the app. Sizes follow the roles in the frontmatter.

## Layout

Measurements are Avalonia device-independent units. The window opens at
1100 × 680 and cannot shrink below 960 × 600.

From top to bottom: a 40-unit title bar, a 44-unit tab strip, the body and a
28-unit status bar. The title bar and tab strip each add a one-unit divider. The
home tab
fills the body with a page of at most 1360 units and 32 units of padding. A
repository tab puts a 280-unit sidebar, adjustable from 220 to 320, beside the
workspace.

The workspace has a header with the repository name, path, branch and actions,
then a 44-unit view switcher:

- **Changes.** File lists and the commit box in a column from 320 to 560 units,
  the diff in the rest. The two lists size to their files until the splitter is
  moved, and share the height when both are long. Both lists, and the files of a
  commit, show flat or as a tree with 16 units of indent per level.
- **History.** Search and commit type above a table. A commit opens in the same
  place. From 980 units of width its files keep a 380-unit column beside the
  diff. Narrower, the diff replaces the list.
- **Branches** and **Stashes.** A filter above outlined rows and, for remotes,
  tags and submodules, a tree.

A diff header narrower than 640 units moves its tools under the path.

## Elevation & Depth

Depth comes from tone: `Chrome` around `Panel`, `Panel2` for table headers.
There are no shadows, gradients, blur or transitions of our own.

## Shapes

Radii are 4 for badges and ref chips, 6 for small buttons and file rows, 7 for
text boxes, 8 for buttons and cards, 10 for the history table and pop-ups and 12
for the home table. Filter chips are pills. Dividers are always one unit.

Icons are outlines on a 24-unit grid with a 1.8 stroke and round ends, drawn at
11 to 16 units. They live in
[Icons.cs](src/RepoLark.Desktop/Icons.cs). Do not use emoji.

## Components

- **Tabs.** The home tab is 44 units wide and cannot close. Repository tabs are
  210 wide, show name over branch, a dirty dot and a close button, and scroll
  sideways. The active one takes the `Panel` fill and a 2-unit `Accent` line.
- **Buttons.** Secondary is the default at 32 units. Primary is 36 and reserved
  for adding a repository, confirming trust, committing and pushing when ahead. `small`,
  `link`, `danger` and `iconButton` cover the rest. Actions that are not built
  yet stay visible, disabled, with a tooltip that says so.
- **Search and chips.** Search filters as you type and Esc clears it. One chip
  is always selected, and each shows its count.
- **File rows.** A 28-unit row in the Changes view and 36 in a commit, with a 15-unit badge, the file name and its
  folder after it, all in one size and weight.
- **History.** 40-unit rows: graph, subject and chips, author, short ID and age.
  Lanes are 16 units apart and close up past eight. Filtering hides the graph.
- **Home table.** 60-unit rows with a pin, name over path, branch, local changes,
  sync, remote, last commit and actions. Pinned repositories come first.
- **Diff.** 22-unit lines in four columns: old number, new number, sign and code.
  Long lines scroll sideways. A 2-unit bar marks the selected line. **Split view**
  puts number, sign and code of the old line beside those of the new one, with
  `Panel2` where a side has no line. Below 600 units the diff stays unified.
- **Title bar.** The app menu, logo and name, then quick jump (at least 300 wide),
  the theme button and the window controls. Empty space drags the window.
  Windows has 46 × 40 caption buttons flush to the corner, Linux has 24-unit round
  ones, and macOS keeps its traffic lights in 78 units on the left with the menu in
  the system menu bar.
- **Quick jump.** A 460-unit pop-up under its button: a search box over 44-unit
  results, each with an icon, title, detail and kind.
- **Errors.** An error note sits in the area that failed. RepoLark's message comes
  first and Git's own text follows in `Text`, selectable, scrolling after eight
  lines (fewer in the header of a short window). The status bar holds progress,
  Cancel and the time of the last refresh.

## Keyboard

Every focused control shows a 2-unit `FocusRing`, outside buttons and inside
rows. Tab stops once on a list, chip row or tab strip and the arrow keys move
within it. Ctrl+Tab and Ctrl+Shift+Tab switch tabs, Ctrl+W (Cmd+W on macOS)
closes one, Ctrl+K (Cmd+K on macOS) opens quick jump, F5 refreshes and Esc clears
a search or closes a pop-up. A tab's close button is not a Tab stop; use the
shortcut. The window controls are not Tab stops either, as with system ones.

## Do's and Don'ts

### Do:

- **Do** keep history rows 40 units tall and let graph lanes reach over the
  divider.
- **Do** give icon buttons accessible names and tooltips.
- **Do** give list rows a readable name for screen readers.

### Don't:

- **Don't** add shadows, gradients or blur.
- **Don't** draw graph connections across filtered history.
- **Don't** report an error in a modal dialog.
