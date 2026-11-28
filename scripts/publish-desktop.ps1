<#
.SYNOPSIS
    Publish MyBibleApp.Desktop to a folder, equivalent to the Rider
    "Publish MyBibleApp.Desktop to folder" run configuration.

.DESCRIPTION
    Bypasses Rider's implicit solution-wide restore/build (which fails when
    Android AOT cross-compiler packs / iOS workload aren't installed) by
    invoking dotnet publish directly against the Desktop project only.

.PARAMETER Clean
    Delete the target output folder before publishing (mirrors the
    "Delete existing files" option in the Rider config).
#>
param(
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'MyBibleApp.Desktop\MyBibleApp.Desktop.csproj'
$outputDir = Join-Path $repoRoot 'MyBibleApp.Desktop\bin\Release\net10.0\publish'

if (-not (Test-Path $project)) {
    throw "Project not found: $project"
}

if ($Clean -and (Test-Path $outputDir)) {
    Remove-Item -Recurse -Force $outputDir
}

dotnet publish $project `
    --configuration Release `
    --framework net10.0 `
    --runtime win-x64 `
    --self-contained false `
    --output $outputDir `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Write-Host "Published to $outputDir" -ForegroundColor Green
