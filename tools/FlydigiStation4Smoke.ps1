#requires -Version 7.6
param(
    [string] $AssemblyPath = (Join-Path $PSScriptRoot '../bin/Release/net10.0-windows10.0.19041.0/PeriphGauge.dll')
)

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).ProviderPath)
$reader = $assembly.GetType('WirelessBattery.FlydigiStation4', $true)
$static = [Reflection.BindingFlags]'NonPublic, Static'
$decode = $reader.GetMethod('ReadReplyAsync', $static)
$header = [Text.Encoding]::ASCII.GetBytes("FDG_PROTOCOL`n")

function New-Frame([byte[]] $body) {
    return ,([byte[]]($header + [BitConverter]::GetBytes([int]$body.Length) + $body))
}

function New-Device([byte[]] $fields) {
    return ,([byte[]](@(0x0a, $fields.Length) + $fields))
}

function New-Report([byte[]] $entries) {
    $body = [byte[]](@(0x08, 0x81, 0x20, 0x2a, $entries.Length) + $entries)
    return ,(New-Frame $body)
}

function Assert-Read([string] $name, [byte[]] $wire, $expected, [switch] $Malformed) {
    $stream = [IO.MemoryStream]::new($wire, $false)
    try {
        $task = $decode.Invoke($null, @($stream, [Threading.CancellationToken]::None))
        $value = $task.GetAwaiter().GetResult()
        if ($value -ne $expected) { throw "$name returned '$value', expected '$expected'." }
    }
    catch {
        $cause = $_.Exception.GetBaseException()
        if (!$Malformed -or !($cause -is [IO.IOException] -or $cause -is [IO.InvalidDataException] -or
            $cause -is [InvalidOperationException] -or $cause -is [FormatException])) { throw }
    }
    finally { $stream.Dispose() }
}

$request = New-Frame ([byte[]](0x08, 0x81, 0x20, 0x1a, 0))
if ([Convert]::ToHexString($reader.GetField('Request', $static).GetValue($null)) -ne [Convert]::ToHexString($request)) {
    throw 'Expected a single GetConnectedDevices request.'
}

# category=1, dongle=2, f3p, connected=1, VID:PID=045E:028E
$identity = [Convert]::FromHexString('100118022203663370400158DE08608E05')
$three = New-Device ($identity + @(0x48, 3))
foreach ($code in 0, 1, 2, 3, 4, 5, 6, 7, 100) {
    $expected = if ($code -in (1..6)) { $code }
    Assert-Read "battery $code" (New-Report (New-Device ($identity + @(0x48, $code)))) $expected
}
Assert-Read 'missing battery' (New-Report (New-Device $identity)) $null
Assert-Read 'two matching controllers' (New-Report ($three + $three)) $null
Assert-Read 'second matching controller has unknown battery' (New-Report ($three + (New-Device $identity))) $null
$offline = [byte[]]$identity.Clone()
$offline[10] = 0
Assert-Read 'offline neighbor' (New-Report ((New-Device $offline) + $three)) 3
foreach ($offset in 1, 3, 6, 10, 12, 15) {
    $wrong = [byte[]]$identity.Clone()
    $wrong[$offset] = $wrong[$offset] -bxor 1
    Assert-Read "wrong category, transport, model, state or USB IDs at $offset" (New-Report (New-Device ($wrong + @(0x48, 3)))) $null
}
$wire = New-Report $three
Assert-Read 'unsolicited notification' ((New-Frame ([byte[]](0x08, 0x01))) + $wire) 3
Assert-Read 'service returned error' (New-Frame ([byte[]](@(0x08, 0x81, 0x20, 0x18, 1, 0x2a, $three.Length) + $three))) $null
Assert-Read 'oversized frame' ($header + [BitConverter]::GetBytes(65537)) $null
Assert-Read 'truncated frame' $wire[0..($wire.Length - 2)] $null -Malformed
Assert-Read 'invalid message length' (New-Frame ([byte[]](8, 0x81, 0x20, 0x2a, 127))) $null -Malformed
Assert-Read 'truncated varint' (New-Frame ([byte[]](8, 0xff))) $null -Malformed
Assert-Read 'ambiguous scalar' (New-Report (New-Device ($identity + @(0x48, 2, 0x48, 3)))) $null -Malformed

# A silent peer must not block the device scan after the shared deadline.
$pipeName = 'PeriphGauge-offline-test-' + [guid]::NewGuid()
$server = [IO.Pipes.NamedPipeServerStream]::new($pipeName, 'Out', 1, 'Byte', 'Asynchronous')
$client = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, 'In', 'Asynchronous')
$deadline = [Threading.CancellationTokenSource]::new()
try {
    $accept = $server.WaitForConnectionAsync()
    $client.Connect(2000)
    $accept.GetAwaiter().GetResult()
    # The official UI holds the service's only instance. A second reader must fail promptly.
    $contender = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, 'In', 'Asynchronous')
    try {
        $contender.ConnectAsync(0).GetAwaiter().GetResult()
        throw 'Another client took over a busy single-instance pipe.'
    } catch {
        if ($_.Exception.GetBaseException() -isnot [TimeoutException]) { throw }
    } finally { $contender.Dispose() }
    $deadline.CancelAfter(100)
    $read = $decode.Invoke($null, @($client, $deadline.Token))
    try {
        $null = $read.WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult()
        throw 'An incomplete reply produced a reading.'
    } catch {
        if ($_.Exception.GetBaseException() -isnot [OperationCanceledException]) { throw }
    }
} finally {
    $deadline.Dispose()
    $client.Dispose()
    $server.Dispose()
}
'Space Station 4 battery report checks passed.'
