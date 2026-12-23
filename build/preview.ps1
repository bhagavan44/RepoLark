param(
    [Parameter(Mandatory)][ValidateSet('win-x64','linux-x64','osx-x64','osx-arm64')][string]$Runtime
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$name = "RepoLark-$version-$Runtime"
$report = "$root/artifacts/preview-$Runtime.txt"
$temp = [IO.Directory]::CreateTempSubdirectory('RepoLark-preview-')
$previous = $env:REPOLARK_PREVIEW_REPORT
try {
    $env:REPOLARK_PREVIEW_REPORT = $report
    dotnet test "$root/tests/RepoLark.IntegrationTests" -c Release --no-build --filter FullyQualifiedName~DesktopPreviewTests
    if ($LASTEXITCODE -or !(Test-Path $report)) { throw 'Preview fixture failed.' }
    Get-Content $report
    if ($IsWindows) {
        Expand-Archive "$root/artifacts/$name.zip" -DestinationPath $temp.FullName
        $exe = Join-Path $temp.FullName 'RepoLark.Desktop.exe'
    } else {
        tar -xzf "$root/artifacts/$name.tar.gz" -C $temp.FullName
        if ($LASTEXITCODE) { throw 'Extraction failed.' }
        $exe = Join-Path $temp.FullName "$name/RepoLark.Desktop"
    }
    $process = Start-Process -FilePath $exe -WorkingDirectory $temp.FullName -PassThru
    try {
        if ($process.WaitForExit(8000)) {
            throw "Desktop exited early ($($process.ExitCode))."
        }
        if ($IsWindows -and !$process.Responding) { throw 'Desktop stopped responding.' }
    } finally {
        if (!$process.HasExited) { $process.Kill($true) }
        if (!$process.WaitForExit(5000)) { throw 'Desktop did not stop.' }
        $process.Dispose()
    }
    "Extracted $name ran for 8 seconds and stopped. Interactive checks pending." | Tee-Object -FilePath $report -Append
} catch {
    "FAILED: $_" | Add-Content $report
    throw
} finally {
    $env:REPOLARK_PREVIEW_REPORT = $previous
    $temp.Delete($true)
}
