<#
.SYNOPSIS
  Builds a release-signed Android APK (no AOT), prompting for the keystore passwords.

.DESCRIPTION
  Passwords are read with Read-Host -AsSecureString into process-local env vars and passed to MSBuild as
  `env:` references, so they never appear on a command line, in a file, or in the repo.
  -VersionCode 0 (the default) means: one more than the versionCode installed on the connected phone, so the APK
  can always be installed over whatever is there (a GitHub Actions build uses its run number as versionCode, which
  keeps rising, and Android refuses to install a lower code over a higher one). Without a phone connected, pass
  -VersionCode explicitly.
  -DisplayVersion defaults to the latest semver release tag (v0.2.0 gives 0.2.0).
  Always does a clean rebuild (an incremental build can reuse a stale manifest/signature).
  Output: the signed APK path, its versionCode/versionName and its signer fingerprint.

.EXAMPLE
  scripts\build-android.ps1
  scripts\build-android.ps1 -VersionCode 12 -DisplayVersion 0.2.1
#>
param(
    [string]$Keystore = (Join-Path $PSScriptRoot '..\release.keystore'),
    [string]$Alias = 'mybibleapp',
    [int]$VersionCode = 0,
    [string]$DisplayVersion = '',
    [string]$SdkDir = 'C:\Android\Sdk',
    [string]$Jdk = 'C:\Program Files\Microsoft\jdk-21.0.13.103-hotspot'
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..')
$Keystore = (Resolve-Path $Keystore).Path
if (-not $DisplayVersion) {
    $tag = git -C $repo describe --tags --abbrev=0 --match 'v[0-9]*.[0-9]*.[0-9]*' 2>$null
    $DisplayVersion = if ($tag) { $tag.Substring(1) } else { '0.0.0-dev' }
}
$dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

if ($VersionCode -le 0) {
    $adb = Join-Path $SdkDir 'platform-tools\adb.exe'
    $installed = & $adb shell dumpsys package com.CompanyName.MyBibleApp 2>$null | Select-String 'versionCode=(\d+)' | Select-Object -First 1
    if ($installed) {
        $VersionCode = [int]$installed.Matches[0].Groups[1].Value + 1
        Write-Host "Phone has versionCode $($VersionCode - 1); building as $VersionCode."
    }
    else {
        throw 'No installed app found over adb (is the phone connected?). Pass -VersionCode explicitly, higher than the installed build.'
    }
}

function ConvertTo-PlainText([securestring]$s) {
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}

$env:JAVA_HOME = $Jdk
$env:MYBIBLE_KS_PASS = ConvertTo-PlainText (Read-Host 'Keystore password' -AsSecureString)
$keyPass = Read-Host 'Key password (Enter = same as keystore password)' -AsSecureString
$env:MYBIBLE_KEY_PASS = if ($keyPass.Length -eq 0) { $env:MYBIBLE_KS_PASS } else { ConvertTo-PlainText $keyPass }

try {
    & $dotnet build (Join-Path $repo 'MyBibleApp.Android\MyBibleApp.Android.csproj') -c Release --nologo -v q -t:Rebuild `
        -p:ApplicationVersion=$VersionCode -p:ApplicationDisplayVersion=$DisplayVersion `
        -p:AotAssemblies=false -p:AndroidEnableProfiledAot=false `
        -p:AndroidSdkDirectory=$SdkDir -p:JavaSdkDirectory=$Jdk `
        -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=$Keystore -p:AndroidSigningKeyAlias=$Alias `
        -p:AndroidSigningStorePass=env:MYBIBLE_KS_PASS -p:AndroidSigningKeyPass=env:MYBIBLE_KEY_PASS
    if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE). A wrong password shows up as a keytool/apksigner error above." }
}
finally {
    Remove-Item Env:MYBIBLE_KS_PASS, Env:MYBIBLE_KEY_PASS -ErrorAction SilentlyContinue
}

$apk = Join-Path $repo 'MyBibleApp.Android\bin\Release\net10.0-android36.0\com.CompanyName.MyBibleApp-Signed.apk'
Write-Host "`nAPK: $apk"
& (Join-Path $SdkDir 'build-tools\36.0.0\aapt2.exe') dump badging $apk | Select-String 'versionCode' | Select-Object -First 1
& (Join-Path $SdkDir 'build-tools\36.0.0\apksigner.bat') verify --print-certs $apk | Select-String 'DN|SHA-256'
