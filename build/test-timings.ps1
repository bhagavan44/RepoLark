# Compare two runs of the same suite with -Folder artifacts/after -Previous artifacts/before/timings.json.
# Summarize only names and timings. TRX can also contain test data and command output.
param(
    [Parameter(Mandatory)][string]$Folder,
    [string]$Previous
)

$ErrorActionPreference = 'Stop'
$projects = foreach ($file in Get-ChildItem -LiteralPath $Folder -Filter '*.trx') {
    [xml]$xml = Get-Content -LiteralPath $file.FullName -Raw
    $methods = @{}
    foreach ($test in $xml.TestRun.TestDefinitions.UnitTest) {
        if ($test) { $methods[$test.id] = $test.TestMethod }
    }
    $times = $xml.TestRun.Times
    $cases = foreach ($result in $xml.TestRun.Results.UnitTestResult) {
        if (!$result -or !$result.duration -or $result.outcome -eq 'NotExecuted') { continue }
        $method = $methods[$result.testId]
        [pscustomobject]@{
            Class = $method.className
            Method = $method.name
            Seconds = [timespan]::Parse($result.duration).TotalSeconds
        }
    }
    if ($cases) {
        [pscustomobject]@{
            Project = [IO.Path]::GetFileNameWithoutExtension(($methods.Values | Select-Object -First 1).codeBase)
            Seconds = ([datetimeoffset]$times.finish - [datetimeoffset]$times.start).TotalSeconds
            Cases = @($cases)
        }
    }
}
if (!$projects) { return }

$prior = @{}
if ($Previous) {
    foreach ($item in (Get-Content -LiteralPath $Previous -Raw | ConvertFrom-Json)) {
        $prior[$item.Project] = $item.Seconds
    }
}
Write-Host 'Elapsed time by project (projects can overlap)'
foreach ($item in $projects) {
    $change = if ($prior.ContainsKey($item.Project)) { ' ({0:+0.00;-0.00;0.00}s)' -f ($item.Seconds - $prior[$item.Project]) }
    Write-Host ('{0,9:N2}s  {1}{2}' -f $item.Seconds, $item.Project, $change)
}
Write-Host 'Cumulative seconds by class (parallel tests overlap)'
$classes = $projects.Cases | Group-Object Class | ForEach-Object {
    [pscustomobject]@{ Class = $_.Name; Seconds = ($_.Group | Measure-Object Seconds -Sum).Sum }
}
foreach ($item in ($classes | Sort-Object Seconds -Descending)) {
    Write-Host ('{0,9:N2}s  {1}' -f $item.Seconds, $item.Class)
}
Write-Host '20 slowest test cases'
foreach ($item in ($projects.Cases | Sort-Object Seconds -Descending | Select-Object -First 20)) {
    Write-Host ('{0,9:N2}s  {1}.{2}' -f $item.Seconds, $item.Class, $item.Method)
}
ConvertTo-Json -InputObject @($projects) -Depth 4 | Set-Content (Join-Path $Folder 'timings.json')
