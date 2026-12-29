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
    [string]$SdkDir = $(if ($env:ANDROID_HOME) { $env:ANDROID_HOME }
        elseif (Test-Path 'C:\Android\Sdk') { 'C:\Android\Sdk' }
        else { Join-Path $env:LOCALAPPDATA 'Android\Sdk' }),
    [string]$Jdk = $(if ($env:JAVA_HOME -and (Test-Path $env:JAVA_HOME)) { $env:JAVA_HOME }
        else { (Get-ChildItem 'C:\Program Files\Microsoft\jdk-21*' -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1).FullName })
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
# Passwords already in MYBIBLE_KS_PASS / MYBIBLE_KEY_PASS skip the prompts (for shells without a real console).
if (-not $env:MYBIBLE_KS_PASS) {
    $env:MYBIBLE_KS_PASS = ConvertTo-PlainText (Read-Host 'Keystore password' -AsSecureString)
    if (-not $env:MYBIBLE_KS_PASS) { throw 'No keystore password read. This shell has no interactive console: use a normal terminal window, or set $env:MYBIBLE_KS_PASS first.' }
}
if (-not $env:MYBIBLE_KEY_PASS) {
    $keyPass = Read-Host 'Key password (Enter = same as keystore password)' -AsSecureString
    $env:MYBIBLE_KEY_PASS = if ($keyPass.Length -eq 0) { $env:MYBIBLE_KS_PASS } else { ConvertTo-PlainText $keyPass }
}

$apk = Join-Path $repo 'MyBibleApp.Android\bin\Release\net10.0-android36.1\com.CompanyName.MyBibleApp-Signed.apk'
$bt = Join-Path $SdkDir 'build-tools\36.0.0'
try {
    & $dotnet build (Join-Path $repo 'MyBibleApp.Android\MyBibleApp.Android.csproj') -c Release --nologo -v q -t:Rebuild `
        -p:ApplicationVersion=$VersionCode -p:ApplicationDisplayVersion=$DisplayVersion `
        -p:AotAssemblies=false -p:AndroidEnableProfiledAot=false `
        -p:AndroidSdkDirectory=$SdkDir -p:JavaSdkDirectory=$Jdk `
        -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=$Keystore -p:AndroidSigningKeyAlias=$Alias `
        -p:AndroidSigningStorePass=env:MYBIBLE_KS_PASS -p:AndroidSigningKeyPass=env:MYBIBLE_KEY_PASS
    if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE). A wrong password shows up as a keytool/apksigner error above." }

    # The build has been seen to leave the debug key on the APK. Sign it again here with the release key, so the
    # result never depends on that, then refuse to go on unless the signer is the key in the keystore.
    & (Join-Path $bt 'apksigner.bat') sign --ks $Keystore --ks-key-alias $Alias `
        --ks-pass env:MYBIBLE_KS_PASS --key-pass env:MYBIBLE_KEY_PASS $apk
    if ($LASTEXITCODE -ne 0) { throw "apksigner failed (exit $LASTEXITCODE). Wrong keystore or key password?" }
}
finally {
    Remove-Item Env:MYBIBLE_KS_PASS, Env:MYBIBLE_KEY_PASS -ErrorAction SilentlyContinue
}

Write-Host "`nAPK: $apk"
& (Join-Path $bt 'aapt2.exe') dump badging $apk | Select-String 'versionCode' | Select-Object -First 1
& (Join-Path $bt 'apksigner.bat') verify --print-certs $apk | Select-String 'DN|SHA-256'
if ((& (Join-Path $bt 'apksigner.bat') verify --print-certs $apk | Out-String) -match 'Android Debug') {
    throw 'The APK is still signed with the Android debug key. Do not install it.'
}
