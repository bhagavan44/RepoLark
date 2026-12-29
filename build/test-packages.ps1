# Installs, upgrades, breaks, repairs and removes the package that publish.ps1 built, with a real workspace and
# repository beside it. Run the Release build first. On Windows it uses the account it runs in, so it refuses one that has
# RepoLark already. On Linux dpkg works in a temporary root, and Xvfb or a desktop is needed.
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64')][string]$Runtime
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Push-Location $root
. "$PSScriptRoot/Packages.ps1"

$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$old = '0.0.1'
$prior = "prior-$Runtime"
$publish = "artifacts/publish/RepoLark-$version-$Runtime"
$priorPublish = "artifacts/publish/$prior"
$temp = [IO.Directory]::CreateTempSubdirectory('RepoLark-packages-').FullName
$repository = "$temp/repository"
$tests = "tests/RepoLark.IntegrationTests/bin/Release/net10.0/RepoLark.IntegrationTests"
$running = $null

function Assert([bool]$Condition, [string]$Problem) {
    if (!$Condition) { throw $Problem }
}

# Each file with its hash, whatever its attributes. The names in Except are left out.
function Get-Bytes([string]$Folder, [string[]]$Except = @()) {
    $full = (Resolve-Path $Folder).Path
    Get-ChildItem $full -File -Recurse -Force | ForEach-Object {
        $name = [IO.Path]::GetRelativePath($full, $_.FullName).Replace('\', '/')
        if ($name -notin $Except) { "$name $((Get-FileHash -LiteralPath $_.FullName).Hash)" }
    } | Sort-Object
}

function Assert-Same($Before, $After, [string]$What) {
    $changes = @(Compare-Object @($Before) @($After) -CaseSensitive)
    if ($changes) { throw "$What changed: $(($changes | Select-Object -First 5).InputObject -join ', ')" }
}

function Invoke-Git {
    git -C $repository -c user.name=Fixture -c user.email=test@example.invalid -c commit.gpgSign=false -c core.autocrlf=false @args
    if ($LASTEXITCODE) { throw "git $($args[0]) failed." }
}

function New-Repository {
    New-Item $repository -ItemType Directory | Out-Null
    Invoke-Git init -q -b main --template=
    Set-Content "$repository/a.txt" 'one' -NoNewline
    Invoke-Git add a.txt
    Invoke-Git commit -q -m 'First'
    Invoke-Git tag v1
    Invoke-Git branch topic
    Set-Content "$repository/a.txt" 'staged' -NoNewline
    Invoke-Git add a.txt
    Set-Content "$repository/a.txt" 'not staged' -NoNewline
    Set-Content "$repository/new.txt" 'untracked' -NoNewline
}

function Get-Refs { Invoke-Git --no-optional-locks for-each-ref '--format=%(refname) %(objectname)'; Invoke-Git rev-parse HEAD }

function Invoke-PackageData([string]$Action) {
    & $tests --package-data $Action $data $repository
    if ($LASTEXITCODE) { throw "The workspace failed: $Action." }
}

# The app has to stay up, and on Windows show a window that answers. $running is what the cleanup stops.
function Start-RepoLark([string]$Path, [string]$Executable) {
    if ($IsWindows) {
        Start-Process $Path
        for ($i = 0; $i -lt 60 -and !$script:running; $i++) {
            Start-Sleep -Milliseconds 500
            $script:running = Get-Process RepoLark.Desktop -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -eq $Executable -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        }
        Assert ($null -ne $running) "No window from $Path."
    } else {
        $script:running = Start-Process $Path -PassThru
    }
    if ($running.WaitForExit(8000)) { throw "RepoLark exited early ($($running.ExitCode))." }
    if ($IsWindows) { Assert $running.Responding 'RepoLark stopped responding.' }
}

function Stop-RepoLark {
    if ($IsWindows) { $running.CloseMainWindow() | Out-Null } else { kill -TERM $running.Id }
    Assert $running.WaitForExit(15000) 'RepoLark did not close.'
    $script:running = $null
}

function Assert-Program([string]$Folder, [string]$Expected, [string]$Source, [string[]]$Except = @()) {
    Assert-Same (Get-Bytes $Source) (Get-Bytes $Folder $Except) "Installed files of $Expected"
    $actual = (Get-Item "$Folder/RepoLark.Desktop.dll").VersionInfo.FileVersion
    Assert ($actual -ceq "$Expected.0") "Expected version $Expected and found $actual."
}

function Test-Windows {
    $app = "$env:LOCALAPPDATA\Programs\RepoLark"
    $exe = "$app\RepoLark.Desktop.exe"
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{D6C1E3B4-7E0B-4C55-9A54-2F6B0C8E5A17}_is1'
    $shortcuts = "$([Environment]::GetFolderPath('Programs'))\RepoLark.lnk", "$([Environment]::GetFolderPath('Desktop'))\RepoLark.lnk"
    $own = 'program-files.txt', 'unins000.exe', 'unins000.dat'
    $setup = "$root\artifacts\RepoLark-$version-$Runtime-setup.exe"
    foreach ($path in @($app, $data, $key) + $shortcuts) {
        if (Test-Path $path) { throw "This account has RepoLark already: $path" }
    }
    $compiler = Find-InnoSetup
    Assert ([bool]$compiler) 'Inno Setup is not installed.'
    New-WindowsInstaller $compiler $priorPublish $old $prior $Runtime
    $priorSetup = "$root\artifacts\$prior-setup.exe"

    function Invoke-Installer([string]$Program, [string[]]$More = @()) {
        $log = "$temp\setup.log"
        $process = Start-Process $Program (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$log`"") + $More) -Wait -PassThru
        if ($process.ExitCode) { Get-Content $log -Tail 15 -ErrorAction SilentlyContinue | Out-Host }
        $process.ExitCode
    }
    function Assert-Installed([string]$Expected, [string]$Source) {
        Assert-Program $app $Expected $Source $own
        Assert ((Get-ItemProperty $key).DisplayVersion -ceq $Expected) 'Wrong version in Installed apps.'
        $shell = New-Object -ComObject WScript.Shell
        foreach ($shortcut in $shortcuts) {
            Assert ((Test-Path $shortcut) -and $shell.CreateShortcut($shortcut).TargetPath -eq $exe) "Wrong shortcut: $shortcut"
        }
    }

    try {
        Assert ((Invoke-Installer $priorSetup '/TASKS=desktopicon') -eq 0) 'Installation failed.'
        Assert-Installed $old $priorPublish
        'Clean installation: files, version and shortcuts are right.'

        Start-RepoLark $shortcuts[1] $exe
        $before = Get-Bytes $app
        Assert ((Invoke-Installer $setup) -eq 7) 'Setup did not refuse while RepoLark was open.'
        Assert ((Invoke-Installer "$app\unins000.exe") -ne 0) 'Removal did not refuse while RepoLark was open.'
        Assert (!$running.HasExited) 'RepoLark was closed.'
        Assert-Same $before (Get-Bytes $app) 'Program of the open RepoLark'
        Stop-RepoLark
        'Started from the desktop shortcut. Setup and removal refuse while it is open.'

        # What that start saved gives way to what 1.4.0 would have.
        Remove-Item $data -Recurse -Force
        Invoke-PackageData write
        $saved = Get-Bytes $data

        # A file that cannot be replaced stops Setup part way. Then worse, as after a power cut.
        $held = [IO.File]::Open("$app\WindowsBase.dll", 'Open', 'Read', 'Read')
        try { Assert ((Invoke-Installer $setup) -ne 0) 'Setup did not stop.' } finally { $held.Dispose() }
        Assert ((Get-ItemProperty $key).DisplayVersion -ceq $old) 'A stopped upgrade says that it is done.'
        Assert ((Get-Item "$app\RepoLark.Core.dll").VersionInfo.FileVersion -ceq "$version.0") 'Setup stopped before it replaced anything.'
        Set-Content "$app\RepoLark.Core.dll" ''
        Remove-Item "$app\coreclr.dll"

        Assert ((Invoke-Installer $setup) -eq 0) 'The repair failed.'
        Assert-Installed $version $publish
        Assert-Same $saved (Get-Bytes $data) 'Data folder'
        'Interrupted upgrade: running Setup again repaired it and left no old files.'

        Start-RepoLark $shortcuts[0] $exe
        Stop-RepoLark
        Invoke-PackageData check
        'Started from the Start menu. Settings and the commit draft are there.'

        Assert ((Invoke-Installer $priorSetup) -eq 7) 'Setup did not refuse to install an older version.'
        Assert-Installed $version $publish

        $saved = Get-Bytes $data
        Assert ((Invoke-Installer "$app\unins000.exe") -eq 0) 'Removal failed.'
        # The uninstaller deletes itself last, from a copy that can outlive it.
        for ($i = 0; $i -lt 60 -and (Test-Path $app); $i++) { Start-Sleep -Milliseconds 500 }
        foreach ($path in @($app, $key) + $shortcuts) { Assert (!(Test-Path $path)) "Left behind: $path" }
        Assert-Same $saved (Get-Bytes $data) 'Data folder'
        'Removal: no program files, shortcuts or entry are left, and the data folder is unchanged.'
    } finally {
        Stop-Leftover
        if (Test-Path "$app\unins000.exe") { Invoke-Installer "$app\unins000.exe" | Out-Null }
        if (Test-Path $data) { Remove-Item $data -Recurse -Force }
        Remove-Item $priorSetup -ErrorAction SilentlyContinue
    }
}

function Test-Debian {
    $system = "$temp/system"
    $app = "$system/usr/lib/repolark"
    New-Item "$system/var/lib/dpkg/info", "$system/var/lib/dpkg/updates" -ItemType Directory | Out-Null
    New-Item "$system/var/lib/dpkg/status" -ItemType File | Out-Null
    New-DebianPackage $priorPublish $old $prior $Runtime
    $priorDeb = "$root/artifacts/$prior.deb"
    $deb = "$root/artifacts/RepoLark-$version-$Runtime.deb"
    # The root has no other packages, so this cannot say whether the dependencies are right.
    $dpkg = "--root=$system", "--log=$temp/dpkg.log", '--force-not-root', '--force-bad-path', '--force-depends'

    function Assert-Installed([string]$Expected, [string]$Source) {
        Assert-Program $app $Expected $Source
        $status = dpkg-query "--admindir=$system/var/lib/dpkg" -W '-f=${Status} ${Version}' repolark
        Assert ($status -ceq "install ok installed $Expected") "Wrong status: $status"
        $entry = Get-Content "$system/usr/share/applications/repolark.desktop"
        Assert ($entry -ccontains 'Exec=repolark' -and (Test-Path "$system/usr/bin/repolark") -and
            (Test-Path "$system/usr/share/icons/hicolor/256x256/apps/repolark.png")) 'Wrong desktop entry.'
    }

    $previous = $env:XDG_DATA_HOME
    $env:XDG_DATA_HOME = "$system/home"
    try {
        dpkg @dpkg -i $priorDeb | Out-Host
        Assert ($LASTEXITCODE -eq 0) 'Installation failed.'
        Assert-Installed $old $priorPublish
        Start-RepoLark "$system/usr/bin/repolark"
        Stop-RepoLark
        'Clean installation: files, version and desktop entry are right, and it starts.'

        Remove-Item $data -Recurse -Force
        Invoke-PackageData write
        $saved = Get-Bytes $data

        # Larger files than this end dpkg at once, with others unpacked already.
        bash -c 'ulimit -c 0 -f 4096; exec dpkg "$@"' dpkg @dpkg -i $deb 2>&1 | Out-Host
        Assert ($LASTEXITCODE -ne 0) 'dpkg did not stop.'
        $status = dpkg-query "--admindir=$system/var/lib/dpkg" -W '-f=${Status}' repolark
        Assert ($status -cne 'install ok installed') 'A stopped upgrade says that it is done.'
        dpkg @dpkg -i $deb | Out-Host
        Assert ($LASTEXITCODE -eq 0) 'The repair failed.'
        Assert-Installed $version $publish
        Assert-Same $saved (Get-Bytes $data) 'Data folder'
        'Interrupted upgrade: installing again repaired it and left no old files.'

        Start-RepoLark "$system/usr/bin/repolark"
        Stop-RepoLark
        Invoke-PackageData check
        'Started after the upgrade. Settings and the commit draft are there.'

        $saved = Get-Bytes $data
        dpkg @dpkg -r repolark | Out-Host
        Assert ($LASTEXITCODE -eq 0) 'Removal failed.'
        Assert (!(Test-Path "$system/usr")) 'Program files are left behind.'
        Assert-Same $saved (Get-Bytes $data) 'Data folder'
        'Removal: no program files are left, and the data folder is unchanged.'
    } finally {
        Stop-Leftover
        $env:XDG_DATA_HOME = $previous
        Remove-Item $priorDeb -ErrorAction SilentlyContinue
    }
}

# Only after a failure, and only what this script started.
function Stop-Leftover {
    if ($running -and !$running.HasExited) {
        $running.Kill($true)
        $running.WaitForExit(5000) | Out-Null
    }
}

try {
    $system = $IsWindows ? 'win' : 'linux'
    if ($Runtime -ne "$system-$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)") { throw "Test $Runtime on the system it is for." }
    $data = $IsWindows ? "$env:LOCALAPPDATA\RepoLark" : "$temp/system/home/RepoLark"

    # An earlier version, with files that this one no longer has.
    New-Stage $prior | Out-Null
    dotnet publish src/RepoLark.Desktop -c Release -r $Runtime --self-contained -o $priorPublish "-p:Version=$old" | Out-Host
    if ($LASTEXITCODE) { throw 'Publish failed.' }
    New-Item "$priorPublish/removed" -ItemType Directory | Out-Null
    foreach ($name in 'RemovedDependency.dll', 'removed/notice.txt') { Set-Content "$priorPublish/$name" 'From an earlier version' }

    New-Repository
    $bytes = Get-Bytes $repository
    $refs = Get-Refs
    if ($IsWindows) { Test-Windows } else { Test-Debian }
    Assert-Same $bytes (Get-Bytes $repository) 'Repository'
    Assert-Same $refs (Get-Refs) 'Refs'
    'The repository, its refs, index and uncommitted files are byte for byte the same.'
} finally {
    Remove-Item $temp -Recurse -Force
    Pop-Location
}
