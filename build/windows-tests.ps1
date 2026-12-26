# One of CI's Windows test jobs, after a Release build. A project's listed classes run in its first job and
# every other test runs in its second, so both filters come from one list and no test is left out.
param(
    [Parameter(Mandatory)]
    [ValidateSet('desktop-1', 'desktop-2', 'integration-1', 'integration-2')]
    [string]$Shard
)

$ErrorActionPreference = 'Stop'

# Chosen by how long they took on Windows, to keep the two jobs of a pair about as long as each other.
$desktop = 'AmendTests', 'EditCommitsTests', 'MergeReviewTests', 'PullReviewTests', 'RefreshMeasurementTests',
    'StashTests', 'SubmoduleTests' |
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

# Normal verbosity records how long each test took.
dotnet test (Join-Path (Split-Path $PSScriptRoot) $target) -c Release --no-build --filter $filter --logger 'console;verbosity=normal'
if ($LASTEXITCODE) { throw 'Tests failed' }
