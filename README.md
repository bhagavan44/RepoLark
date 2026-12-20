# RepoLark

RepoLark is a desktop Git client in early development for Windows, macOS and Linux.
Its first goal is to help developers see which repositories need attention and review
exactly what they are about to commit.

The current prototype opens an empty repository manager. Repository registration,
status, history and Git operations are planned. See the [delivery plan](docs/RepoLark-Plan.md).

## Run locally

Install the .NET 10 SDK and Git on your PATH. From the repository root, run

```sh
dotnet restore RepoLark.sln
dotnet build RepoLark.sln -c Release --no-restore
dotnet test RepoLark.sln -c Release --no-build
dotnet run --project src/RepoLark.Desktop -c Release --no-build
```

The test suite runs headlessly. Integration tests create and remove temporary
repositories with fixed identities and dates. They need no remote or account.

## Build a portable archive

With PowerShell 7, run `pwsh build/publish.ps1` on a supported host.
Use `-Runtime` to select a target explicitly. The script writes self-contained
builds under `artifacts/`. Git remains a separate prerequisite for Git workflows.

| Target | Runtime | Development archive |
| --- | --- | --- |
| Windows x64 | win-x64 | ZIP |
| macOS Intel and Apple Silicon | osx-x64, osx-arm64 | tar.gz |
| Linux x64 | linux-x64 | tar.gz |

These unsigned CI archives are for testing. Native macOS bundles and Debian
packages are future work.

## Contributing

Read the [contributor guide](CONTRIBUTING.md) and [code of conduct](CODE_OF_CONDUCT.md).
Report sensitive issues using the [security policy](SECURITY.md).
