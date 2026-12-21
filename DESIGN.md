---
name: RepoLark
description: A desktop Git workspace for inspecting repositories and reviewing changes.
colors:
  primary: "#007568"
  ink: "#006B60"
  ink-dark: "#6BE2C4"
  removed: "#AB2636"
  removed-dark: "#FF9FA7"
  canvas: "#F6F8FA"
  canvas-dark: "#15191E"
  surface: "#FFFFFF"
  surface-dark: "#1F252C"
  line: "#D9E0E6"
  line-dark: "#37424C"
typography:
  welcome:
    fontSize: "26px"
    fontWeight: 600
  title:
    fontSize: "24px"
    fontWeight: 600
  brand:
    fontSize: "19px"
    fontWeight: 700
  subject:
    fontSize: "16px"
    fontWeight: 600
  metadata:
    fontSize: "12px"
  ref:
    fontSize: "12px"
    fontWeight: 600
  diff:
    fontSize: "13px"
    fontFamily: "Consolas, Menlo, DejaVu Sans Mono, monospace"
rounded:
  workspace: "8px"
spacing:
  hunks: "6px"
  filters: "8px"
  actions: "10px"
  inset: "14px"
  lane: "16px"
components:
  button-primary:
    backgroundColor: "{colors.primary}"
    textColor: "{colors.surface}"
    padding: "8px 16px"
  theme-picker:
    width: "112px"
  status-filter:
    width: "136px"
  workspace:
    backgroundColor: "{colors.surface}"
    rounded: "{rounded.workspace}"
  history-row:
    height: "48px"
  diff-line:
    backgroundColor: "{colors.canvas}"
    typography: "{typography.diff}"
    padding: "0 10px"
  commit-subject:
    typography: "{typography.subject}"
---

# Design System: RepoLark

## Overview

**Creative North Star: "The Git Workbench"**

RepoLark keeps one steady workspace for inspecting changes. The repository stays in view while the same panel moves from working files to history, commit details and individual lines.

The interface is calm, precise and compact. Follow a graph lane down the left, scan subjects through the middle and check IDs on the right. In a diff, the two number columns keep their place even when one side of a change is empty.

**Key Characteristics:**

- One flat work surface with thin dividers.
- Aligned columns for repeated comparisons.
- Signed changes that remain readable without color.

## Colors

Cool neutrals frame the work. The table pairs each Avalonia brush with its light and dark tokens, in that order.

| Resource | Light | Dark | Use |
| --- | --- | --- | --- |
| CanvasBrush | Mist (`canvas`) | Charcoal (`canvas-dark`) | Window and unified diff |
| Surface | White (`surface`) | Slate (`surface-dark`) | Header and workspace panel |
| Line | `line` | `line-dark` | Panel outline, header and footer rules, diff gutter |
| Ink | Teal (`ink`) | Mint (`ink-dark`) | Icons, candidate folder path, branch, file state, graph, refs, IDs and additions |
| Removed | Crimson (`removed`) | Rose (`removed-dark`) | Deleted lines and removal count |

The primary button keeps the same teal fill and white text across themes. Fluent supplies ordinary text and selection colors.

**The Signed Change Rule.** Keep the sign beside every addition and removal, including the totals above the diff.

## Typography

Avalonia Fluent supplies the UI family, body metrics and control text. Explicit sizes follow the roles in the frontmatter. Only the patch and its line numbers use the monospace stack. Keep commit IDs in the UI family.

Use semibold for history subjects, branch names and summaries. Secondary text recedes through opacity. Authors and dates use 80%, the repository path and Git version use 75%, and line numbers use 72%.

## Layout

Measurements in `px` represent Avalonia device-independent units. Padding in the tokens follows vertical then horizontal order. The window opens at 920 × 600 with a 560 × 420 minimum. The header and footer size to content. The middle fills the remaining space.

The header, workspace and footer share a 24-unit horizontal inset. Vertical insets are 12, 16 and 8 units respectively. Below 520 units of window height, the horizontal inset drops to 16 and vertical insets to 6, 8 and 4. Controls and graph rows keep their size.

Inside the workspace, headings, filters and file rows share a 14-unit inset. Flexible columns absorb resizing. Long subjects and file paths truncate with tooltips. The trust path wraps and scrolls within 88 units of height.

Below 700 units of window width, each working file uses a full second line beneath its status and change type. At 1200 units and above, opening a diff keeps the filtered commit files in a 420-unit pane on the left. The patch fills the remaining width. Narrowing the window keeps the patch and selected hunk in view, with **← Files** returning to the list.

## Elevation & Depth

The header and workspace sit on the canvas with one-unit rules. Returning to the canvas color behind patch text distinguishes the reading area. RepoLark defines no custom shadows or transitions.

## Shapes

The workspace clips its contents to a rounded outline. List rows share that boundary. Fluent controls keep their theme shapes. The header carries a 22-unit branch mark and the welcome screen uses a folder outline with a three-unit stroke.

## Components

- **Entry and trust.** Center the welcome stack with 12-unit gaps. The trust prompt limits its width to 480 and uses 14-unit gaps. Show the full candidate path before the warning and the paired actions.
- **Buttons and theme.** Reserve the primary style for **Choose folder…** and **Trust and open**. Refresh, navigation and Cancel use standard buttons. The theme picker offers System, Light and Dark. Fluent handles hover, focus, pressed and disabled visuals.
- **Filters.** A flexible query field precedes a status or type selector and Clear. History and commit file selectors measure 150 units. Center a scope-specific empty message in the list area when filters match nothing.
- **File lists.** Working rows allocate 126 units to state and 112 to action, then give the rest to the path. Commit files use 110 for action, a flexible path and a trailing **Diff →**.
- **History.** Stack subject over author and refs, opposite short ID over date. Start graph lanes 12 units from the graph edge. Draw two-unit strokes through consecutive rows and center a five-unit-radius node vertically. The graph starts at 48 units wide and grows with lane count. Filtering hides it.
- **Commit and diff.** Details hide the location, branch and tracking lines to make room for commit information. Keep labels and full ID selectable. Right-align old and new numbers in separate 60-unit columns. Leave 10 units on each side of the gutter rule and scroll long lines horizontally. Hide hunk controls when no hunks exist and disable unavailable directions. Returning restores focus to the file or history list.
- **Status.** Wrap progress and errors to two lines beside Cancel and the Git version. Provide the full message in a tooltip. During reads, show Cancel and disable conflicting navigation. Keep the last refresh information after cancellation.

## Do's and Don'ts

### Do:

- **Do** keep history rows 48 units tall so graph segments meet.
- **Do** give arrow controls accessible names and tooltips.

### Don't:

- **Don't** turn list rows into floating cards or add decorative shadows.
- **Don't** draw graph connections across filtered history.

Source files in [RepoLark.Desktop](src/RepoLark.Desktop/) include [MainWindow.axaml](src/RepoLark.Desktop/MainWindow.axaml) for layout and resources, [GraphCell.cs](src/RepoLark.Desktop/GraphCell.cs) for drawing, [HistoryViewModel.cs](src/RepoLark.Desktop/HistoryViewModel.cs) for filtering and [MainWindow.axaml.cs](src/RepoLark.Desktop/MainWindow.axaml.cs) for interaction states.
