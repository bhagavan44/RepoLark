# Pure checks shared with the local regression tests.
function Get-StoreVersion([string]$Release, [switch]$VerifyOnly) {
    if ($Release -cnotmatch '^[1-9][0-9]*\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
        throw 'Expected a canonical major.minor.patch version with a positive major.'
    }
    $version = [version]"$Release.0"
    if ([Math]::Max($version.Major, [Math]::Max($version.Minor, $version.Build)) -gt 65535) {
        throw 'Store version components cannot exceed 65535.'
    }
    # Highest known upload, including packages awaiting certification or removal.
    $lastUpload = [version]'1.0.1.0'
    if (!$VerifyOnly -and $version -le $lastUpload) {
        throw "Candidate version must exceed $lastUpload. Use -VerifyOnly for a local rehearsal."
    }
    $version.ToString()
}

function Assert-StoreManifest([xml]$Manifest, [string]$Version) {
    $pkg = $Manifest.Package
    $id = $pkg.Identity
    $app = $pkg.Applications.Application
    $family = $pkg.Dependencies.TargetDeviceFamily
    if ($id.Name -cne 'BhagavanReddy.RepoLark' -or
        $id.Publisher -cne 'CN=E70CCDCF-25EF-482B-84EC-9F9080102E87' -or
        $id.ProcessorArchitecture -cne 'x64' -or $id.Version -cne $Version -or $id.ResourceId -or
        $pkg.Properties.DisplayName -cne 'RepoLark' -or $pkg.Properties.PublisherDisplayName -cne 'Bhagavan Reddy') {
        throw 'Wrong Store identity or version.'
    }
    $caps = $pkg.Capabilities.ChildNodes | Where-Object NodeType -eq Element
    if (@($caps).Count -ne 1 -or $caps.LocalName -cne 'Capability' -or $caps.Name -cne 'runFullTrust' -or
        $caps.NamespaceURI -cne 'http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities' -or
        @($family).Count -ne 1 -or $family.Name -cne 'Windows.Desktop' -or $family.MinVersion -cne '10.0.22000.0' -or
        @($app).Count -ne 1 -or $app.Id -cne 'RepoLark' -or $app.Executable -cne 'RepoLark.Desktop.exe' -or
        $app.EntryPoint -cne 'Windows.FullTrustApplication' -or $app.VisualElements.DisplayName -cne 'RepoLark') {
        throw 'Unexpected capabilities, device family or desktop entry point.'
    }
}

function Assert-StoreBlocks([IO.Compression.ZipArchiveEntry]$Entry, $File) {
    if ($Entry.Length -ne [long]$File.Size) { throw "Size mismatch for $($Entry.FullName)" }
    $stream = $Entry.Open()
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $buffer = [byte[]]::new(65536)
        $remaining = $Entry.Length
        foreach ($block in $File.Block) {
            $length = [Math]::Min([long]65536, $remaining)
            if (!$length) { throw 'Extra block in block map.' }
            $stream.ReadExactly($buffer, 0, $length)
            if ([Convert]::ToBase64String($sha.ComputeHash($buffer, 0, $length)) -cne $block.Hash) {
                throw "Block hash mismatch for $($Entry.FullName)"
            }
            $remaining -= $length
        }
        if ($remaining) { throw "Incomplete block map for $($Entry.FullName)" }
    } finally {
        $sha.Dispose()
        $stream.Dispose()
    }
}

function Test-StorePackage([string]$Package, [string]$Archive, [string]$Layout, [string]$Unpacked,
                           [string]$Version, [string]$Revision) {
    $manifest = [xml](Get-Content -LiteralPath "$Unpacked/AppxManifest.xml" -Raw)
    Assert-StoreManifest $manifest $Version
    $visual = $manifest.Package.Applications.Application.VisualElements
    $icons = @{ StoreLogo = 50; Square44 = 44; Square150 = 150 }
    foreach ($key in $icons.Keys) {
        $file = "Assets\$key.png"
        if ($file -cnotin @($manifest.Package.Properties.Logo, $visual.Square44x44Logo, $visual.Square150x150Logo)) {
            throw "Missing logo reference $file"
        }
        $image = [Drawing.Image]::FromFile("$Unpacked/$file")
        try {
            if ($image.Width -ne $icons[$key] -or $image.Height -ne $icons[$key]) { throw "Wrong dimensions for $file" }
        } finally { $image.Dispose() }
    }
    $exe = "$Unpacked/RepoLark.Desktop.exe"
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($exe))
    try {
        if ($pe.PEHeaders.CoffHeader.Machine -ne 'Amd64') { throw 'Expected an x64 app host.' }
    } finally { $pe.Dispose() }
    foreach ($binary in 'Desktop.exe','Desktop.dll','Git.dll','Infrastructure.dll','Core.dll') {
        $info = (Get-Item -LiteralPath "$Unpacked/RepoLark.$binary").VersionInfo
        if ($info.FileVersion -cne $Version -or $info.ProductVersion -cne "$Version+$Revision") {
            throw "Unexpected version or source revision in RepoLark.$binary"
        }
    }

    $msix = [IO.Compression.ZipFile]::OpenRead($Package)
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        if ($msix.GetEntry('AppxSignature.p7x')) { throw 'Expected an unsigned Store package.' }
        $reader = [IO.StreamReader]::new($msix.GetEntry('AppxBlockMap.xml').Open())
        try { $map = ([xml]$reader.ReadToEnd()).BlockMap } finally { $reader.Dispose() }
        if ($map.HashMethod -cne 'http://www.w3.org/2001/04/xmlenc#sha256') { throw 'Expected SHA-256 blocks.' }

        $layoutFiles = Get-ChildItem -LiteralPath $Layout -File -Recurse -Force
        $expected = foreach ($item in $layoutFiles) {
            $relative = [IO.Path]::GetRelativePath($Layout, $item.FullName)
            if ((Get-FileHash -LiteralPath $item.FullName).Hash -ne (Get-FileHash -LiteralPath "$Unpacked/$relative").Hash) {
                throw "Extraction mismatch for $relative"
            }
            $relative.Replace('\','/')
        }
        $mapped = $map.File | ForEach-Object { $_.Name.Replace('\','/') }
        $footprint = @('AppxBlockMap.xml','[Content_Types].xml')
        if ((Compare-Object $expected $mapped -CaseSensitive) -or
            (Compare-Object ($expected + $footprint) $msix.Entries.FullName -CaseSensitive)) {
            throw 'MSIX, staging and block map file lists differ.'
        }
        $blocks = 0
        foreach ($file in $map.File) {
            Assert-StoreBlocks $msix.GetEntry($file.Name.Replace('\','/')) $file
            $blocks += @($file.Block).Count
        }
        $assets = @('AppxManifest.xml') + @($icons.Keys | ForEach-Object { "Assets/$_.png" })
        if (Compare-Object $expected ($zip.Entries.FullName + $assets) -CaseSensitive) {
            throw 'Portable archive file list differs from published files.'
        }
        foreach ($entry in $zip.Entries) {
            $stream = $entry.Open()
            try {
                if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath "$Unpacked/$($entry.FullName)").Hash) {
                    throw "Portable archive mismatch for $($entry.FullName)"
                }
            } finally { $stream.Dispose() }
        }
        [ordered]@{ portableFiles = $zip.Entries.Count; mappedFiles = $mapped.Count; verifiedBlocks = $blocks }
    } finally {
        $zip.Dispose()
        $msix.Dispose()
    }
}

function Get-StoreTestCounts([string]$Directory) {
    $required = @{
        'RepoLark.Core.Tests' = 'CloneAddressTests.RejectsUnsafeAddresses'
        'RepoLark.Desktop.Tests' = 'RemoteWorkTests.UnsafeCloneAddressNeverReachesSyncOrTheSuggestedFolder'
        'RepoLark.IntegrationTests' = 'RemoteSyncTests.RejectsCredentialsBeforeStartingGitOrCreatingFiles'
    }
    $counts = [ordered]@{}
    foreach ($report in Get-ChildItem -LiteralPath $Directory -Filter *.trx) {
        $run = ([xml](Get-Content -LiteralPath $report.FullName -Raw)).TestRun
        $suite = [IO.Path]::GetFileNameWithoutExtension(@($run.TestDefinitions.UnitTest)[0].TestMethod.codeBase)
        $summary = $run.ResultSummary.Counters
        # A test skipped for this system counts in total, not in executed. The credential tests must run.
        $credential = @($run.Results.UnitTestResult | Where-Object testName -Like "$suite.$($required[$suite])*")
        if (!$required.ContainsKey($suite) -or $counts.Contains($suite) -or [int]$summary.failed -or
            ![int]$summary.passed -or $summary.passed -ne $summary.executed -or
            !$credential.Count -or ($credential | Where-Object outcome -CNE 'Passed')) {
            throw "Missing credential coverage or incomplete test results in $suite."
        }
        $counts[$suite] = [int]$summary.passed
    }
    if ($counts.Count -ne $required.Count) { throw 'Missing Release test suite.' }
    $counts
}
