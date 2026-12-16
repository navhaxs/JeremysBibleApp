<#
.SYNOPSIS
  Builds a release-signed Android APK (no AOT), prompting for the keystore passwords.

.DESCRIPTION
  Passwords are read with Read-Host -AsSecureString into process-local env vars and passed to MSBuild as
  `env:` references, so they never appear on a command line, in a file, or in the repo.
  Always does a clean rebuild (an incremental build can reuse a stale manifest/signature).
  Output: the signed APK path, its versionCode/versionName and its signer fingerprint.

.EXAMPLE
  scripts\build-android.ps1
  scripts\build-android.ps1 -VersionCode 6 -DisplayVersion 0.1b
#>
param(
    [string]$Keystore = (Join-Path $PSScriptRoot '..\release.keystore'),
    [string]$Alias = 'mybibleapp',
    [int]$VersionCode = 5,
    [string]$DisplayVersion = '0.1a',
    [string]$SdkDir = 'C:\Android\Sdk',
    [string]$Jdk = 'C:\Program Files\Microsoft\jdk-21.0.13.103-hotspot'
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..')
$Keystore = (Resolve-Path $Keystore).Path
$dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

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
