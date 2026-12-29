<#
.SYNOPSIS
  Run the test projects with minimal output: one pass/fail summary line per run plus the failing tests' messages.
  Build warnings are hidden, which keeps output small for humans and AI agents.

.EXAMPLES
  scripts\test.ps1                                          # Sync, Journal, then UiTests
  scripts\test.ps1 -Project UiTests -Filter VersePicker
  scripts\test.ps1 -Project UiTests -NoBuild -Repeat 10     # flake hunting: build once, run 10 times
#>
param(
    [ValidateSet('Sync', 'Journal', 'UiTests', 'All')][string]$Project = 'All',
    [string]$Filter,
    [ValidateRange(1, 1000)][int]$Repeat = 1,
    [switch]$NoBuild,
    [switch]$IncludeRender   # also run the slow tests (Category=Render): render matrix and speed test
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$names = @{ Sync = 'MyBibleApp.Sync.Tests'; Journal = 'MyBibleApp.Journal.Tests'; UiTests = 'MyBibleApp.UiTests' }
$projects = if ($Project -eq 'All') { @($names.Sync, $names.Journal, $names.UiTests) } else { @($names[$Project]) }

function Invoke-TestRun([string]$proj, [bool]$skipBuild) {
    # Native stderr lines (xunit failure notes) must not become terminating errors under Windows PowerShell 5.1.
    $ErrorActionPreference = 'Continue'
    $testArgs = @('test', "$repo\$proj\$proj.csproj", '--nologo', '-v', 'q', '-clp:ErrorsOnly', '--logger', 'console;verbosity=minimal')
    if ($skipBuild) { $testArgs += '--no-build' }
    # The slow render matrix and timing test are excluded unless asked for (-IncludeRender, or a -Filter that names it).
    $skipRender = -not $IncludeRender -and -not ($Filter -match 'Render')
    $filterExpr = @()
    if ($Filter) { $filterExpr += "FullyQualifiedName~$Filter" }
    if ($skipRender) { $filterExpr += 'Category!=Render' }
    if ($filterExpr.Count -gt 0) { $testArgs += @('--filter', ($filterExpr -join '&')) }
    $out = @(& dotnet @testArgs 2>&1 | ForEach-Object { "$_" })
    # Windows Application Control intermittently blocks a freshly built DLL (every test fails to load it): retry once.
    if ($out -match 'Application Control policy has blocked') {
        Start-Sleep -Seconds 20
        $out = @(& dotnet @testArgs 2>&1 | ForEach-Object { "$_" })
    }
    return [pscustomobject]@{ Output = $out; Exit = $LASTEXITCODE }
}

$failed = $false
foreach ($p in $projects) {
    foreach ($i in 1..$Repeat) {
        $run = Invoke-TestRun $p ($NoBuild -or $i -gt 1)
        $out = $run.Output
        $label = if ($Repeat -gt 1) { "$p [run $i/$Repeat]" } else { $p }

        $summary = $out | Where-Object { $_ -match '^(Passed|Failed)!' }
        if ($summary) { Write-Host "$label : $summary" } else { Write-Host "$label : no test summary (no matching tests, or a build error)" }

        if ($run.Exit -ne 0) {
            $failed = $true
            # Failing tests with their message, and any compiler errors; everything else is dropped.
            for ($n = 0; $n -lt $out.Count; $n++) {
                if ($out[$n] -match '^\s+Failed ' -or $out[$n] -match ': error ') {
                    $out[$n..([Math]::Min($n + 6, $out.Count - 1))] | ForEach-Object { Write-Host $_ }
                }
            }
        }
    }
}
if ($failed) { exit 1 }
