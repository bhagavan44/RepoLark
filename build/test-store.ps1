# Offline checks. No Store account, test certificates or network access required.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/StoreChecks.ps1"

function Assert-Rejected([scriptblock]$Action, [string]$Reason) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -notlike "*$Reason*") { throw }
        return
    }
    throw "Expected rejection for $Reason."
}

if ((Get-StoreVersion '1.0.1' -VerifyOnly) -cne '1.0.1.0') { throw 'Wrong verification version.' }
if ((Get-StoreVersion '1.10.0') -cne '1.10.0.0') { throw 'Wrong candidate version.' }
foreach ($value in '1.0.0','1.0.1') {
    Assert-Rejected { Get-StoreVersion $value } 'must exceed'
}
foreach ($value in '0.0.1','1.2','1.2.3.4','1.01.2','1.2.3-beta') {
    Assert-Rejected { Get-StoreVersion $value -VerifyOnly } 'canonical'
}
Assert-Rejected { Get-StoreVersion '1.65536.0' } '65535'

$template = Get-Content "$PSScriptRoot/AppxManifest.xml.in" -Raw
$manifest = $template.Replace('$VERSION', '1.0.2.0')
Assert-StoreManifest ([xml]$manifest) '1.0.2.0'
Assert-Rejected { Assert-StoreManifest ([xml]$manifest) '1.0.3.0' } 'identity'
foreach ($field in 'BhagavanReddy.RepoLark','CN=E70CCDCF','Bhagavan Reddy','x64') {
    Assert-Rejected { Assert-StoreManifest ([xml]$manifest.Replace($field,'changed')) '1.0.2.0' } 'identity'
}
Assert-Rejected { Assert-StoreManifest ([xml]$manifest.Replace('runFullTrust','other')) '1.0.2.0' } 'capabilities'
Assert-Rejected { Get-StoreTestCounts $PSScriptRoot } 'Missing Release test suite'

# Exercise the 64 KiB boundary, a partial final block, truncation and tampering.
$bytes = [byte[]]::new(65537)
$bytes[-1] = 42
$buffer = [IO.MemoryStream]::new()
$writer = [IO.Compression.ZipArchive]::new($buffer, 'Create', $true)
$stream = $writer.CreateEntry('sample').Open()
$stream.Write($bytes)
$stream.Dispose()
$writer.Dispose()
$buffer.Position = 0
$reader = [IO.Compression.ZipArchive]::new($buffer, 'Read')
try {
    $entry = $reader.GetEntry('sample')
    $first = [Convert]::ToBase64String([Security.Cryptography.SHA256]::HashData([byte[]]::new(65536)))
    $last = [Convert]::ToBase64String([Security.Cryptography.SHA256]::HashData([byte[]]@(42)))
    $map = @{ Size = 65537; Block = @(@{Hash = $first}, @{Hash = $last}) }
    Assert-StoreBlocks $entry $map
    $map.Block[1].Hash = $first
    Assert-Rejected { Assert-StoreBlocks $entry $map } 'hash mismatch'
    $map.Block = @($map.Block[0])
    Assert-Rejected { Assert-StoreBlocks $entry $map } 'incomplete'
    $map.Size = 65536
    Assert-Rejected { Assert-StoreBlocks $entry $map } 'size mismatch'
} finally { $reader.Dispose() }
Write-Host 'Store safeguard tests passed.'
