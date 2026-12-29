# Build and run from source

## Run locally

Install the .NET 10 SDK, and Git 2.25 or later on your PATH. Staging and unstaging
need that version. A desktop launch also looks in standard installation folders
and checks that Git has the required commands. Choose a full Git installation
in Settings if a command is missing. After approval, RepoLark checks Git's
working tree, Git directory and shared directory against the inspected paths.
Open a changed repository again to review where it leads.

From the repository root, run

```sh
dotnet restore RepoLark.sln
dotnet build RepoLark.sln -c Release --no-restore
dotnet test RepoLark.sln -c Release --no-build
dotnet run --project src/RepoLark.Desktop -c Release --no-build
```

The test suite runs headlessly. Integration tests create and remove temporary
repositories with fixed identities and dates. They need no remote or account.
See [accessibility checks](accessibility.md) and [performance](performance.md)
for what is measured and what needs a real desktop.

## Build packages

With PowerShell 7, run `pwsh build/publish.ps1` on a supported host.
Use `-Runtime` to select a target explicitly. The script writes self-contained
builds under `artifacts/`.

| Target | Runtime | Output | Built on |
| --- | --- | --- | --- |
| Windows | win-x64, win-arm64 | ZIP and installer | Windows with Inno Setup for the installer |
| macOS Apple Silicon | osx-arm64 | DMG with RepoLark.app | macOS |
| macOS Intel | osx-x64 | DMG with RepoLark.app | macOS |
| Linux | linux-x64, linux-arm64 | tar.gz and Debian package | Linux for the Debian package |

The Debian package needs `dpkg-deb`. On another system the script writes the
tar.gz only and says so. The installer needs [Inno Setup](https://jrsoftware.org/isinfo.php)
6.3 or later, and without it the script writes the ZIP only and says so.

After a Release build and `publish.ps1`, `pwsh build/test-packages.ps1 -Runtime win-x64`
or `linux-x64`, or their Arm64 twins on Arm, installs an earlier version, upgrades it, interrupts and repairs that, and
removes it. It compares settings, a commit draft and a repository before and after. On
Windows, use an account that does not have RepoLark. On Linux it changes nothing outside a
temporary folder. CI runs it on both.
