<#
.SYNOPSIS
  Render the app headless to PNGs: every theme x window size x UI state (or a subset), plus manifest.json.
  Exits non-zero if any combination fails to render. Needs no display, focus or sign-in.

.EXAMPLES
  scripts\render.ps1                                          # all: 5 themes x 2 sizes x 12 states
  scripts\render.ps1 -Themes dark-black -Sizes phone          # one theme, phone width, every state
  scripts\render.ps1 -States picker,menu -OutDir C:\temp\shots

.NOTES
  Themes: light-white, light-sepia, light-warm, dark-grey, dark-black. Sizes: desktop (1280x800), phone (390x844).
  States: reading, psalm, book-start, drop-cap, picker, menu, annotation, journals, delete-confirm, signin-progress, hover, pressed.
  Output: <OutDir>\<theme>-<size>-<state>.png (default OutDir: MyBibleApp.UiTests\bin\Debug\net10.0\screenshots\matrix).
#>
param(
    [string[]]$Themes,
    [string[]]$Sizes,
    [string[]]$States,
    [string]$OutDir,
    [switch]$NoBuild
)

$repo = Split-Path $PSScriptRoot -Parent
$env:MYBIBLEAPP_RENDER_THEMES = $Themes -join ','
$env:MYBIBLEAPP_RENDER_SIZES = $Sizes -join ','
$env:MYBIBLEAPP_RENDER_STATES = $States -join ','
if ($OutDir) {
    New-Item -ItemType Directory -Force $OutDir | Out-Null
    $env:MYBIBLEAPP_RENDER_OUT = (Resolve-Path -LiteralPath $OutDir).Path
} else {
    $env:MYBIBLEAPP_RENDER_OUT = ''
}

$dir = if ($env:MYBIBLEAPP_RENDER_OUT) { $env:MYBIBLEAPP_RENDER_OUT } else { Join-Path $repo 'MyBibleApp.UiTests\bin\Debug\net10.0\screenshots\matrix' }
$manifest = Join-Path $dir 'manifest.json'
Remove-Item -LiteralPath $manifest -ErrorAction SilentlyContinue   # never report a stale manifest from an earlier run

$ErrorActionPreference = 'Continue'
$testArgs = @('test', "$repo\MyBibleApp.UiTests\MyBibleApp.UiTests.csproj", '--nologo', '-v', 'q', '-clp:ErrorsOnly',
              '--filter', 'FullyQualifiedName~RenderMatrix_Renders', '--logger', 'console;verbosity=minimal')
if ($NoBuild) { $testArgs += '--no-build' }
$out = @(& dotnet @testArgs 2>&1 | ForEach-Object { "$_" })
$exit = $LASTEXITCODE

if (Test-Path $manifest) {
    # Windows PowerShell 5.1 emits a JSON array as ONE object from ConvertFrom-Json; the extra enumeration unrolls it.
    $entries = @((Get-Content $manifest -Raw | ConvertFrom-Json) | ForEach-Object { $_ })
    $ok = @($entries | Where-Object { $_.Ok }).Count
    Write-Host "render: $ok/$($entries.Count) ok -> $dir (manifest.json)"
    $entries | Where-Object { -not $_.Ok } | ForEach-Object { Write-Host "  FAILED $($_.Theme)/$($_.Size)/$($_.State): $($_.Error)" }
} else {
    Write-Host 'render: no manifest written (build error or nothing selected)'
    $out | Where-Object { $_ -match ': error |Error Message|selection matched nothing' } | ForEach-Object { Write-Host $_ }
}
exit $exit
