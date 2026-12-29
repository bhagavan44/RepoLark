# AGENTS.md

Follow [the plan](docs/RepoLark-Plan.md) and [project boundaries](CONTRIBUTING.md).
Use .NET 10, Avalonia, CommunityToolkit.Mvvm and xUnit. Keep shared versions in
Directory.Build.props and test dependencies in tests/Directory.Build.props.

- Keep Core independent of the desktop framework, process execution and storage.
- Run integration tests against disposable repositories. Never use a developer's
  working copy as a test fixture.
- Require repository trust before running Git. Use argument lists, respect hooks,
  keep credentials out of logs and avoid automatic retries of writes.
- Build and test with the Release commands in docs/building.md. For packaging changes,
  run build/publish.ps1 and verify the archive on the target platform.
- Use conventional commit titles. Keep generated output out of version control.
- Commit under the repository owner's Git identity, as on their own commits on
  main, never as Claude or another assistant. Add no AI attribution: no
  `Co-Authored-By` or session trailers in commits, and no "Generated with" or
  session links in pull requests, comments or reviews.

## UI redesign

The UI is being refactored to a new design. The rules above still apply; this
section covers the UI layer only.

- Source of truth: [UI spec](docs/ui-spec.md) for tokens, layout, behaviour and
  platform chrome; `design/*.html` and `design/*.png` for the visuals (open the
  HTML for exact colors and spacing, compare screens against the PNGs).
- Work from `docs/refactor-plan.md` once I have approved it, one step at a time
  on `feature/ui-redesign`. Each step leaves the app building and running; stop
  after each step and tell me what to check.
- Change the UI layer only: Views, styles, themes, window chrome and the
  view-model properties the new layout needs. Do not change Core, Git or service
  logic unless the approved plan says so.
- Keep existing features the design doesn't show; restyle them with the same
  tokens rather than removing them. Do not add screens or settings beyond the
  spec and the plan.
- Use the stock Fluent look only as a base: restyle every control we use in
  `Themes/Controls.axaml` to match the design.
- Every color comes from `Themes/Tokens.axaml` (Light and Dark
  ThemeDictionaries) via DynamicResource. No hex values or hard-coded brushes in
  views.
- Fonts: bundled Inter for all UI text, with tabular figures where numbers line up;
  bundled JetBrains Mono only for the diff body. Never rely on system fonts.
- Theme follows the OS by default; the title-bar toggle overrides it and the choice
  is remembered.
- Never block the UI thread; long Git operations report progress in the status bar
  and show errors inline, not in modal dialogs.
- Custom title bar and tab strip on all platforms (spec section 6). Check drag,
  maximize and resize on Windows, macOS and Linux when chrome changes.
- When something in the spec can't be done in our Avalonia version on one
  platform, stop and say so with options rather than working around it.