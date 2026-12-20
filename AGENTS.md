# RepoLark development

Follow [the plan](docs/RepoLark-Plan.md) and [project boundaries](CONTRIBUTING.md).
Use .NET 10, Avalonia, CommunityToolkit.Mvvm and xUnit. Keep shared versions in
Directory.Build.props and test dependencies in tests/Directory.Build.props.

- Keep Core independent of the desktop framework, process execution and storage.
- Run integration tests against disposable repositories. Never use a developer's
  working copy as a test fixture.
- Require repository trust before running Git. Use argument lists, respect hooks,
  keep credentials out of logs and avoid automatic retries of writes.
- Build and test with the Release commands in README.md. For packaging changes,
  run build/publish.ps1 and verify the archive on the target platform.
- Use conventional commit titles. Keep generated output out of version control.
