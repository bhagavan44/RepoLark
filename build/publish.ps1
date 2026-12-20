param(
    [ValidateSet('win-x64', 'linux-x64', 'osx-x64', 'osx-arm64')]
    [string]$Runtime = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Push-Location $root
try {
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $name = "RepoLark-$version-$Runtime"
    $output = "artifacts/publish/$name"
    dotnet publish src/RepoLark.Desktop -c Release -r $Runtime --self-contained -o $output
    if ($LASTEXITCODE) { throw 'Publish failed' }

    if ($Runtime -like 'win-*') {
        Compress-Archive -Path "$output/*" -DestinationPath "artifacts/$name.zip" -Force
    } else {
        tar -czf "artifacts/$name.tar.gz" -C artifacts/publish $name
        if ($LASTEXITCODE) { throw 'Archive failed' }
    }
} finally {
    Pop-Location
}
