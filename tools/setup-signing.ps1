<#
.SYNOPSIS
  One-time setup: creates permanent signing keys for PhoneBridge releases and stores them as
  GitHub Actions secrets, so each new release installs as an update.

.DESCRIPTION
  Without these secrets, every automated release is signed with a temporary key, and Android
  refuses to install a release over the previous one (you would have to uninstall and pair again).

  The script writes to -OutDir (default: Documents\PhoneBridge-signing):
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
  powershell -ExecutionPolicy Bypass -File tools\setup-signing.ps1
#>
param(
    [string]$Repo = "",
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath("MyDocuments")) "PhoneBridge-signing")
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
$keytool = Find-Keytool

$androidKey = Join-Path $OutDir "phonebridge-android.p12"
$windowsPfx = Join-Path $OutDir "phonebridge-windows.pfx"
if ((Test-Path $androidKey) -or (Test-Path $windowsPfx)) {
    throw "$OutDir already has signing keys. Reuse them (add the secrets by hand) or choose another -OutDir."
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$androidPassword = New-Password
$windowsPassword = New-Password

# ---------------------------------------------------------------- Android key
Write-Host "Creating the Android signing key..."
& $keytool -genkeypair -keystore $androidKey -storetype PKCS12 -alias phonebridge -keyalg RSA -keysize 4096 `
    -validity 10000 -storepass $androidPassword -keypass $androidPassword -dname "CN=PhoneBridge" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $androidKey)) { throw "keytool failed to create the Android key." }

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

Android key:     phonebridge-android.p12   alias: phonebridge   password: $androidPassword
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
Set-RepoSecret "ANDROID_KEY_ALIAS" "phonebridge"
Set-RepoSecret "WINDOWS_PFX_BASE64" ([Convert]::ToBase64String([IO.File]::ReadAllBytes($windowsPfx)))
Set-RepoSecret "WINDOWS_PFX_PASSWORD" $windowsPassword

Write-Host ""
Write-Host "Done. The next release is signed with these keys." -ForegroundColor Green
Write-Host "Back up $OutDir now (for example to a password manager or an encrypted USB drive)."
Write-Host "Install the next release's APK once over a clean phone install (uninstall the temporary-key build first);"
Write-Host "after that, every release updates in place."
