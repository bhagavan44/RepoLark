param(
    [ValidateSet('win-x64', 'linux-x64', 'osx-x64', 'osx-arm64')]
    [string]$Runtime = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier,
    [switch]$Store
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Push-Location $root
$stage = $null
try {
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $destination = 'artifacts'
    $options = @()
    if ($Store) {
        if (!$IsWindows -or $Runtime -ne 'win-x64') { throw 'Store builds require Windows and win-x64.' }
        $version = "$version.0"
        $destination = 'artifacts/store'
        $options = @("-p:Version=$version", '-p:DebugType=None')
    }
    $name = "RepoLark-$version-$Runtime"
    $output = "$destination/publish/$name"
    if ($Store) {
        $stage = New-Item -ItemType Directory -Path "$destination/$([guid]::NewGuid())"
        $output = "$($stage.FullName)/publish"
    }
    dotnet publish src/RepoLark.Desktop -c Release -r $Runtime --self-contained -o $output @options
    if ($LASTEXITCODE) { throw 'Publish failed' }

    if ($Runtime -like 'win-*') {
        $zip = "$destination/$name.zip"
        Compress-Archive -Path "$output/*" -DestinationPath $zip -Force
        if ($Store) {
            & "$PSScriptRoot/store.ps1" -Archive $zip -Version $version -Work $stage.FullName
        }
    } else {
        tar -czf "artifacts/$name.tar.gz" -C artifacts/publish $name
        if ($LASTEXITCODE) { throw 'Archive failed' }
    }
} finally {
    Pop-Location
    if ($stage -and $stage.Parent.FullName -eq (Join-Path $root 'artifacts' 'store')) {
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
}
