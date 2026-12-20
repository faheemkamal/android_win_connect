<#
.SYNOPSIS
  Installs (or updates) the PhoneBridge Android app on your phone from this PC over ADB.

.DESCRIPTION
  Google Play Protect blocks apps that read SMS or notifications when they are installed from a
  browser, chat app or file manager. Installing over ADB, Android's developer connection, is not
  blocked. This script downloads Google's ADB tools if needed, waits for your phone and installs the
  newest PhoneBridge APK. Pairing and settings are kept when updating.

  On the phone, once:
    1. Settings > About phone > tap "Build number" 7 times (turns on Developer options).
    2. Settings > System > Developer options > turn on "USB debugging".
  Connect the phone with a USB data cable, run this script and tap "Allow" on the phone.

  Without a cable (Android 11+): Developer options > Wireless debugging > turn on >
  "Pair device with pairing code". Then run the script with the address and code shown:
    .\install-android.ps1 -Pair 192.168.1.20:37123 -Code 123456
  and enter the "IP address & Port" from the Wireless debugging screen when asked.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\install-android.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\install-android.ps1 -Apk C:\Users\me\Downloads\PhoneBridge-0.1.2.apk
#>
param(
    # APK to install. Default: the newest PhoneBridge*.apk next to this script or in Downloads,
    # otherwise the APK of the latest GitHub release.
    [string]$Apk = "",
    # Wireless debugging: "IP address & Port" from "Pair device with pairing code".
    [string]$Pair = "",
    # Wireless debugging: the 6-digit pairing code.
    [string]$Code = "",
    # Wireless debugging: "IP address & Port" from the main Wireless debugging screen.
    [string]$Connect = "",
    [string]$Repo = "faheemkamal/android_win_connect",
    [switch]$NoPause
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"   # Invoke-WebRequest is very slow with the progress bar
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$script:adb = $null

# Runs adb and returns its combined output as text. Windows PowerShell 5.1 turns native stderr into
# errors under "Stop", so relax that around the call.
function Invoke-Adb {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $lines = & $script:adb @args 2>&1 | ForEach-Object { "$_" }
        return ($lines -join "`n")
    } finally {
        $ErrorActionPreference = $previous
    }
}

function Find-Adb {
    $local = Join-Path $env:LOCALAPPDATA "PhoneBridge\platform-tools\adb.exe"
    if (Test-Path $local) { return $local }
    $onPath = Get-Command adb -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    Write-Host "Downloading Google's Android platform-tools (ADB, about 8 MB)..."
    $zip = Join-Path $env:TEMP "platform-tools-latest-windows.zip"
    Invoke-WebRequest "https://dl.google.com/android/repository/platform-tools-latest-windows.zip" -OutFile $zip -UseBasicParsing
    Expand-Archive -Path $zip -DestinationPath (Join-Path $env:LOCALAPPDATA "PhoneBridge") -Force
    Remove-Item $zip -Force
    if (-not (Test-Path $local)) { throw "ADB was not found after the download." }
    return $local
}

function Find-Apk {
    $folders = @($PSScriptRoot, (Join-Path $env:USERPROFILE "Downloads")) | Where-Object { $_ -and (Test-Path $_) }
    $found = @(Get-ChildItem -Path $folders -Filter "PhoneBridge*.apk" -File -ErrorAction SilentlyContinue | Sort-Object `
        @{ Expression = { if ($_.Name -match '(\d+\.\d+\.\d+)') { [version]$Matches[1] } else { [version]"0.0.0" } }; Descending = $true },
        @{ Expression = { $_.LastWriteTime }; Descending = $true })
    if ($found.Count -gt 0) { return $found[0].FullName }

    Write-Host "No PhoneBridge APK found next to this script or in Downloads; using the latest GitHub release."
    $release = Invoke-RestMethod "https://api.github.com/repos/$Repo/releases/latest" -Headers @{ "User-Agent" = "PhoneBridge-installer" }
    $asset = $release.assets | Where-Object { $_.name -like "*.apk" } | Select-Object -First 1
    if (-not $asset) { throw "The latest release has no APK. Download one and pass it with -Apk." }
    $target = Join-Path $env:TEMP $asset.name
    Invoke-WebRequest $asset.browser_download_url -OutFile $target -UseBasicParsing
    return $target
}

function Wait-ForPhone {
    Write-Host "Looking for your phone. If the phone asks 'Allow USB debugging?', tap Allow."
    $deadline = (Get-Date).AddSeconds(120)
    $hinted = $false
    while ((Get-Date) -lt $deadline) {
        $lines = (Invoke-Adb devices) -split "`n" | Select-Object -Skip 1 | Where-Object { $_ -match '\S' }
        $ready = @($lines | Where-Object { $_ -match '\tdevice$' })
        if ($ready.Count -gt 0) { return ($ready[0] -split '\t')[0] }
        if (-not $hinted -and ($lines -match 'unauthorized')) {
            Write-Host "Waiting for you to tap Allow on the phone..." -ForegroundColor Yellow
            $hinted = $true
        }
        Start-Sleep -Seconds 2
    }
    throw ("No phone found. Check that: the cable is a data cable (not charge-only); USB debugging is on; " +
        "you tapped Allow on the phone. Or use wireless debugging (see the top of this script).")
}

try {
    $script:adb = Find-Adb
    $Apk = if ($Apk) { $Apk } else { Find-Apk }
    if (-not (Test-Path $Apk)) { throw "APK not found: $Apk" }
    Write-Host "APK: $Apk"

    if ($Pair) {
        if (-not $Code) { throw "Pass -Code (the 6-digit code shown on the phone) together with -Pair." }
        $out = Invoke-Adb pair $Pair $Code
        Write-Host $out
        if ($out -notmatch 'Successfully paired') { throw "Pairing failed. Check the address and code on the phone's 'Pair device with pairing code' screen." }
        if (-not $Connect) { $Connect = Read-Host "Enter the 'IP address & Port' shown on the phone's Wireless debugging screen" }
    }
    if ($Connect) { Write-Host (Invoke-Adb connect $Connect) }

    $serial = Wait-ForPhone
    Write-Host "Installing on $serial (this takes a few seconds)..."
    $result = Invoke-Adb -s $serial install -r $Apk
    Write-Host $result

    if ($result -match '(?m)^Success') {
        Write-Host ""
        Write-Host "PhoneBridge is installed. Open it on the phone to pair and finish the setup list." -ForegroundColor Green
    } elseif ($result -match 'INSTALL_FAILED_UPDATE_INCOMPATIBLE') {
        throw ("A PhoneBridge signed with a different key is already on the phone. Remove it with:`n" +
            "  `"$($script:adb)`" -s $serial uninstall dev.phonebridge.android`nthen run this script again.")
    } elseif ($result -match 'INSTALL_FAILED_VERIFICATION_FAILURE|INSTALL_FAILED_ABORTED|blocked') {
        throw ("The phone refused the install. In Developer options, turn off 'Verify apps over USB', then run again. " +
            "If the phone showed a Play Protect dialog, choose 'Install anyway'.")
    } elseif ($result -match 'INSTALL_FAILED_USER_RESTRICTED') {
        throw "The phone blocks installs over USB. On Xiaomi/Redmi/POCO phones turn on 'Install via USB' in Developer options, then run again."
    } elseif ($result -match 'INSTALL_FAILED_VERSION_DOWNGRADE') {
        throw "A newer PhoneBridge is already installed on the phone."
    } else {
        throw "The install did not succeed (see the message above)."
    }
} catch {
    Write-Host ""
    Write-Host $_.Exception.Message -ForegroundColor Red
    $failed = $true
} finally {
    if (-not $NoPause) { Read-Host "Press Enter to close" | Out-Null }
}
if ($failed) { exit 1 }
