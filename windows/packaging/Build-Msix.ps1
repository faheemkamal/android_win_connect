<#
.SYNOPSIS
  Builds, packages and signs PhoneBridge as an MSIX.

.EXAMPLE
  ./Build-Msix.ps1                       # x64, signs with dev-cert\PhoneBridge-Dev.pfx (created if missing)
  ./Build-Msix.ps1 -Platform arm64
  ./Build-Msix.ps1 -Version 0.2.0.0 -CertPath C:\keys\phonebridge.pfx -CertPassword ...

.NOTES
  Needs the .NET 10 SDK and the Windows SDK (makeappx.exe, signtool.exe), which Visual Studio's
  "Desktop development with C++" or the standalone Windows SDK installer provide.
  Output: packaging\out\PhoneBridge-<version>-<platform>.msix plus the .cer to trust it.
#>
param(
    [ValidateSet("x64", "arm64")]
    [string]$Platform = "x64",
    [string]$Version = "0.1.0.0",
    [string]$Configuration = "Release",
    [string]$CertPath = "",
    [string]$CertPassword = ""
)
$ErrorActionPreference = "Stop"

$windowsRoot = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot "out"
$layout = Join-Path $out "layout-$Platform"
$msix = Join-Path $out "PhoneBridge-$Version-$Platform.msix"

if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item -ItemType Directory -Force -Path $layout | Out-Null

Write-Host "== Publishing ($Platform, self-contained)"
$assemblyVersion = $Version -replace '\.\d+$', ''   # 0.1.0.0 -> 0.1.0
$project = Join-Path $windowsRoot "src/PhoneBridge.App/PhoneBridge.App.csproj"
dotnet publish $project -c $Configuration -r "win-$Platform" --self-contained true "-p:Version=$assemblyVersion" -o $layout
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Write-Host "== Preparing the package layout"
Copy-Item (Join-Path $PSScriptRoot "Images") (Join-Path $layout "Images") -Recurse
$manifest = Get-Content (Join-Path $PSScriptRoot "AppxManifest.xml") -Raw
$manifest = $manifest -replace 'Version="0\.1\.0\.0"', "Version=`"$Version`""
$manifest = $manifest -replace 'ProcessorArchitecture="x64"', "ProcessorArchitecture=`"$Platform`""
Set-Content -Path (Join-Path $layout "AppxManifest.xml") -Value $manifest -Encoding UTF8

function Find-SdkTool([string]$name) {
    $roots = @("${env:ProgramFiles(x86)}\Windows Kits\10\bin", "$env:ProgramFiles\Windows Kits\10\bin")
    $found = foreach ($root in $roots) {
        if (Test-Path $root) { Get-ChildItem -Path $root -Recurse -Filter $name -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match '\\x64\\' } }
    }
    $tool = $found | Sort-Object { $_.Directory.Parent.Name } -Descending | Select-Object -First 1
    if (-not $tool) { throw "$name not found. Install the Windows SDK." }
    return $tool.FullName
}
$makeappx = Find-SdkTool "makeappx.exe"
$signtool = Find-SdkTool "signtool.exe"

Write-Host "== Packing"
if (Test-Path $msix) { Remove-Item $msix -Force }
& $makeappx pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }

Write-Host "== Signing"
if (-not $CertPath) {
    $CertPath = Join-Path $PSScriptRoot "dev-cert\PhoneBridge-Dev.pfx"
    if (-not (Test-Path $CertPath)) { & (Join-Path $PSScriptRoot "New-DevCert.ps1") }
    if (-not $CertPassword) { $CertPassword = "phonebridge-dev" }
}
& $signtool sign /fd SHA256 /f $CertPath /p $CertPassword $msix
if ($LASTEXITCODE -ne 0) { throw "signtool failed (does the certificate subject match Publisher in AppxManifest.xml?)" }

# Ship the public certificate next to the package so it can be trusted on other PCs.
$cer = Join-Path $out "PhoneBridge.cer"
$pfxCert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($CertPath, $CertPassword)
[System.IO.File]::WriteAllBytes($cer, $pfxCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
Copy-Item (Join-Path $PSScriptRoot "Install-PhoneBridge.ps1") $out -Force

Write-Host ""
Write-Host "Done: $msix"
Write-Host "Install on this PC (as administrator, in Windows PowerShell):  $out\Install-PhoneBridge.ps1"
