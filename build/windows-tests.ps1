# One of the Windows test jobs, after a Release build. A project's listed classes run in its first job and
# every other test runs in its second, so both filters come from one list and no test is left out.
param(
    [Parameter(Mandatory)]
    [ValidateSet('desktop-1', 'desktop-2', 'integration-1', 'integration-2')]
    [string]$Shard
)

$ErrorActionPreference = 'Stop'

# Chosen by how long they took on Windows, to keep the two jobs of a pair about as long as each other.
$desktop = 'AmendTests', 'AutomaticRefreshTests', 'EditCommitsTests', 'MergeReviewTests', 'PullReviewTests',
    'RefreshMeasurementTests', 'ResetTests', 'StashTests', 'SubmoduleTests', 'WorktreeTests' |
    ForEach-Object { "RepoLark.Desktop.Tests.$_." }
$integration = 'GitAmendTests', 'GitConflictTests', 'GitEditTests', 'GitRemoteEditTests', 'GitResetTests',
    'GitResolutionTests', 'GitStashTests', 'GitSubmoduleTests' |
    ForEach-Object { "RepoLark.IntegrationTests.$_." }

function Only([string[]]$names) { ($names | ForEach-Object { "FullyQualifiedName~$_" }) -join '|' }
function Without([string[]]$names) { ($names | ForEach-Object { "FullyQualifiedName!~$_" }) -join '&' }

$target, $filter = switch ($Shard) {
    'desktop-1' { 'tests/RepoLark.Desktop.Tests', (Only $desktop) }
    'desktop-2' { 'tests/RepoLark.Desktop.Tests', (Without $desktop) }
    'integration-1' { 'tests/RepoLark.IntegrationTests', (Only $integration) }
    # The rest of the solution, which takes in Core and any project added later.
    'integration-2' { 'RepoLark.sln', (Without (@('RepoLark.Desktop.Tests.') + $integration)) }
}

# The runner is thrown away afterwards, so save the time that Git spends on it.
if ($env:GITHUB_ACTIONS) {
    # Git need not wait for the disk. RepoLark clears GIT_* variables for the Git it starts, which leaves only the
    # settings of the user. The fixtures use GIT_TEST_FSYNC.
    git config --global core.fsync none
    # The repositories of the tests go on the work drive, which is faster than the system drive.
    $env:TEMP = $env:TMP = $env:RUNNER_TEMP
    # The git.exe on PATH is a launcher that starts the real one as a second process. One job keeps the launcher, as that
    # is what RepoLark finds for most users.
    if ($Shard -ne 'integration-2') {
        $real = [IO.Path]::GetFullPath((Join-Path (git --exec-path) '../../bin'))
        if (!(Test-Path (Join-Path $real 'git.exe'))) { throw "No git.exe in $real" }
        $env:PATH = "$real;$env:PATH"
    }
}

$root = Split-Path $PSScriptRoot
$results = Join-Path $root "artifacts/test-results/$Shard/$([guid]::NewGuid())"
dotnet test (Join-Path $root $target) -c Release --no-build --filter $filter `
    --logger 'console;verbosity=normal' --logger 'trx;LogFilePrefix=tests' --results-directory $results
$code = $LASTEXITCODE
if (Test-Path $results) { & "$PSScriptRoot/test-timings.ps1" -Folder $results }
if ($code) { throw 'Tests failed' }
