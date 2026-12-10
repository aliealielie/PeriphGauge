#requires -Version 7.6
param(
    [string] $AssemblyPath = (Join-Path $PSScriptRoot '../bin/Release/net10.0-windows10.0.19041.0/PeriphGauge.dll')
)

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).ProviderPath)
$reader = $assembly.GetType('WirelessBattery.BatteryReader', $true)
$static = [Reflection.BindingFlags]'NonPublic, Static'
$physical = $reader.GetMethod('HasPhysicalUsbPath', $static)
foreach ($path in 'PCIROOT(0)#PCI(0201)#USBROOT(0)#USB(14)', 'ACPI(_SB_)#ACPI(XHC)#USBROOT(0)#USB(3)#USB(2)') {
    if (!$physical.Invoke($null, @($path))) { throw "Physical USB controller rejected: $path" }
}
foreach ($path in '', 'ROOT(0)#VIGEMBUS(0)', 'ROOT(0)#USBROOT(0)#USB(1)', 'PCIROOT(0)#PCI(0201)') {
    if ($physical.Invoke($null, @($path))) { throw "Non-USB or virtual route accepted: $path" }
}

$kind = $reader.GetMethod('DeviceKind', $static)
foreach ($name in 'Flydigi VADER3', 'VADER 3', '飞智黑武士3', '黑武士 3 Pro') {
    if ($kind.Invoke($null, @($name, '')) -ne 'controller') { throw "Unrecognized controller: $name" }
}
if ($kind.Invoke($null, @('Flydigi', '')) -ne 'other') { throw 'A brand alone identified a controller.' }
if ($kind.Invoke($null, @('VADER 30', '')) -ne 'other') { throw 'A partial model name identified a controller.' }
foreach ($model in @(
    @{ Name = 'MCHOSE A5'; Kind = 'mouse'; Category = 'Input.Mouse' }
    @{ Name = 'MCHOSE K99'; Kind = 'keyboard'; Category = 'Input.Keyboard' }
    @{ Name = 'Flydigi VADER3'; Kind = 'controller'; Category = 'Input.Gaming' }
)) {
    foreach ($category in '', $model.Category) {
        if ($kind.Invoke($null, @($model.Name, $category)) -ne $model.Kind) {
            throw "Device kind changed for $($model.Name) with category '$category'."
        }
    }
}
if ($kind.Invoke($null, @('MCHOSE A5', 'Input.Keyboard')) -ne 'keyboard') { throw 'Model overrode device category.' }

# Fields captured from the wireless DInput device-info reply on firmware 6.7.5.1.
$parser = $assembly.GetType('WirelessBattery.FlydigiReceiver', $true).GetMethod('ParseLevel', $static)
$frame = [byte[]]::new(32)
$frame[0] = 4; $frame[3] = 80; $frame[9] = 0x51; $frame[10] = 0x67; $frame[15] = 0xEC
foreach ($code in 1..5) {
    $frame[11] = $code
    if ($parser.Invoke($null, (, $frame)) -ne $code) { throw "Lost battery level $code." }
}
foreach ($raw in 0x10, 0x13, 0x15) {
    $frame[11] = $raw
    if ($parser.Invoke($null, (, $frame)) -ne 6) { throw 'Charging flag was mistaken for a level.' }
}
foreach ($raw in 0, 6, 7, 0x16, 0x62, 0x72, 0xFF) {
    $frame[11] = $raw
    if ($null -ne $parser.Invoke($null, (, $frame))) { throw "Unsupported battery byte $raw was accepted." }
}
$frame[11] = 3
foreach ($offset in 0, 3, 9, 10, 13, 15) {
    $frame[$offset] = $frame[$offset] -bxor 1
    if ($null -ne $parser.Invoke($null, (, $frame))) { throw "Wrong device or report accepted at offset $offset." }
    $frame[$offset] = $frame[$offset] -bxor 1
}
if ($null -ne $parser.Invoke($null, (, [byte[]]$frame[0..14]))) { throw 'Truncated report was accepted.' }

$skipStation3 = $reader.GetMethod('ShouldSkipStation3', $static)
if ($skipStation3.Invoke($null, @($null)) -or $skipStation3.Invoke($null, @('空间站 4 后台未启动'))) {
    throw 'Station 3 fallback was skipped when Station 4 was unavailable.'
}
foreach ($activeReason in '空间站 4 通道忙', '空间站 4 暂无电量') {
    if (!$skipStation3.Invoke($null, @($activeReason))) {
        throw "Station 3 fallback was not skipped for active Station 4 reason: $activeReason"
    }
}

'Gamepad topology, dual-mode identification and Flydigi DInput battery checks passed.'
