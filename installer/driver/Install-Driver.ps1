#Requires -Version 5.1
<#
Installs the new AirPods driver (L2capBridge) next to the current one. Undo-Driver.ps1 reverses it.

  Install-Driver.ps1 -CheckOnly    looks, reports, and changes nothing. Needs no administrator rights.
  Install-Driver.ps1               installs. Needs administrator rights.

What it changes, in this order:
  1. Creates "C:\Program Files\AirpodController Driver", where only administrators can change files. It gets a
     copy of the current driver, the new driver, and notes for the undo script.
  2. Creates a signing key on this PC that cannot be exported.
  3. Trusts the matching certificate for the whole PC, because Microsoft has not signed this driver.
  4. Signs the new driver, then deletes the key. Nothing else can be signed with it afterwards.
  5. Installs the new driver. If that fails, it runs Undo-Driver.ps1.

The current driver stays in Windows' driver store, so going back needs no download.
It never changes Secure Boot, Test Mode or Memory Integrity, and never restarts the PC.
#>
param(
    [string] $Package = (Join-Path $PSScriptRoot '..\..\artifacts\driver-new\BthEchoSampleCli'),
    [switch] $CheckOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

# Exactly the files that GitHub built from commit f2bb21d, in run 51678162281.
$expected = @{
    'L2capBridge.sys' = '5bfde4bcf9693280288e72e33bd5b345230f4f646eff4233aa22444b6fb19eb5'
    'L2capBridge.inf' = 'e39cd61ef90aac1cdbf4bc213b3d685dcf2174ffa9bc37c6abb83f1995799fcd'
    'L2capBridge.cat' = '851ed11d9e4edafcb0c52b772d7f93b70fc85a68edb1b0205cac6ee349a4387d'
}
$folder = Join-Path $env:ProgramFiles 'AirpodController Driver'
$notes = Join-Path $folder 'undo.json'
$pnputil = Join-Path $env:SystemRoot 'System32\pnputil.exe'
$service = 'L2capBridge'
$subject = 'CN=L2CAP Bridge (this PC)'

function Get-PodDevice {
    Get-PnpDevice -Class Bluetooth -PresentOnly |
        Where-Object InstanceId -like 'BTHENUM\{74ec2172-0bad-4d01-8f77-997b2be0722a}*'
}

function Get-DeviceValue($Device, [string] $Key) {
    ($Device | Get-PnpDeviceProperty -KeyName $Key).Data
}

function Assert-Files([string] $Path) {
    foreach ($name in $expected.Keys) {
        $file = Join-Path $Path $name
        if (-not (Test-Path -LiteralPath $file)) { throw "Missing: $file" }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $expected[$name]) {
            throw "$name is not the file that was checked. Nothing was installed."
        }
    }
}

function Save-Notes {
    $undo | ConvertTo-Json | Set-Content -LiteralPath $notes -Encoding UTF8
}

# --- Look first --------------------------------------------------------------
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin -and -not $CheckOnly) { throw 'Run this as administrator.' }

Assert-Files $Package
Write-Host 'New driver files: exactly the ones that were checked.'

$signtool = Get-Item "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
    Sort-Object FullName | Select-Object -Last 1
if (-not $signtool) { throw 'signtool.exe from the Windows SDK was not found.' }

$startOptions = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control').SystemStartOptions
if ($startOptions -notmatch 'TESTSIGNING') { throw 'Windows is not in Test Mode, so it would not start this driver.' }
Write-Host 'Test Mode: already on.'

if (Test-Path -LiteralPath $notes) { throw 'An earlier install left its notes. Run Undo-Driver.ps1 first.' }

$running = @(Get-Process -Name AirpodController, librepods-windows -ErrorAction SilentlyContinue)
if ($running.Count -and -not $CheckOnly) { throw 'Quit AirPods Controller and LibrePods from the tray first.' }

$devices = @(Get-PodDevice)
if ($devices.Count -ne 1) { throw "Connect one pair of AirPods first. Found: $($devices.Count)." }

$oldInf = Get-DeviceValue $devices[0] 'DEVPKEY_Device_DriverInfPath'
$oldService = Get-DeviceValue $devices[0] 'DEVPKEY_Device_Service'
if ($oldInf -notmatch '^oem\d+\.inf$' -or $oldService -ne 'BthEchoSampleCli') {
    throw "The AirPods use an unexpected driver ($oldInf, $oldService). Nothing was changed."
}
Write-Host "Current driver: $oldInf, version $(Get-DeviceValue $devices[0] 'DEVPKEY_Device_DriverVersion')."

if ($CheckOnly) {
    if ($running.Count) { Write-Host 'Before installing: quit AirPods Controller and LibrePods from the tray.' }
    Write-Host 'Everything is ready. Nothing was changed.'
    return
}

# --- Change ------------------------------------------------------------------
$undo = @{ OldInf = $oldInf; Thumbprint = $null }
$certificate = $null
try {
    $backup = Join-Path $folder 'old'
    $new = Join-Path $folder 'new'
    foreach ($path in $backup, $new) {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
    Save-Notes

    Write-Host 'Saving the current driver...'
    & $pnputil /export-driver $oldInf $backup | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Get-ChildItem $backup -Filter *.inf)) {
        throw 'The current driver could not be saved.'
    }

    # Checked again after copying: other programs could have changed the originals in between.
    foreach ($name in $expected.Keys) {
        Copy-Item -LiteralPath (Join-Path $Package $name) -Destination (Join-Path $new $name)
    }
    Assert-Files $new

    Write-Host 'Signing the new driver...'
    $certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject `
        -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddYears(10)
    $undo.Thumbprint = $certificate.Thumbprint
    Save-Notes

    $public = Join-Path $folder 'L2capBridge.cer'
    Export-Certificate -Cert $certificate -FilePath $public | Out-Null
    foreach ($store in 'Root', 'TrustedPublisher') {
        Import-Certificate -FilePath $public -CertStoreLocation "Cert:\LocalMachine\$store" | Out-Null
    }

    $catalog = Join-Path $new 'L2capBridge.cat'
    & $signtool.FullName sign /q /fd SHA256 /s My /sha1 $certificate.Thumbprint $catalog
    if ($LASTEXITCODE -ne 0) { throw 'Signing failed.' }
    foreach ($name in 'L2capBridge.sys', 'L2capBridge.inf') {
        & $signtool.FullName verify /q /pa /c $catalog (Join-Path $new $name)
        if ($LASTEXITCODE -ne 0) { throw "The signature does not cover $name." }
    }

    # Before installing, so the key is gone whatever happens next.
    Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey
    $certificate = $null

    Write-Host 'Installing the new driver...'
    & $pnputil /add-driver (Join-Path $new 'L2capBridge.inf') /install
    $result = $LASTEXITCODE
    if ($result -notin 0, 3010) { throw "Windows did not install the driver (code $result)." }

    $working = $false
    foreach ($attempt in 1..10) {
        $device = @(Get-PodDevice)
        if ($device.Count -eq 1 -and $device[0].Status -eq 'OK' -and
            (Get-DeviceValue $device[0] 'DEVPKEY_Device_Service') -eq $service) {
            $working = $true
            break
        }
        Start-Sleep -Seconds 1
    }

    if ($result -eq 3010) {
        Write-Host 'Installed, but Windows wants a restart before it uses the new driver. Restart when it suits you.'
    }
    elseif ($working) {
        Write-Host "Done. The AirPods now use $service, version $(Get-DeviceValue $device[0] 'DEVPKEY_Device_DriverVersion')."
        Write-Host 'To go back, run Undo-Driver.ps1 as administrator.'
    }
    else {
        throw 'The driver was installed, but the AirPods are not using it.'
    }
}
catch {
    Write-Warning "$_"
    Write-Warning 'Going back to the current driver...'
    if ($certificate) {
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey -ErrorAction SilentlyContinue
    }
    & (Join-Path $PSScriptRoot 'Undo-Driver.ps1')
    exit 1
}
