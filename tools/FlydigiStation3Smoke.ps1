#requires -Version 7.6
param(
    [string] $AssemblyPath = (Join-Path $PSScriptRoot '../bin/Release/net10.0-windows10.0.19041.0/PeriphGauge.dll')
)

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).ProviderPath)
$reader = $assembly.GetType('WirelessBattery.FlydigiStation3', $true)
$decode = $reader.GetMethod('TryReadReport', [Reflection.BindingFlags]'NonPublic, Static')

function New-Frame($devices, $action = 'UpdateGamepadInfo', $number = 0) {
    $message = @{ Action = $action; ActionNew = $number; ActionData = ($devices | ConvertTo-Json -Depth 4 -Compress) }
    $body = [Text.Encoding]::UTF8.GetBytes(($message | ConvertTo-Json -Compress))
    return ,([byte[]](@(0, 3, ($body.Length -shr 8), ($body.Length -band 255)) + $body))
}

function Assert-Report([string] $name, [byte[]] $frame, [bool] $recognized, $expectedPercent) {
    $parameters = [object[]]@($frame, $null)
    $accepted = $decode.Invoke($null, $parameters)
    if ($accepted -ne $recognized -or $parameters[1] -ne $expectedPercent) {
        throw "$name returned recognized=$accepted, percent='$($parameters[1])'; expected $recognized, '$expectedPercent'."
    }
}

$device = @{ GameHadleName = 'f3p'; DeviceId = 80; IsConnect = $true; ConnectType = 1; ConnectMode = 'XInput'; BatteryPercent = 62 }
foreach ($level in -1, 0, 62, 100, 101) {
    $device.BatteryPercent = $level
    $expected = if ($level -ge 0 -and $level -le 100) { $level }
    Assert-Report "level $level" (New-Frame @{ '0' = $device }) $true $expected
}
$device.BatteryPercent = 62
foreach ($field in $device.Keys) {
    $missing = $device.Clone()
    $missing.Remove($field)
    Assert-Report "missing $field" (New-Frame @{ '0' = $missing }) $true $null
}
$other = @{ GameHadleName = 'f3'; DeviceId = 28; ConnectType = 2; ConnectMode = 'Bluetooth'; IsConnect = $false }
foreach ($field in $other.Keys) {
    $mismatch = $device.Clone()
    $mismatch[$field] = $other[$field]
    Assert-Report "unsupported $field" (New-Frame @{ '0' = $mismatch }) $true $null
}
Assert-Report 'two online' (New-Frame @{ '0' = $device; '1' = $device }) $true $null
Assert-Report 'offline neighbor' (New-Frame @{ '0' = $device; '1' = $other }) $true 62
Assert-Report 'empty list' (New-Frame @{}) $true $null
Assert-Report 'unrelated action' (New-Frame @{ '0' = $device } 'Other') $false $null
Assert-Report 'unrelated action number' (New-Frame @{ '0' = $device } 'UpdateGamepadInfo' 3) $false $null
$frame = New-Frame @{ '0' = $device }
Assert-Report 'truncated frame' $frame[0..($frame.Length - 2)] $false $null
Assert-Report 'malformed JSON' ([byte[]](0, 3, 0, 1, 123)) $false $null
$device.BatteryPercent = '62'
Assert-Report 'wrong numeric type' (New-Frame @{ '0' = $device }) $false $null
'Space Station 3 report decoder checks passed.'
