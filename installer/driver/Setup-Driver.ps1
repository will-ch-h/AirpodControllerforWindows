#Requires -Version 5.1
<#
Used by setup, with administrator rights, from the app's own folder in Program Files.

  Setup-Driver.ps1 -Install    signs the driver next to this script for this PC, and installs it.
  Setup-Driver.ps1 -Remove     removes the driver and certificate that -Install added, and nothing else.

Microsoft has not signed the driver, so Windows must be in Test Mode and trust a certificate made on this PC. Its
key exists only in memory while signing, so nothing else can ever be signed with it. Never changes Test Mode, Secure
Boot or Memory Integrity.

Exit codes: 0 done or nothing to do, 3010 done but a restart is needed, 2 not in Test Mode, 1 failed.
#>
param(
    [Parameter(Mandatory, ParameterSetName = 'Install')] [switch] $Install,
    [Parameter(Mandatory, ParameterSetName = 'Remove')] [switch] $Remove
)

# Runs as administrator, so load no modules from folders that other programs can write to.
$env:PSModulePath = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\Modules'

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$package = Join-Path $PSScriptRoot 'package'
$signed = Join-Path $PSScriptRoot 'signed'
$notes = Join-Path $PSScriptRoot 'installed.json'
$pnputil = Join-Path $env:SystemRoot 'System32\pnputil.exe'
$subject = 'CN=L2CAP Bridge (this PC)'
$versionLine = '^\s*DriverVer\s*=\s*[\d/]+\s*,\s*([\d.]+)'

function Get-InfVersion([string] $Path) {
    $found = Select-String -LiteralPath $Path -Pattern $versionLine | Select-Object -First 1
    if ($found) { $found.Matches[0].Groups[1].Value }
}

# Windows renames every driver it stores to oemNN.inf, so ours is found by what is in the file.
function Get-StoredDriver([string] $Version) {
    Get-ChildItem (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' | Where-Object {
        $_.Name -match '^oem\d+\.inf$' -and
        (Select-String -LiteralPath $_.FullName -Pattern '^\s*CatalogFile\s*=\s*L2capBridge\.cat\s*$' -Quiet) -and
        (Get-InfVersion $_.FullName) -eq $Version
    }
}

function Remove-Certificate([string] $Thumbprint) {
    if ($Thumbprint -notmatch '^[0-9A-F]{40}$') { return }
    foreach ($store in 'Root', 'TrustedPublisher') {
        $path = "Cert:\LocalMachine\$store\$Thumbprint"
        if ((Test-Path -LiteralPath $path) -and (Get-Item -LiteralPath $path).Subject -eq $subject) {
            Remove-Item -LiteralPath $path
        }
    }
}

# Returns whether a restart is needed. Keeps the certificate if the driver could not be removed.
function Remove-Installed($Installed) {
    $restart = $false
    foreach ($driver in @(Get-StoredDriver $Installed.Version)) {
        & $pnputil /delete-driver $driver.Name /uninstall | Out-Null
        if ($LASTEXITCODE -eq 3010) { $restart = $true }
        elseif ($LASTEXITCODE -ne 0) { throw "Windows could not remove $($driver.Name) (code $LASTEXITCODE)." }
    }
    Remove-Certificate $Installed.Thumbprint
    $restart
}

function New-SigningCertificate {
    $rsa = [Security.Cryptography.RSA]::Create(3072)
    $request = New-Object Security.Cryptography.X509Certificates.CertificateRequest $subject, $rsa,
        ([Security.Cryptography.HashAlgorithmName]::SHA256), ([Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $codeSigning = New-Object Security.Cryptography.OidCollection
    [void] $codeSigning.Add((New-Object Security.Cryptography.Oid '1.3.6.1.5.5.7.3.3'))
    $request.CertificateExtensions.Add(
        (New-Object Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension $codeSigning, $true))
    $request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509KeyUsageExtension `
        ([Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature), $true))

    # Cannot be used to vouch for other certificates.
    $request.CertificateExtensions.Add(
        (New-Object Security.Cryptography.X509Certificates.X509BasicConstraintsExtension $false, $false, 0, $true))
    $request.CreateSelfSigned([DateTimeOffset]::Now.AddDays(-1), [DateTimeOffset]::Now.AddYears(10))
}

function Install-Package {
    $startOptions = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control').SystemStartOptions
    if ($startOptions -notmatch 'TESTSIGNING') { return 2 }

    $version = Get-InfVersion (Join-Path $package 'L2capBridge.inf')
    if (-not $version) { throw 'The driver package is damaged.' }
    if (@(Get-StoredDriver $version).Count) { return 0 }

    $previous = $null
    if (Test-Path -LiteralPath $notes) { $previous = Get-Content -LiteralPath $notes -Raw | ConvertFrom-Json }

    if (Test-Path -LiteralPath $signed) { Remove-Item -LiteralPath $signed -Recurse -Force }
    New-Item -ItemType Directory -Path $signed | Out-Null
    foreach ($name in 'L2capBridge.sys', 'L2capBridge.inf', 'L2capBridge.cat') {
        Copy-Item -LiteralPath (Join-Path $package $name) -Destination $signed
    }

    $certificate = New-SigningCertificate
    $new = [pscustomobject]@{ Version = $version; Thumbprint = $certificate.Thumbprint }
    try {
        # Trust it first: the signature is only reported as valid if Windows trusts the certificate.
        $public = Join-Path $signed 'L2capBridge.cer'
        [IO.File]::WriteAllBytes($public, $certificate.Export('Cert'))
        foreach ($store in 'Root', 'TrustedPublisher') {
            Import-Certificate -FilePath $public -CertStoreLocation "Cert:\LocalMachine\$store" | Out-Null
        }

        $result = Set-AuthenticodeSignature (Join-Path $signed 'L2capBridge.cat') -Certificate $certificate -HashAlgorithm SHA256
        if ($result.Status -ne 'Valid') { throw "Signing failed: $($result.StatusMessage)" }

        & $pnputil /add-driver (Join-Path $signed 'L2capBridge.inf') /install | Out-Null
        $code = $LASTEXITCODE

        # 259: stored, but no paired AirPods need it yet. Windows uses it once some are paired.
        if ($code -notin 0, 259, 3010 -or -not @(Get-StoredDriver $version).Count) {
            throw "Windows did not install the driver (code $code)."
        }
        $new | ConvertTo-Json | Set-Content -LiteralPath $notes -Encoding UTF8
    }
    catch {
        [void] (Remove-Installed $new)
        throw
    }
    finally {
        $certificate.Dispose()
        Remove-Item -LiteralPath $signed -Recurse -Force -ErrorAction SilentlyContinue
    }

    # An older version that setup installed. One that somebody installed by hand is left alone.
    $restart = $code -eq 3010
    if ($previous) { $restart = (Remove-Installed $previous) -or $restart }
    if ($restart) { 3010 } else { 0 }
}

try {
    if ($Install) { exit (Install-Package) }

    $restart = $false
    if (Test-Path -LiteralPath $notes) {
        $restart = Remove-Installed (Get-Content -LiteralPath $notes -Raw | ConvertFrom-Json)
        Remove-Item -LiteralPath $notes
    }
    exit $(if ($restart) { 3010 } else { 0 })
}
catch {
    "$(Get-Date -Format s) $_" | Add-Content -LiteralPath (Join-Path $PSScriptRoot 'error.txt')
    exit 1
}
