# Called by publish.ps1 from the repository root.
# -SkipTests is for a release, whose commit passed its tests on main before it was published.
param([switch]$VerifyOnly, [switch]$SkipTests)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/StoreChecks.ps1"
$release = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$version = Get-StoreVersion $release -VerifyOnly:$VerifyOnly
$revision = git rev-parse --verify HEAD
if ($LASTEXITCODE -or $revision -cnotmatch '^(?:[a-f0-9]{40}|[a-f0-9]{64})$') { throw 'Cannot identify HEAD.' }
if ($env:GITHUB_ACTIONS -eq 'true' -and $revision -cne $env:GITHUB_SHA) { throw 'Unexpected checkout.' }

function Assert-CleanSource {
    $status = git status --porcelain --untracked-files=all
    if ($LASTEXITCODE -or $status) { throw 'Store builds require a clean working tree.' }
    $head = git rev-parse HEAD
    if ($LASTEXITCODE -or $head -cne $revision) { throw 'Source changed during the build.' }
}
Assert-CleanSource

$mode = if ($VerifyOnly) { 'verification' } else { 'candidate' }
$run = [guid]::NewGuid().ToString('N')
$destination = if ($VerifyOnly) { "artifacts/store/$mode/$run" } else { "artifacts/store/$mode/$version" }
if (Test-Path -LiteralPath $destination) { throw "Refusing to overwrite $destination" }
$name = "RepoLark-$version-win-x64"
$makeAppx = (Get-Command makeappx.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$makeAppx) {
    $cache = $env:NUGET_PACKAGES ?? "$HOME\.nuget\packages"
    $makeAppx = (Get-Item "$cache\microsoft.windows.sdk.buildtools\*\bin\*\x64\makeappx.exe",
        "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1).FullName
}
if (!$makeAppx) { throw 'MakeAppx.exe required. Add the Windows SDK tools directory to PATH.' }

$stage = New-Item -ItemType Directory -Path "artifacts/store/$run"
try {
    $work = $stage.FullName
    $layout = "$work/layout"
    $result = New-Item -ItemType Directory -Path "$work/validated"
    $zip = "$result/$name.zip"
    $package = "$result/$name.msix"
    $sdk = dotnet --version
    if ($LASTEXITCODE -or $sdk -notlike '10.*') { throw '.NET 10 SDK required.' }
    $tests = $null
    if (!$SkipTests) {
        dotnet restore RepoLark.sln
        if ($LASTEXITCODE) { throw 'Restore failed.' }
        dotnet build RepoLark.sln -c Release --no-restore
        if ($LASTEXITCODE) { throw 'Release build failed.' }
        dotnet test RepoLark.sln -c Release --no-build --logger trx --results-directory "$work/tests"
        if ($LASTEXITCODE) { throw 'Release tests failed.' }
        $tests = Get-StoreTestCounts "$work/tests"
    }

    dotnet publish src/RepoLark.Desktop -c Release -r win-x64 --self-contained -o $layout "-p:Version=$version" -p:DebugType=None
    if ($LASTEXITCODE) { throw 'Windows publish failed.' }
    . "$PSScriptRoot/Packages.ps1"
    Add-Licenses $layout win-x64
    Compress-Archive -Path "$layout/*" -DestinationPath $zip
    $manifest = Get-Content "$PSScriptRoot/AppxManifest.xml.in" -Raw
    $manifest.Replace('$VERSION', $version) | Set-Content "$layout/AppxManifest.xml"

    Add-Type -AssemblyName System.Drawing
    New-Item "$layout/Assets" -ItemType Directory -Force | Out-Null
    $icon = [Drawing.Image]::FromFile("$PSScriptRoot/../src/RepoLark.Desktop/Assets/RepoLark.png")
    try {
        foreach ($asset in @{ StoreLogo = 50; Square44 = 44; Square150 = 150 }.GetEnumerator()) {
            $bitmap = [Drawing.Bitmap]::new($icon, $asset.Value, $asset.Value)
            try {
                $bitmap.Save("$layout/Assets/$($asset.Key).png", [Drawing.Imaging.ImageFormat]::Png)
            } finally { $bitmap.Dispose() }
        }
    } finally { $icon.Dispose() }

    & $makeAppx pack /d $layout /p $package | Select-Object -Last 5 | Out-Host
    if ($LASTEXITCODE) { throw 'MSIX packing failed.' }
    & $makeAppx unpack /p $package /d "$work/unpacked" | Select-Object -Last 5 | Out-Host
    if ($LASTEXITCODE) { throw 'MSIX extraction failed.' }
    $counts = Test-StorePackage $package $zip $layout "$work/unpacked" $version $revision
    Assert-CleanSource
    $hash = (Get-FileHash $package).Hash
    [ordered]@{
        mode = $mode
        version = $version
        revision = $revision
        package = "$name.msix"
        sha256 = $hash
        architecture = 'x64'
        signed = $false
        sdk = $sdk
        makeAppx = (Get-Item $makeAppx).VersionInfo.FileVersion
        testsPassed = $tests
        validation = $counts
    } | ConvertTo-Json -Depth 4 | Set-Content "$result/release.json"
    Get-FileHash $package, $zip, "$result/release.json" | ForEach-Object {
        "$($_.Hash)  $([IO.Path]::GetFileName($_.Path))"
    } | Set-Content "$result/SHA256SUMS"

    # One same-volume move. A concurrent build cannot replace a prior validated result.
    [IO.Directory]::CreateDirectory((Join-Path $PWD.Path (Split-Path $destination))) | Out-Null
    [IO.Directory]::Move($result.FullName, (Join-Path $PWD.Path $destination))
    Write-Host "$mode $destination/$name.msix SHA256 $hash"
    if ($env:GITHUB_ACTIONS -eq 'true') {
        "directory=$destination", "version=$version", "mode=$mode" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
        "Store $mode $version ($revision)", "MSIX SHA-256 $hash" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY
    }
} finally {
    if ($stage.Parent.FullName -eq (Join-Path (Split-Path $PSScriptRoot) 'artifacts' 'store') -and $stage.Name -eq $run) {
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
}
