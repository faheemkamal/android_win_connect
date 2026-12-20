<#
.SYNOPSIS
  One-time setup: stores PhoneBridge's permanent signing keys as GitHub Actions secrets, so
  releases are published and each one installs as an update.

.DESCRIPTION
  Releases are only published once the Android key is stored, because Android refuses to update
  an app signed with a different key (you would have to uninstall and pair again).

  Use -AndroidKeystore/-AndroidPassword to store a key you already have (the app on your phone was
  signed with it). Without them a new Android key is created. Files go to -OutDir (default:
  Documents\PhoneBridge-signing):
    phonebridge-android.p12   Android signing key: the app's identity, needed for every future update
    phonebridge-windows.pfx   Windows package signing certificate (subject "CN=PhoneBridge Dev")
    passwords.txt             The passwords for both
  It then stores them as repository secrets with the GitHub CLI.

  BACK UP THAT FOLDER somewhere safe and never commit it. GitHub secrets cannot be read back, and a
  lost Android key means users must uninstall and reinstall to update.

  Needs:
    - GitHub CLI, signed in: https://cli.github.com, then "gh auth login"
    - keytool from Android Studio or any JDK (for example: winget install Microsoft.OpenJDK.21)

.EXAMPLE
  cd android_win_connect
  powershell -ExecutionPolicy Bypass -File tools\setup-signing.ps1 -AndroidKeystore C:\keys\phonebridge-android.p12 -AndroidPassword "..."

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\setup-signing.ps1      # creates a brand-new Android key
#>
param(
    [string]$Repo = "",
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath("MyDocuments")) "PhoneBridge-signing"),
    [string]$AndroidKeystore = "",
    [string]$AndroidPassword = "",
    [string]$AndroidAlias = "phonebridge"
)
$ErrorActionPreference = "Stop"

function New-Password {
    $bytes = New-Object byte[] 30
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    return ([Convert]::ToBase64String($bytes) -replace '[^A-Za-z0-9]', '')
}

function Find-Keytool {
    $candidates = @()
    if ($env:JAVA_HOME) { $candidates += (Join-Path $env:JAVA_HOME "bin\keytool.exe") }
    $candidates += "$env:ProgramFiles\Android\Android Studio\jbr\bin\keytool.exe"
    $candidates += "$env:ProgramFiles\Android\Android Studio\jre\bin\keytool.exe"
    $onPath = Get-Command keytool -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += $onPath.Source }
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) { return $candidate }
    }
    throw "keytool was not found. Install Android Studio or a JDK (winget install Microsoft.OpenJDK.21) and run this again."
}

# ---------------------------------------------------------------- checks
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "GitHub CLI (gh) was not found. Install it from https://cli.github.com and run 'gh auth login'."
}
gh auth status *> $null
if ($LASTEXITCODE -ne 0) { throw "GitHub CLI is not signed in. Run 'gh auth login' first." }
if (-not $Repo) {
    $Repo = (gh repo view --json nameWithOwner -q .nameWithOwner 2>$null)
    if (-not $Repo) { throw "Run this inside your clone of the repository, or pass -Repo owner/name." }
}
$androidKey = Join-Path $OutDir "phonebridge-android.p12"
$windowsPfx = Join-Path $OutDir "phonebridge-windows.pfx"
if ($AndroidKeystore -and -not $AndroidPassword) { throw "Pass -AndroidPassword with -AndroidKeystore." }
if ((-not $AndroidKeystore -and (Test-Path $androidKey)) -or (Test-Path $windowsPfx)) {
    throw "$OutDir already has signing keys. Reuse them (-AndroidKeystore) or choose another -OutDir."
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$windowsPassword = New-Password

# ---------------------------------------------------------------- Android key
if ($AndroidKeystore) {
    if (-not (Test-Path $AndroidKeystore)) { throw "Android key file not found: $AndroidKeystore" }
    $androidKey = (Resolve-Path $AndroidKeystore).Path
    $androidPassword = $AndroidPassword
    Write-Host "Using the existing Android key $androidKey"
} else {
    $keytool = Find-Keytool
    $androidPassword = New-Password
    $AndroidAlias = "phonebridge"
    Write-Host "Creating a new Android signing key..."
    & $keytool -genkeypair -keystore $androidKey -storetype PKCS12 -alias phonebridge -keyalg RSA -keysize 4096 `
        -validity 10000 -storepass $androidPassword -keypass $androidPassword -dname "CN=PhoneBridge" 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $androidKey)) { throw "keytool failed to create the Android key." }
}

# ---------------------------------------------------------------- Windows certificate
Write-Host "Creating the Windows package signing certificate..."
$cert = New-SelfSignedCertificate -Type Custom -Subject "CN=PhoneBridge Dev" -KeyUsage DigitalSignature `
    -FriendlyName "PhoneBridge release signing" -CertStoreLocation "Cert:\CurrentUser\My" `
    -NotAfter (Get-Date).AddYears(10) `
    -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
Export-PfxCertificate -Cert $cert -FilePath $windowsPfx -Password (ConvertTo-SecureString $windowsPassword -AsPlainText -Force) | Out-Null
Remove-Item -Path "Cert:\CurrentUser\My\$($cert.Thumbprint)"

@"
PhoneBridge signing keys, created $(Get-Date -Format s) for $Repo
Keep this folder private and backed up.

Android key:     $androidKey   alias: $AndroidAlias   password: $androidPassword
Windows cert:    phonebridge-windows.pfx   password: $windowsPassword
"@ | Set-Content -Path (Join-Path $OutDir "passwords.txt") -Encoding UTF8

# ---------------------------------------------------------------- GitHub secrets
function Set-RepoSecret([string]$Name, [string]$Value) {
    gh secret set $Name --repo $Repo --body $Value
    if ($LASTEXITCODE -ne 0) { throw "Could not set the $Name secret." }
}
Write-Host "Storing the keys as GitHub Actions secrets in $Repo..."
Set-RepoSecret "ANDROID_KEYSTORE_BASE64" ([Convert]::ToBase64String([IO.File]::ReadAllBytes($androidKey)))
Set-RepoSecret "ANDROID_KEYSTORE_PASSWORD" $androidPassword
Set-RepoSecret "ANDROID_KEY_ALIAS" $AndroidAlias
Set-RepoSecret "WINDOWS_PFX_BASE64" ([Convert]::ToBase64String([IO.File]::ReadAllBytes($windowsPfx)))
Set-RepoSecret "WINDOWS_PFX_PASSWORD" $windowsPassword

Write-Host ""
Write-Host "Done. The next push to main publishes a release signed with these keys." -ForegroundColor Green
Write-Host "Back up $OutDir now (for example to a password manager or an encrypted USB drive)."
Write-Host "Releases install over any PhoneBridge signed with the same Android key, keeping pairing and settings."
