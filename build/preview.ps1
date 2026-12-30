param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64','linux-x64','linux-arm64','osx-x64','osx-arm64')][string]$Runtime,
    # Only starts the packages, without the measurements, which need a Release build of the tests. For the release.
    [switch]$LaunchOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$name = "RepoLark-$version-$Runtime"
$report = "$root/artifacts/preview-$Runtime.txt"
$temp = [IO.Directory]::CreateTempSubdirectory('RepoLark-preview-')
$previous = $env:REPOLARK_PREVIEW_REPORT
try {
    if (!$LaunchOnly) {
        $env:REPOLARK_PREVIEW_REPORT = $report
        dotnet test "$root/tests/RepoLark.IntegrationTests" -c Release --no-build --filter FullyQualifiedName~DesktopPreviewTests
        if ($LASTEXITCODE -or !(Test-Path $report)) { throw 'Preview fixture failed.' }
        Get-Content $report
    }

    function Add-Inventory([string]$package, [string[]]$entries) {
        $file = Get-Item $package
        $hash = (Get-FileHash $package -Algorithm SHA256).Hash.ToLowerInvariant()
        "$($file.Name): $($file.Length) bytes, $($entries.Count) entries, SHA-256 $hash" |
            Tee-Object -FilePath $report -Append
    }

    function Test-Launch([string]$exe, [string]$source) {
        $process = Start-Process -FilePath $exe -WorkingDirectory $temp.FullName -PassThru
        try {
            if ($process.WaitForExit(8000)) {
                throw "Desktop from $source exited early ($($process.ExitCode))."
            }
            if ($IsWindows -and !$process.Responding) { throw 'Desktop stopped responding.' }
        } finally {
            if (!$process.HasExited) { $process.Kill($true) }
            if (!$process.WaitForExit(5000)) { throw 'Desktop did not stop.' }
            $process.Dispose()
        }
        "$source ran for 8 seconds and stopped. Interactive checks pending." | Tee-Object -FilePath $report -Append
    }

    if ($IsWindows) {
        $zip = "$root/artifacts/$name.zip"
        Expand-Archive $zip -DestinationPath $temp.FullName
        Add-Inventory $zip (Get-ChildItem $temp.FullName -Recurse -File).FullName
        Test-Launch (Join-Path $temp.FullName 'RepoLark.Desktop.exe') "$name.zip"
    } elseif ($IsMacOS) {
        $dmg = "$root/artifacts/$name.dmg"
        $mount = Join-Path $temp.FullName 'image'
        hdiutil attach $dmg -nobrowse -readonly -mountpoint $mount | Out-Null
        if ($LASTEXITCODE) { throw 'Mounting failed.' }
        try {
            cp -R "$mount/RepoLark.app" $temp.FullName
            if ($LASTEXITCODE) { throw 'Copy failed.' }
        } finally { hdiutil detach $mount -force | Out-Null }
        $app = Join-Path $temp.FullName 'RepoLark.app'
        codesign --verify --deep --strict $app
        if ($LASTEXITCODE) { throw 'Signature verification failed.' }
        Add-Inventory $dmg (Get-ChildItem $app -Recurse -File).FullName
        Test-Launch "$app/Contents/MacOS/RepoLark.Desktop" "$name.dmg"
    } else {
        $archive = "$root/artifacts/$name.tar.gz"
        tar -xzf $archive -C $temp.FullName
        if ($LASTEXITCODE) { throw 'Extraction failed.' }
        Add-Inventory $archive (tar -tzf $archive)
        Test-Launch (Join-Path $temp.FullName "$name/RepoLark.Desktop") "$name.tar.gz"

        # Unpacked rather than installed, so the check needs no administrator and changes no system.
        $deb = "$root/artifacts/$name.deb"
        $unpacked = Join-Path $temp.FullName 'deb'
        dpkg-deb -x $deb $unpacked
        if ($LASTEXITCODE) { throw 'Unpacking failed.' }
        Add-Inventory $deb (dpkg-deb -c $deb)
        dpkg-deb -f $deb Depends Recommends | Tee-Object -FilePath $report -Append
        Test-Launch "$unpacked/usr/bin/repolark" "$name.deb"
    }
} catch {
    "FAILED: $_" | Add-Content $report
    throw
} finally {
    $env:REPOLARK_PREVIEW_REPORT = $previous
    $temp.Delete($true)
}
