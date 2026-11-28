<#
.SYNOPSIS
  Rebuild the latest MyBibleApp.Android code, install it on a device over adb, and launch it.

.EXAMPLE
  .\scripts\deploy-android.ps1                 # single connected device
  .\scripts\deploy-android.ps1 -Device 192.168.0.70:37995
  .\scripts\deploy-android.ps1 -Clean -Logcat  # clean rebuild, then tail app logs
#>
[CmdletBinding()]
param(
    [string]$Device,                       # adb serial; optional if exactly one device is connected
    [string]$Configuration = 'Debug',
    [switch]$Clean,                        # wipe bin/obj of the Android project first
    [switch]$NoLaunch,
    [switch]$Logcat                        # stream logcat for the app after launch (Ctrl+C to stop)
)

$ErrorActionPreference = 'Stop'
$root      = Split-Path -Parent $PSScriptRoot
$project   = Join-Path $root 'MyBibleApp.Android\MyBibleApp.Android.csproj'
$framework = 'net10.0-android36.0'
$package   = 'com.CompanyName.MyBibleApp'

if (-not (Get-Command adb -ErrorAction SilentlyContinue)) { throw 'adb not found on PATH.' }

# ── Pick device ──────────────────────────────────────────────────────────────
if ($Device -match '^\d+\.\d+\.\d+\.\d+:\d+$') { & adb connect $Device | Out-Host }

$devices = @(& adb devices | Select-Object -Skip 1 |
    Where-Object { $_ -match '\sdevice$' } | ForEach-Object { ($_ -split '\s+')[0] })

if ($Device) {
    if ($devices -notcontains $Device) { throw "Device '$Device' not connected. Connected: $($devices -join ', ')" }
} elseif ($devices.Count -eq 1) {
    $Device = $devices[0]
} elseif ($devices.Count -eq 0) {
    throw "No authorised adb device found. Check 'adb devices' (unauthorized/offline?)."
} else {
    throw "Multiple devices connected; pass -Device. Connected: $($devices -join ', ')"
}
Write-Host "Device: $Device" -ForegroundColor Cyan

# ── Build + install ─────────────────────────────────────────────────────────
# -t:Install builds and installs via adb. Debug builds use fast deployment (assemblies are
# not inside the APK), so installing the bare APK by hand would crash on launch.
if ($Clean) {
    Write-Host 'Cleaning...' -ForegroundColor Cyan
    foreach ($d in 'bin', 'obj') {
        $p = Join-Path (Split-Path $project) $d
        if (Test-Path $p) { Remove-Item $p -Recurse -Force }
    }
}

Write-Host "Building + installing ($Configuration)..." -ForegroundColor Cyan
& dotnet build $project -t:Install -c $Configuration -f $framework "-p:AdbTarget=-s $Device" -v:q -nologo
if ($LASTEXITCODE -ne 0) { throw "Build/install failed (exit $LASTEXITCODE)." }

# ── Verify + launch ─────────────────────────────────────────────────────────
$installed = & adb -s $Device shell pm list packages $package
if ($installed -notmatch [regex]::Escape($package)) { throw "$package not found on device after install." }
$updated = (& adb -s $Device shell dumpsys package $package | Select-String 'lastUpdateTime').Line.Trim()
Write-Host "Installed. $updated" -ForegroundColor Green

if (-not $NoLaunch) {
    # monkey writes progress to stderr; under $ErrorActionPreference='Stop' PowerShell turns that
    # into a terminating NativeCommandError, so relax it for these two calls.
    $ErrorActionPreference = 'Continue'
    & adb -s $Device shell am force-stop $package
    & adb -s $Device shell monkey -p $package -c android.intent.category.LAUNCHER 1 *> $null
    $ErrorActionPreference = 'Stop'
    Write-Host 'Launched.' -ForegroundColor Green
}

if ($Logcat) {
    $pid_ = (& adb -s $Device shell pidof $package).Trim()
    & adb -s $Device logcat -c
    if ($pid_) { & adb -s $Device logcat --pid=$pid_ } else { & adb -s $Device logcat }
}
