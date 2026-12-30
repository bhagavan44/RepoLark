param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string]$Runtime = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier,
    [switch]$Store,
    [switch]$VerifyOnly,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Push-Location $root
try {
    if ($Store) {
        if (!$IsWindows -or $Runtime -ne 'win-x64') { throw 'Store builds require Windows and win-x64.' }
        & "$PSScriptRoot/store.ps1" -VerifyOnly:$VerifyOnly -SkipTests:$SkipTests
        return
    }
    if ($VerifyOnly -or $SkipTests) { throw '-VerifyOnly and -SkipTests require -Store.' }
    if ($Runtime -like 'osx-*' -and !$IsMacOS) { throw 'macOS disk images are built on macOS.' }

    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $name = "RepoLark-$version-$Runtime"
    $output = "artifacts/publish/$name"
    dotnet publish src/RepoLark.Desktop -c Release -r $Runtime --self-contained -o $output
    if ($LASTEXITCODE) { throw 'Publish failed' }

    . "$PSScriptRoot/Packages.ps1"
    Add-Licenses $output $Runtime
    # A release needs every package, so there a missing tool is an error.
    $missingTool = $env:GITHUB_ACTIONS -eq 'true' ? 'Stop' : 'Continue'
    if ($Runtime -like 'win-*') {
        Compress-Archive -Path "$output/*" -DestinationPath "artifacts/$name.zip" -Force
        $compiler = Find-InnoSetup
        if ($compiler) {
            New-WindowsInstaller $compiler $output $version $name $Runtime
        } else {
            Write-Warning 'No installer: it is built on Windows with Inno Setup 6.3 or later.' -WarningAction $missingTool
        }
    } elseif ($Runtime -like 'osx-*') {
        New-DiskImage $output $version $name
    } else {
        tar -czf "artifacts/$name.tar.gz" -C artifacts/publish $name
        if ($LASTEXITCODE) { throw 'Archive failed' }
        if ($IsLinux -and (Get-Command dpkg-deb -ErrorAction SilentlyContinue)) {
            New-DebianPackage $output $version $name $Runtime
        } else {
            Write-Warning 'No Debian package: it is built on Linux with dpkg-deb.' -WarningAction $missingTool
        }
    }
} finally {
    Pop-Location
}
