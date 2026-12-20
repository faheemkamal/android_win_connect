<#
.SYNOPSIS
  Creates a self-signed code-signing certificate for PhoneBridge's MSIX package (once per machine).

.DESCRIPTION
  Writes dev-cert\PhoneBridge-Dev.pfx (private, for signing) and dev-cert\PhoneBridge-Dev.cer
  (public, for trusting). Run it from an elevated PowerShell to also trust the certificate on this
  PC; otherwise trust it later with Install-PhoneBridge.ps1.

  The subject must match Publisher in AppxManifest.xml ("CN=PhoneBridge Dev").
  Never commit the .pfx file (it is git-ignored).
#>
param(
    [string]$Subject = "CN=PhoneBridge Dev",
    [string]$Password = "phonebridge-dev"
)
$ErrorActionPreference = "Stop"

$dir = Join-Path $PSScriptRoot "dev-cert"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$pfx = Join-Path $dir "PhoneBridge-Dev.pfx"
$cer = Join-Path $dir "PhoneBridge-Dev.cer"

if (Test-Path $pfx) {
    Write-Host "Certificate already exists: $pfx"
} else {
    $cert = New-SelfSignedCertificate -Type Custom -Subject $Subject -KeyUsage DigitalSignature `
        -FriendlyName "PhoneBridge development signing" -CertStoreLocation "Cert:\CurrentUser\My" `
        -NotAfter (Get-Date).AddYears(5) `
        -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
    $secure = ConvertTo-SecureString -String $Password -Force -AsPlainText
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $secure | Out-Null
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    Write-Host "Created $pfx and $cer"
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($isAdmin) {
    Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    Write-Host "Trusted the certificate on this PC (LocalMachine\TrustedPeople)."
} else {
    Write-Host "Not elevated: the certificate is not trusted yet. Install-PhoneBridge.ps1 (run as administrator) does that."
}
