#Requires -Version 5.1
<#
Goes back to the AirPods driver that was in use before Install-Driver.ps1.

  Undo-Driver.ps1 -CheckOnly    looks, reports, and changes nothing. Needs no administrator rights.
  Undo-Driver.ps1               goes back. Needs administrator rights.

What it changes, in this order:
  1. Removes the new driver (L2capBridge). Windows then uses the old one, which was never removed.
  2. Adds the saved copy of the old driver, but only if Windows does not find the old one by itself.
  3. Removes the one certificate that the install script made this PC trust.

The saved copy of the old driver stays in "C:\Program Files\AirpodController Driver\old".
It can be run more than once, and after an install that stopped halfway.

One thing may stay behind: the access rules that the new driver set on the paired AirPods. If the old driver has
trouble opening them, remove the AirPods in Bluetooth settings and pair them again.
#>
param([switch] $CheckOnly)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$folder = Join-Path $env:ProgramFiles 'AirpodController Driver'
$notes = Join-Path $folder 'undo.json'
$backup = Join-Path $folder 'old'
$pnputil = Join-Path $env:SystemRoot 'System32\pnputil.exe'
$oldService = 'BthEchoSampleCli'
$subject = 'CN=L2CAP Bridge (this PC)'

function Get-PodService {
    Get-PnpDevice -Class Bluetooth |
        Where-Object InstanceId -like 'BTHENUM\{74ec2172-0bad-4d01-8f77-997b2be0722a}*' |
        ForEach-Object { ($_ | Get-PnpDeviceProperty -KeyName 'DEVPKEY_Device_Service').Data }
}

# Windows renames every driver it stores to oemNN.inf, so ours is found by what is in the file.
function Get-NewDriver {
    Get-ChildItem (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' | Where-Object {
        $_.Name -match '^oem\d+\.inf$' -and
        (Select-String -LiteralPath $_.FullName -Pattern '^\s*CatalogFile\s*=\s*L2capBridge\.cat\s*$' -Quiet) -and
        (Select-String -LiteralPath $_.FullName -SimpleMatch '74ec2172-0bad-4d01-8f77-997b2be0722a' -Quiet)
    }
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin -and -not $CheckOnly) { throw 'Run this as administrator.' }

$newDrivers = @(Get-NewDriver)
$thumbprint = $null
if (Test-Path -LiteralPath $notes) {
    $thumbprint = (Get-Content -LiteralPath $notes -Raw | ConvertFrom-Json).Thumbprint
}
Write-Host "New driver stored by Windows: $(if ($newDrivers.Count) { $newDrivers.Name -join ', ' } else { 'no' })"
Write-Host "Certificate to remove: $(if ($thumbprint) { $thumbprint } else { 'none noted' })"
if ($CheckOnly) {
    Write-Host 'Nothing was changed.'
    return
}

if (Get-Process -Name AirpodController, librepods-windows -ErrorAction SilentlyContinue) {
    throw 'Quit AirPods Controller and LibrePods from the tray first, then run this again.'
}

$restart = $false
foreach ($driver in $newDrivers) {
    Write-Host "Removing $($driver.Name)..."
    & $pnputil /delete-driver $driver.Name /uninstall
    if ($LASTEXITCODE -eq 3010) { $restart = $true }
    elseif ($LASTEXITCODE -ne 0) {
        throw "Windows could not remove $($driver.Name) (code $LASTEXITCODE). The certificate was kept."
    }
}

if ($newDrivers.Count) {
    & $pnputil /scan-devices | Out-Null
    Start-Sleep -Seconds 3
}

if (-not $restart -and @(Get-PodService) -notcontains $oldService) {
    $saved = @(Get-ChildItem -Path $backup -Filter *.inf -ErrorAction SilentlyContinue)
    if ($saved.Count -eq 1) {
        Write-Host 'Adding the saved copy of the old driver...'
        & $pnputil /add-driver $saved[0].FullName /install
        if ($LASTEXITCODE -eq 3010) { $restart = $true }
        Start-Sleep -Seconds 3
    }
}

# Only the exact certificate from the notes, and only if it really is the one the install script made.
if ($thumbprint -match '^[0-9A-F]{40}$') {
    foreach ($store in 'LocalMachine\Root', 'LocalMachine\TrustedPublisher', 'CurrentUser\CA', 'CurrentUser\My') {
        $path = "Cert:\$store\$thumbprint"
        if ((Test-Path -LiteralPath $path) -and (Get-Item -LiteralPath $path).Subject -eq $subject) {
            Remove-Item -LiteralPath $path
        }
    }
    Write-Host 'Certificate removed.'
}

foreach ($path in $notes, (Join-Path $folder 'new'), (Join-Path $folder 'L2capBridge.cer')) {
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
}

if ($restart) {
    Write-Host 'Done, but Windows wants a restart to finish. Restart when it suits you.'
}
elseif (@(Get-PodService) -contains $oldService) {
    Write-Host 'Done. The AirPods use the old driver again.'
}
else {
    Write-Warning "The old driver is not in use yet. Connect the AirPods. If that does not help, the saved copy is in $backup."
}
