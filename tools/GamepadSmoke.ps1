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
'Gamepad USB topology and dual-mode device identification checks passed.'
