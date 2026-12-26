# Usage:
#   .\run-smoke.ps1
#   .\run-smoke.ps1 -Framework net11.0 -Configuration Release
#   .\run-smoke.ps1 -UseLocalProjects
#
# From .cmd:
#   run-smoke.cmd
#   run-smoke.cmd -Framework net11.0 -UseLocalProjects

[CmdletBinding()]
param(
    [string]$Framework = "net10.0",
    [string]$Configuration = "Release",
    [switch]$UseLocalProjects
)

$ErrorActionPreference = "Stop"

$project = Join-Path $PSScriptRoot "SmokeTests.csproj"
$buildArgs = @("build", $project, "-c", $Configuration, "-f", $Framework)
if ($UseLocalProjects)
{
    $buildArgs += "-p:PhotinoX_UseLocalProjects=true"
}

Write-Host "Building $project ($Configuration, $Framework)..."
& dotnet @buildArgs
$buildExit = $LASTEXITCODE
if ($buildExit -ne 0)
{
    Write-Host ("[FAIL] build: exit={0}" -f $buildExit)
    Write-Host "Smoke result: FAIL"
    exit $buildExit
}

$scenarios = @(
    @{ Name = "basic"; Args = @("--scenario=basic") },
    @{ Name = "async-dispose"; Args = @("--scenario=async-dispose", "--dispose=async") },
    @{ Name = "failing-component"; Args = @("--scenario=failing-component") }
)

$failed = $false
foreach ($scenario in $scenarios)
{
    Write-Host ""
    Write-Host ("=== Scenario: {0} ===" -f $scenario.Name)

    $runArgs = @("run", "--no-build", "-c", $Configuration, "-f", $Framework, "--project", $project, "--") + $scenario.Args
    $output = & dotnet @runArgs 2>&1 | ForEach-Object { $_.ToString() }
    $exitCode = $LASTEXITCODE

    $output | ForEach-Object { Write-Host $_ }

    $passCount = @($output | Where-Object { $_ -match '\] PASS ' }).Count
    $failCount = @($output | Where-Object { $_ -match '\] FAIL ' }).Count
    $unexpectedCount = @($output | Where-Object { $_ -cmatch '\] (UNHANDLED:|UNOBSERVED TASK:|TIMEOUT )' }).Count

    $ok = ($exitCode -eq 0) -and ($failCount -eq 0) -and ($passCount -gt 0) -and ($unexpectedCount -eq 0)
    if (-not $ok)
    {
        $failed = $true
    }

    $status = if ($ok) { "PASS" } else { "FAIL" }
    Write-Host ("[{0}] scenario {1}: exit={2}, PASS={3}, FAIL={4}, unexpected={5}" -f $status, $scenario.Name, $exitCode, $passCount, $failCount, $unexpectedCount)
}

if ($failed)
{
    Write-Host "Smoke result: FAIL"
    exit 1
}

Write-Host "Smoke result: PASS"
exit 0
