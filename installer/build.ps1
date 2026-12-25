# Publishes the app and builds its installer into artifacts/installer. Installs nothing.
param(
    [string] $Compiler = "$env:ProgramFiles\Inno Setup 7\ISCC.exe",

    # Such as 1.2.3 or 1.2.3-beta; 1.2 means 1.2.0. The one in Directory.Build.props if left out.
    [ValidatePattern('^(\d+\.\d+(\.\d+)?(-[0-9A-Za-z.-]+)?)?$')]
    [string] $Version
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$app = Join-Path $root 'artifacts\release'

if (-not (Test-Path $Compiler)) {
    throw "Inno Setup 7 was not found at $Compiler. Pass its path with -Compiler."
}

# The exact driver files that were built and tested. Their source is the harden branch of l2cap-windowsdriver.
$driver = Join-Path $PSScriptRoot 'driver\package'
foreach ($line in Get-Content "$driver\SHA256SUMS") {
    $hash, $name = $line -split '\s+', 2
    if ((Get-FileHash "$driver\$name" -Algorithm SHA256).Hash -ne $hash) { throw "$name is not the tested driver file." }
}

# Start empty, so that nothing left from an earlier build can end up in the installer.
if (Test-Path $app) {
    Remove-Item $app -Recurse -Force
}

# The Native AOT linker step finds Visual Studio through vswhere.
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
dotnet restore "$root\src\App\App.csproj" --locked-mode
if (-not $Version) {
    $Version = dotnet msbuild "$root\src\App\App.csproj" -getProperty:Version
}

# Always three numbers, in the file name and everywhere else.
$Version = $Version -replace '^(\d+\.\d+)(?=-|$)', '$1.0'

dotnet publish "$root\src\App\App.csproj" -c Release --no-restore -o $app "-p:Version=$Version"

& $Compiler "/DSourceDir=$app" "/DAppVersion=$Version" "/O$root\artifacts\installer" "$PSScriptRoot\AirpodController.iss"

Get-ChildItem "$root\artifacts\installer\AirpodController-$Version-setup.exe" | ForEach-Object {
    $hash = (Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($_.Name)" | Set-Content "$($_.FullName).sha256"
    "$($_.FullName) ($hash)"
}
