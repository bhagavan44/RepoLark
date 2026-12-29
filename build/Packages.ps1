# Native packages. publish.ps1 calls these from the repository root, on the system that has the tools.

# The Windows icon already holds each smaller size as a PNG, so no image tool is needed.
function Export-IconPng([int]$Size, [string]$Path) {
    $assets = "$PSScriptRoot/../src/RepoLark.Desktop/Assets"
    if ($Size -eq 512) {
        Copy-Item "$assets/RepoLark.png" $Path
        return
    }
    $icon = [IO.File]::ReadAllBytes("$assets/RepoLark.ico")
    for ($i = 0; $i -lt [BitConverter]::ToUInt16($icon, 4); $i++) {
        $entry = 6 + 16 * $i
        # A width of zero means 256 pixels.
        $width = if ($icon[$entry]) { [int]$icon[$entry] } else { 256 }
        if ($width -ne $Size) { continue }
        $length = [BitConverter]::ToUInt32($icon, $entry + 8)
        $offset = [BitConverter]::ToUInt32($icon, $entry + 12)
        [IO.File]::WriteAllBytes($Path, [byte[]]$icon[$offset..($offset + $length - 1)])
        return
    }
    throw "RepoLark.ico has no $Size pixel image."
}

# Templates are written with LF endings whatever the checkout used.
function Write-Template([string]$Name, [hashtable]$Values, [string]$Path) {
    $text = (Get-Content "$PSScriptRoot/$Name" -Raw).Replace("`r", '')
    foreach ($key in $Values.Keys) { $text = $text.Replace("`$$key", [string]$Values[$key]) }
    [IO.File]::WriteAllText($Path, $text)
}

function New-Stage([string]$Name) {
    $path = "artifacts/publish/$Name"
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
    (New-Item $path -ItemType Directory).FullName
}

# Licences go beside the program, in the folder that the JetBrains Mono one is in already. The long notices come
# from the packages of this build. A package that THIRD-PARTY-NOTICES.md does not name stops it.
function Add-Licenses([string]$Publish, [string]$Runtime) {
    $root = "$PSScriptRoot/.."
    $folder = "$Publish/licenses"
    $assets = Get-Content "$root/src/RepoLark.Desktop/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    $target = $assets.targets["net10.0/$Runtime"]
    if (!$target) { throw "The restored packages are not those for $Runtime." }

    $notices = Get-Content "$root/THIRD-PARTY-NOTICES.md" -Raw
    $prefixes = [regex]::Matches($notices, '`([\w.]+\.)\*`') | ForEach-Object { $_.Groups[1].Value }
    $unnamed = foreach ($entry in $target.GetEnumerator()) {
        $id = $entry.Key.Split('/')[0]
        # A package whose only files are the placeholders named _._ adds nothing.
        $shipped = @('runtime', 'native' | ForEach-Object { $entry.Value[$_] } | Where-Object { $_ } |
            ForEach-Object { $_.Keys } | Where-Object { !$_.EndsWith('_._') })
        if ($entry.Value.type -eq 'package' -and $shipped -and !$notices.Contains("``$id``") -and
            !($prefixes | Where-Object { $id.StartsWith($_) })) { $id }
    }
    if ($unnamed) { throw "Add to THIRD-PARTY-NOTICES.md: $($unnamed -join ', ')" }

    function Copy-Notice([string]$Package, [string]$File, [string]$Name) {
        $path = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $Package $File } |
            Where-Object { Test-Path $_ } | Select-Object -First 1
        if (!$path) { throw "$File of $Package not found." }
        Copy-Item $path "$folder/$Name"
    }
    New-Item $folder -ItemType Directory -Force | Out-Null
    Copy-Item "$root/LICENSE" "$folder/LICENSE.txt"
    Copy-Item "$root/THIRD-PARTY-NOTICES.md", "$PSScriptRoot/licenses/*" $folder
    $skia = $target.Keys | Where-Object { $_ -like 'SkiaSharp.NativeAssets.Linux/*' }
    Copy-Notice $skia.ToLowerInvariant() 'THIRD-PARTY-NOTICES.txt' 'SkiaSharp-THIRD-PARTY-NOTICES.txt'
    $pack = $assets.project.frameworks['net10.0'].downloadDependencies |
        Where-Object name -eq "Microsoft.NETCore.App.Runtime.$Runtime"
    $dotnet = "$($pack.name.ToLowerInvariant())/$($pack.version.Trim('[', ']').Split(',')[0])"
    Copy-Notice $dotnet 'LICENSE.TXT' 'dotnet-LICENSE.txt'
    Copy-Notice $dotnet 'THIRD-PARTY-NOTICES.TXT' 'dotnet-THIRD-PARTY-NOTICES.txt'
}

# Inno Setup's compiler, from PATH or where its own installer puts it. Null when there is none.
function Find-InnoSetup {
    $command = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    foreach ($folder in ${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA/Programs") {
        if ($folder -and (Test-Path "$folder/Inno Setup 6/ISCC.exe")) { return "$folder/Inno Setup 6/ISCC.exe" }
    }
}

# Installs the same files as the ZIP. The list of them is how a later version knows which to remove.
function New-WindowsInstaller([string]$Compiler, [string]$Publish, [string]$Version, [string]$Name, [string]$Runtime) {
    $stage = New-Stage "setup-$Name"
    $source = (Resolve-Path $Publish).Path
    $list = "$stage/program-files.txt"
    $files = Get-ChildItem $source -File -Recurse -Force |
        ForEach-Object { [IO.Path]::GetRelativePath($source, $_.FullName).Replace('/', '\') } | Sort-Object
    # Setup reads the list without an encoding, so it holds plain ASCII only.
    if ($files -match '[^ -~]') { throw 'Unexpected character in a file name.' }
    [IO.File]::WriteAllLines($list, [string[]]$files)
    # The x64 one also installs on Arm, where Windows emulates it.
    $architecture = $Runtime -eq 'win-arm64' ? 'arm64' : 'x64compatible'
    & $Compiler /Qp "/DAppVersion=$Version" "/DArchitecture=$architecture" "/DPublish=$source" "/DFileList=$list" "/O$((Resolve-Path artifacts).Path)" "/F$Name-setup" "$PSScriptRoot/RepoLark.iss" | Out-Host
    if ($LASTEXITCODE) { throw 'Windows installer failed.' }
}

# An app bundle inside a compressed disk image. The signature is ad-hoc, which names no developer, unless these are set:
#   MACOS_SIGN_IDENTITY   a "Developer ID Application" certificate in the keychain
#   APPLE_API_KEY_FILE    an App Store Connect API key (.p8 file), with its ids in APPLE_API_KEY_ID and
#                         APPLE_API_ISSUER, to have Apple notarize the app
function New-DiskImage([string]$Publish, [string]$Version, [string]$Name) {
    $stage = New-Stage "dmg-$Name"
    $app = "$stage/RepoLark.app"
    New-Item "$app/Contents/MacOS", "$app/Contents/Resources" -ItemType Directory | Out-Null
    cp -R "$Publish/." "$app/Contents/MacOS"
    if ($LASTEXITCODE) { throw 'Copy failed.' }
    # codesign reads a folder beside the executable as nested code, so plain files go in Resources.
    Move-Item "$app/Contents/MacOS/licenses" "$app/Contents/Resources/licenses"

    Write-Template 'Info.plist.in' @{ VERSION = $Version } "$app/Contents/Info.plist"
    plutil -lint "$app/Contents/Info.plist" | Out-Host
    if ($LASTEXITCODE) { throw 'Invalid Info.plist.' }

    $iconset = New-Stage "$Name.iconset"
    foreach ($size in 16, 32, 128, 256, 512) {
        Export-IconPng $size "$iconset/icon_${size}x$size.png"
        if ($size -lt 512) { Export-IconPng ($size * 2) "$iconset/icon_${size}x$size@2x.png" }
    }
    iconutil -c icns $iconset -o "$app/Contents/Resources/RepoLark.icns"
    if ($LASTEXITCODE) { throw 'Icon conversion failed.' }

    if ($env:MACOS_SIGN_IDENTITY) {
        # Everything beside the executable counts as code and needs its own signature, before that of the app.
        $sign = '--force', '--timestamp', '--options', 'runtime', '--sign', $env:MACOS_SIGN_IDENTITY
        $code = (Get-ChildItem "$app/Contents/MacOS" -File -Recurse | Where-Object Name -ne 'RepoLark.Desktop').FullName
        codesign @sign @code
        if ($LASTEXITCODE) { throw 'Signing failed.' }
        codesign @sign --entitlements "$PSScriptRoot/entitlements.plist" $app
    } else {
        codesign --force --deep --sign - $app
    }
    if ($LASTEXITCODE) { throw 'Signing failed.' }
    codesign --verify --deep --strict $app
    if ($LASTEXITCODE) { throw 'Signature verification failed.' }
    if ($env:MACOS_SIGN_IDENTITY -and $env:APPLE_API_KEY_FILE) {
        $upload = "artifacts/publish/$Name-notarize.zip"
        ditto -c -k --keepParent $app $upload
        if ($LASTEXITCODE) { throw 'Archive for Apple failed.' }
        xcrun notarytool submit $upload --wait --key $env:APPLE_API_KEY_FILE --key-id $env:APPLE_API_KEY_ID --issuer $env:APPLE_API_ISSUER | Out-Host
        if ($LASTEXITCODE) { throw 'Notarization failed.' }
        xcrun stapler staple $app | Out-Host
        if ($LASTEXITCODE) { throw 'Apple did not accept the app.' }
    }

    ln -s /Applications "$stage/Applications"
    if ($LASTEXITCODE) { throw 'Link failed.' }
    hdiutil create -volname RepoLark -srcfolder $stage -ov -format UDZO "artifacts/$Name.dmg" | Out-Host
    if ($LASTEXITCODE) { throw 'Disk image failed.' }
}

# No maintainer scripts, and nothing outside /usr, so removal cannot reach a user's files.
function New-DebianPackage([string]$Publish, [string]$Version, [string]$Name, [string]$Runtime) {
    $stage = New-Stage "deb-$Name"
    $library = "$stage/usr/lib/repolark"
    New-Item $library, "$stage/usr/bin", "$stage/usr/share/applications", "$stage/usr/share/doc/repolark", "$stage/DEBIAN" -ItemType Directory | Out-Null
    cp -R "$Publish/." $library
    if ($LASTEXITCODE) { throw 'Copy failed.' }
    ln -s ../lib/repolark/RepoLark.Desktop "$stage/usr/bin/repolark"
    if ($LASTEXITCODE) { throw 'Link failed.' }
    Write-Template 'repolark.desktop' @{} "$stage/usr/share/applications/repolark.desktop"
    Write-Template 'debian-copyright' @{} "$stage/usr/share/doc/repolark/copyright"
    foreach ($size in 16, 24, 32, 48, 64, 128, 256, 512) {
        $folder = New-Item "$stage/usr/share/icons/hicolor/${size}x$size/apps" -ItemType Directory -Force
        Export-IconPng $size "$($folder.FullName)/repolark.png"
    }

    $architecture = $Runtime -eq 'linux-arm64' ? 'arm64' : 'amd64'
    $installed = ((du -sk "$stage/usr") -split '\s')[0]
    Write-Template 'debian-control.in' @{ VERSION = $Version; ARCHITECTURE = $architecture; SIZE = $installed } "$stage/DEBIAN/control"

    find $stage -type d -exec chmod 755 '{}' +
    if ($LASTEXITCODE) { throw 'Permissions failed.' }
    find $stage -type f -exec chmod 644 '{}' +
    if ($LASTEXITCODE) { throw 'Permissions failed.' }
    foreach ($program in 'RepoLark.Desktop', 'createdump') {
        if (Test-Path "$library/$program") {
            chmod 755 "$library/$program"
            if ($LASTEXITCODE) { throw 'Permissions failed.' }
        }
    }
    dpkg-deb --root-owner-group --build $stage "artifacts/$Name.deb" | Out-Host
    if ($LASTEXITCODE) { throw 'Debian package failed.' }
}
