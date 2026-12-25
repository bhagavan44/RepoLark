# Accessibility checks

## What the tests check

`AccessibilityTests` opens the main views, menus, review cards and forms on real,
disposable repositories. It looks at each in both themes, in the smallest window
(960 × 600), at 100%, 125% and 200% display scale, and once more with the interface
size at 125%. It fails when:

- a control has no name;
- Tab does not reach a control, or cannot leave one;
- opening a card leaves the focus outside it, or closing it loses the focus;
- a color is the only sign of something the audit knows how to look for;
- text has less contrast than 4.5:1, or 3:1 when it is large, or an outline less than 3:1;
- something is cut off, overlaps, or is shortened without a tooltip.

`KeyboardFlowTests` goes from adding a repository to a fast-forward with keys alone.
The system's folder picker is outside the app, so the test gives its answer.

Set `REPOLARK_SCREENSHOTS` to an existing folder to keep a picture of each view:

```sh
dotnet test tests/RepoLark.Desktop.Tests -c Release --filter "FullyQualifiedName~AccessibilityTests"
```

## Known exceptions

These need a decision about the design, so the audit lets them pass:

- `Deleted` on `Selection` in the light theme is 4.46:1.
- `Accent` on `Selection` in the dark theme is 2.89:1. The check mark on it has more.
- The border of buttons and lists is about 1.5:1, as `DESIGN.md` sets it.
- The chosen filter chip and segment differ from the others mainly in color.

In the smallest window at 125% interface size, the conflict resolver needs the
sidebar folded, and an open card covers part of the view below it.

## By hand, on each system

The tests draw without a desktop. They cannot check a screen reader, the window's
frame, the clipboard or an installed package. **None of these has been checked yet.**
Record the revision, system version, screen reader version and result for each.

On every system, with the packaged app:

- [ ] The screen reader says the name, role and state of controls on the home page, and in Changes, History and Branches.
- [ ] It announces an error, and the end of a long operation.
- [ ] A repository can be added with the folder picker, staged, committed, pushed and pulled without a mouse.
- [ ] The focus comes back to the app after a menu, the folder picker and switching windows.
- [ ] Text can be copied and pasted with the keyboard.
- [ ] Nothing is cut off at 100%, 125% and 200% display scale, and after moving to a display with another scale.
- [ ] Both themes are readable, and the app follows the system when its theme changes.

Windows:

- [ ] Narrator and NVDA.
- [ ] Minimize, maximize, snap and close, with keys and with the title bar.
- [ ] A contrast theme, and a larger text size in Settings.

macOS:

- [ ] VoiceOver.
- [ ] ⌘ shortcuts, the menu bar and full screen.
- [ ] Full keyboard access, and Increase contrast.

Linux:

- [ ] Orca, on GNOME.
- [ ] X11, and Wayland with XWayland.
- [ ] Moving, resizing and closing the window with the desktop's own keys.
