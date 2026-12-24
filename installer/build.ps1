# Publishes the app and builds its installer into artifacts/installer. Installs nothing.
param(
    [string] $Compiler = "$env:ProgramFiles\Inno Setup 7\ISCC.exe"
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$app = Join-Path $root 'artifacts\release'

if (-not (Test-Path $Compiler)) {
    throw "Inno Setup 7 was not found at $Compiler. Pass its path with -Compiler."
}

# Start empty, so that nothing left from an earlier build can end up in the installer.
if (Test-Path $app) {
    Remove-Item $app -Recurse -Force
}

# The Native AOT linker step finds Visual Studio through vswhere.
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
dotnet restore "$root\src\App\App.csproj" --locked-mode
dotnet publish "$root\src\App\App.csproj" -c Release --no-restore -o $app

& $Compiler "/DSourceDir=$app" "/O$root\artifacts\installer" "$PSScriptRoot\AirpodController.iss"

Get-ChildItem "$root\artifacts\installer\*-setup.exe" | ForEach-Object {
    $hash = (Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($_.Name)" | Set-Content "$($_.FullName).sha256"
    "$($_.FullName) ($hash)"
}
