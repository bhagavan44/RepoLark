# The tests on macOS, after a Release build. Hosted Macs, Intel ones above all, have slow runs in
# which a test that waits on the clock gives up, so tests that fail are run once more. Windows and Linux are held
# to the first run.
param(
    # macos.yml runs the Desktop tests on a runner of their own.
    [ValidateSet('All', 'Desktop', 'NoDesktop')]
    [string]$Tests = 'All'
)

$ErrorActionPreference = 'Stop'

# The runner is thrown away afterwards, so Git need not wait for the disk. RepoLark clears GIT_* variables for the Git
# it starts, which leaves only the settings of the user. The fixtures use GIT_TEST_FSYNC.
if ($env:GITHUB_ACTIONS) { git config --global core.fsync none }

$root = Split-Path $PSScriptRoot
$results = Join-Path $root 'artifacts/test-results'
# More failures at once than this is not a slow runner.
$most = 5

# Runs the tests of a project or the solution, adding one result file for each project, and gives the exit code.
function Invoke-Tests([string]$target, [string]$folder, [string[]]$options) {
    dotnet test $target -c Release --no-build --logger 'trx;LogFilePrefix=tests' --results-directory $folder @options |
        Out-Host
    $code = $LASTEXITCODE
    if (Test-Path $folder) { & "$PSScriptRoot/test-timings.ps1" -Folder $folder | Out-Host }
    $code
}

# What one result file says: the tests that passed, those that failed, and any error that is not one test's.
function Read-Run([string]$file) {
    [xml]$xml = Get-Content $file -Raw
    $tests = @{}
    foreach ($test in $xml.TestRun.TestDefinitions.UnitTest) {
        $tests[$test.id] = [pscustomobject]@{
            Name = "$($test.TestMethod.className).$($test.TestMethod.name)"
            Project = [IO.Path]::GetFileNameWithoutExtension($test.TestMethod.codeBase)
        }
    }
    $all = @($xml.TestRun.Results.UnitTestResult | Where-Object { $_ })
    [pscustomobject]@{
        Passed = @($all | Where-Object outcome -EQ 'Passed' | ForEach-Object { $tests[$_.testId].Name })
        Failed = @($all | Where-Object outcome -NotIn 'Passed', 'NotExecuted' | ForEach-Object { $tests[$_.testId] })
        # A test host that crashed says so here, while the results list neither the test that did it nor those
        # that never ran.
        Broke = @($xml.TestRun.ResultSummary.RunInfos.RunInfo |
            Where-Object { $_.outcome -eq 'Error' -and $_.Text -notmatch '\[FAIL\]\s*$' } |
            ForEach-Object { $_.Text.Trim() })
    }
}

$projects = @(Get-ChildItem (Join-Path $root 'tests') -Recurse -Filter '*Tests.csproj' | Where-Object {
    $Tests -eq 'All' -or ($_.BaseName -eq 'RepoLark.Desktop.Tests') -eq ($Tests -eq 'Desktop')
})
if (!$projects) { throw 'No test project found.' }
Remove-Item $results -Recurse -Force -ErrorAction Ignore
$targets = $Tests -eq 'All' ? @(Join-Path $root 'RepoLark.sln') : $projects.FullName
$codes = @($targets | ForEach-Object { Invoke-Tests $_ $results })
if (!($codes -ne 0)) { return }

$files = @(Get-ChildItem $results -Filter '*.trx' -ErrorAction Ignore)
if ($files.Count -ne $projects.Count) { throw 'Tests failed, and not every project left its results.' }
$runs = @($files | ForEach-Object { Read-Run $_.FullName })
if ($runs.Broke) { throw "Tests failed, and not only single tests: $($runs.Broke -join '; ')" }
$failed = @($runs.Failed | Sort-Object Project, Name -Unique)
if (!$failed) { throw 'Tests failed without naming one.' }
if ($failed.Count -gt $most) { throw "$($failed.Count) tests failed, too many to run again." }

foreach ($group in $failed | Group-Object Project) {
    Write-Host "Running again: $($group.Group.Name -join ', ')"
    $folder = Join-Path $results "again-$($group.Name)"
    $filter = ($group.Group | ForEach-Object { "FullyQualifiedName=$($_.Name)" }) -join '|'
    if (Invoke-Tests (Join-Path $root "tests/$($group.Name)") $folder '--filter', $filter) {
        throw 'Tests failed a second time.'
    }
    # A filter that matches nothing also succeeds.
    $passed = (Read-Run (Get-ChildItem $folder -Filter '*.trx').FullName).Passed
    $missed = @($group.Group.Name | Where-Object { $_ -notin $passed })
    if ($missed) { throw "Not run a second time: $($missed -join ', ')" }
}
foreach ($test in $failed) { Write-Host "::warning title=Passed only when run again::$($test.Name)" }
