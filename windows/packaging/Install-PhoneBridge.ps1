<#
.SYNOPSIS
  Installs (or updates) PhoneBridge from the .msix and .cer in this folder.

.DESCRIPTION
  1. Trusts the package's signing certificate (needs administrator rights, once per certificate).
  2. Installs the .msix for the current user.
  Run from an elevated Windows PowerShell:  powershell -ExecutionPolicy Bypass -File .\Install-PhoneBridge.ps1
#>
param(
    [string]$Msix = "",
    [string]$Cer = ""
)
$ErrorActionPreference = "Stop"
if ($PSVersionTable.PSEdition -eq "Core") {
    # The Appx module is only fully supported in Windows PowerShell 5.1.
    Import-Module Appx -UseWindowsPowerShell -ErrorAction SilentlyContinue
}

if (-not $Msix) { $Msix = (Get-ChildItem -Path $PSScriptRoot -Filter "PhoneBridge-*.msix" | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName }
if (-not $Cer) { $Cer = Join-Path $PSScriptRoot "PhoneBridge.cer" }
if (-not $Msix -or -not (Test-Path $Msix)) { throw "No PhoneBridge-*.msix found next to this script." }
if (-not (Test-Path $Cer)) { throw "PhoneBridge.cer not found next to this script." }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw "Run this script as administrator (needed once to trust the signing certificate)." }

Write-Host "Trusting the signing certificate..."
Import-Certificate -FilePath $Cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null

Write-Host "Installing $Msix ..."
Add-AppxPackage -Path $Msix -ForceApplicationShutdown
Write-Host "PhoneBridge is installed. Start it from the Start menu."
