param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][version]$Version,
    [Parameter(Mandatory)][string]$Work
)

$ErrorActionPreference = 'Stop'
if ($Version.Major -lt 1 -or $Version.Revision -ne 0) {
    throw 'Use a four-part StoreVersion with nonzero major and zero revision.'
}

$makeAppx = (Get-Command makeappx.exe -ErrorAction SilentlyContinue).Source
if (!$makeAppx) {
    $cache = $env:NUGET_PACKAGES ?? "$HOME\.nuget\packages"
    $makeAppx = (Get-Item "$cache\microsoft.windows.sdk.buildtools\*\bin\*\x64\makeappx.exe",
        "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1).FullName
}
if (!$makeAppx) { throw 'MakeAppx.exe required. Add the Windows SDK tools directory to PATH.' }

$package = [IO.Path]::ChangeExtension($Archive, 'msix')

$layout = "$Work/layout"
Expand-Archive -LiteralPath $Archive -DestinationPath $layout
$manifest = Get-Content "$PSScriptRoot/AppxManifest.xml.in" -Raw
$manifest.Replace('$VERSION', $Version.ToString()) | Set-Content "$layout/AppxManifest.xml"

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

& $makeAppx pack /d $layout /p "$Work/check.msix" /o | Select-Object -Last 5 | Out-Host
if ($LASTEXITCODE) { throw 'MSIX packing failed' }
& $makeAppx unpack /p "$Work/check.msix" /d "$Work/unpacked" /o | Select-Object -Last 5 | Out-Host
if ($LASTEXITCODE) { throw 'MSIX unpack failed' }
Get-ChildItem $layout -File -Recurse | ForEach-Object {
    $relative = [IO.Path]::GetRelativePath((Resolve-Path $layout).Path, $_.FullName)
    if ((Get-FileHash $_.FullName).Hash -ne (Get-FileHash "$Work/unpacked/$relative").Hash) {
        throw "MSIX payload mismatch for $relative"
    }
}
Move-Item -LiteralPath "$Work/check.msix" -Destination $package -Force
Get-FileHash $package
