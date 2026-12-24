# Measures the budgets in the plan on a Release Native AOT build. Reports the median of the runs.
# Quit any running copy first. Windows open and close on screen while it runs.
#   .\tools\measure.ps1                 build, then 10 timing runs (about a minute)
#   .\tools\measure.ps1 -IdleSeconds 300 -Runs 1    idle CPU as well
param([int]$Runs = 10, [int]$IdleSeconds = 0, [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'artifacts\measure'

if (-not $NoBuild) {
    # The Native AOT linker step expects vswhere.exe on PATH.
    $env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
    dotnet publish (Join-Path $root 'src\App\App.csproj') -c Release -o $out -p:Measure=true
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
}

$values = [ordered]@{}
$file = [IO.Path]::GetTempFileName()
$env:AIRPOD_MEASURE = $file
$env:AIRPOD_IDLE_S = "$IdleSeconds"
try {
    foreach ($run in 1..$Runs) {
        Clear-Content $file
        $process = Start-Process (Join-Path $out 'AirpodController.exe') -PassThru
        $null = $process.Handle # keeps ExitCode readable after exit
        if (-not $process.WaitForExit(($IdleSeconds + 30) * 1000)) {
            $process.Kill()
            throw "Run $run did not finish."
        }
        if ($process.ExitCode -ne 0) { throw "Run $run exited with $($process.ExitCode)." }
        foreach ($line in Get-Content $file) {
            $key, $value = $line -split '=', 2
            if (-not $values.Contains($key)) { $values[$key] = @() }
            $values[$key] += [double]::Parse($value, [Globalization.CultureInfo]::InvariantCulture)
        }
    }
}
finally {
    Remove-Item $file
    Remove-Item Env:\AIRPOD_MEASURE, Env:\AIRPOD_IDLE_S
}

$(foreach ($key in $values.Keys) {
    $sorted = @($values[$key] | Sort-Object)
    $mid = [int][math]::Floor($sorted.Count / 2)
    $median = if ($sorted.Count % 2) { $sorted[$mid] } else { ($sorted[$mid - 1] + $sorted[$mid]) / 2 }
    [pscustomobject]@{ Measure = $key; Median = [math]::Round($median, 2); Min = $sorted[0]; Max = $sorted[-1]; Samples = $sorted.Count }
}) | Format-Table -AutoSize
