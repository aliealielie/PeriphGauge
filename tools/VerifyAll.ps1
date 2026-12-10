#requires -Version 7.6
param(
    [switch] $SkipBuild,
    [switch] $IncludeExeSmoke,
    [string] $ExePath = (Join-Path $PSScriptRoot '../release/PeriphGauge-win-x64.exe')
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).ProviderPath

function Find-DotNet10Sdk {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $sdks = & $cmd.Source --list-sdks 2>$null
        if ($sdks -match '^10\.') { return $cmd.Source }
    }
    $roots = @(
        (Join-Path $env:LOCALAPPDATA 'CodexToolchains'),
        (Join-Path $env:LOCALAPPDATA 'Packages')
    )
    $hits = foreach ($r in $roots) {
        if (!(Test-Path -LiteralPath $r)) { continue }
        if ($r -like '*\Packages') {
            Get-ChildItem -LiteralPath $r -Directory -Filter 'OpenAI.Codex_*' -ErrorAction SilentlyContinue | ForEach-Object {
                $tc = Join-Path $_.FullName 'LocalCache\Local\CodexToolchains'
                if (Test-Path -LiteralPath $tc) {
                    Get-ChildItem -LiteralPath $tc -Directory -Filter 'dotnet-10.*' -ErrorAction SilentlyContinue
                }
            }
        }
        else {
            Get-ChildItem -LiteralPath $r -Directory -Filter 'dotnet-10.*' -ErrorAction SilentlyContinue
        }
    }
    foreach ($dir in ($hits | Sort-Object Name -Descending)) {
        $exe = Join-Path $dir.FullName 'dotnet.exe'
        if (Test-Path -LiteralPath $exe) {
            $sdks = & $exe --list-sdks 2>$null
            if ($sdks -match '^10\.') { return $exe }
        }
    }
    throw 'Could not locate a .NET 10 SDK (checked PATH and CodexToolchains).'
}

$totalWatch = [Diagnostics.Stopwatch]::StartNew()
if (-not $SkipBuild) {
    $dotnet = Find-DotNet10Sdk
    Write-Output "[Build] Using $dotnet"
    $env:DOTNET_ROOT = Split-Path $dotnet
    & $dotnet build (Join-Path $repoRoot 'PeriphGauge.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit code $LASTEXITCODE." }
}

$checks = @(
    @{ Name = 'BatteryHistorySmoke'; File = 'BatteryHistorySmoke.ps1'; Sta = $false },
    @{ Name = 'ReceiverBatterySmoke'; File = 'ReceiverBatterySmoke.ps1'; Sta = $false },
    @{ Name = 'BatteryReaderRecheckSmoke'; File = 'BatteryReaderRecheckSmoke.ps1'; Sta = $false },
    @{ Name = 'GamepadSmoke'; File = 'GamepadSmoke.ps1'; Sta = $false },
    @{ Name = 'FlydigiStation3Smoke'; File = 'FlydigiStation3Smoke.ps1'; Sta = $false },
    @{ Name = 'FlydigiStation4Smoke'; File = 'FlydigiStation4Smoke.ps1'; Sta = $false },
    @{ Name = 'WidgetCloseSmoke'; File = 'WidgetCloseSmoke.ps1'; Sta = $true }
)

foreach ($check in $checks) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $scriptPath = Join-Path $PSScriptRoot $check.File
    $args = @('-NoProfile')
    if ($check.Sta) { $args += '-STA' }
    $args += @('-File', $scriptPath)
    & pwsh @args
    if ($LASTEXITCODE -ne 0) { throw "$($check.Name) failed with exit code $LASTEXITCODE." }
    Write-Output ("  [OK] {0} ({1:N2}s)" -f $check.Name, $watch.Elapsed.TotalSeconds)
}

if ($IncludeExeSmoke) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Smoke.ps1') -ExePath $ExePath
    if ($LASTEXITCODE -ne 0) { throw "Smoke.ps1 failed with exit code $LASTEXITCODE." }
    Write-Output ("  [OK] Smoke ({0:N2}s)" -f $watch.Elapsed.TotalSeconds)
}

Write-Output ("All checks passed in {0:N2}s." -f $totalWatch.Elapsed.TotalSeconds)
