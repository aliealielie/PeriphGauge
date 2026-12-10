#requires -Version 7.6
param(
    [string] $AssemblyPath = (Join-Path $PSScriptRoot '../bin/Release/net10.0-windows10.0.19041.0/PeriphGauge.dll')
)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
    throw 'Run this check with pwsh -NoProfile -STA -File tools/WidgetCloseSmoke.ps1.'
}
Add-Type -AssemblyName PresentationFramework, System.Windows.Forms
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class WidgetCloseSmokeNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Bounds { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out Bounds rectangle);

    [DllImport("user32.dll")]
    public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);
}
"@

$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).ProviderPath)
$type = $assembly.GetType('WirelessBattery.FloatingWindow', $true)
$dockEdgeType = $assembly.GetType('WirelessBattery.DockEdge', $true)
$members = [Reflection.BindingFlags]'Instance, NonPublic'
$previousDpi = [WidgetCloseSmokeNative]::SetThreadDpiAwarenessContext(-4) # Per-monitor V2
$app = [System.Windows.Application]::new()
$app.ShutdownMode = [System.Windows.ShutdownMode]::OnExplicitShutdown
$widget = [Activator]::CreateInstance($type)
try {
    # Keep the test window transparent after OpenAt sets its local opacity.
    $widget.IsHitTestVisible = $false
    $invisible = [System.Windows.Media.Animation.DoubleAnimation]::new(0, 0, [System.Windows.Duration]::new([TimeSpan]::Zero))
    $widget.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $invisible)
    $state = @{ HideRequests = 0; ExpansionChanges = 0; Refreshes = 0; Placements = [Collections.Generic.List[string]]::new() }
    $hide = [EventHandler]({
        param($sender, $eventArgs)
        $state.HideRequests++
        $sender.Hide()
    }.GetNewClosure())
    $type.GetEvent('HideRequested', $members).GetAddMethod($true).Invoke($widget, @($hide))
    $refresh = [EventHandler]({ $state.Refreshes++ }.GetNewClosure())
    $type.GetEvent('RefreshRequested', $members).GetAddMethod($true).Invoke($widget, @($refresh))
    $expansion = [EventHandler[bool]]({
        param($sender, $expanded)
        $state.ExpansionChanges++
    }.GetNewClosure())
    $type.GetEvent('ExpansionChangedByUser', $members).GetAddMethod($true).Invoke($widget, @($expansion))
    $placementEvent = $type.GetEvent('PlacementChangedByUser', $members)
    $placement = [Management.Automation.LanguagePrimitives]::ConvertTo(({
        param($sender, $pointAndEdge)
        $state.Placements.Add($pointAndEdge.Item2.ToString())
    }.GetNewClosure()), $placementEvent.EventHandlerType)
    $placementEvent.GetAddMethod($true).Invoke($widget, @($placement))

    function Open-TestWidget($Location, [bool] $Expanded, [string] $Edge) {
        $dockEdge = [Enum]::Parse($dockEdgeType, $Edge)
        $type.GetMethod('OpenAt', $members).Invoke($widget, [object[]]@($Location, $Expanded, $dockEdge))
    }

    Open-TestWidget $null $false 'None'
    $handle = [System.Windows.Interop.WindowInteropHelper]::new($widget).Handle
    if (!$widget.IsVisible -or $widget.Opacity -ne 0 -or $widget.IsActive) {
        throw 'Test widget must be open, transparent and inactive.'
    }

    function Send-WidgetMessage([uint32] $Message, [intptr] $Command) {
        $result = [intptr]::Zero
        # SMTO_ABORTIFHUNG
        if ([WidgetCloseSmokeNative]::SendMessageTimeout($handle, $Message, $Command, 0, 2, 3000, [ref]$result) -eq 0) {
            throw "Could not send widget message $Message."
        }
    }

    Send-WidgetMessage 0x0010 0            # WM_CLOSE
    if ($state.HideRequests -ne 0 -or !$widget.IsVisible) {
        throw 'WM_CLOSE triggered a user hide or closed the widget.'
    }

    $compact = $widget.FindName('CompactView')
    $expandedView = $widget.FindName('ExpandedView')
    $dockHandle = $widget.FindName('DockHandle')
    $dockButton = $widget.FindName('DockButton')

    function Assert-Docked([string] $Edge) {
        if (!$widget.IsVisible -or !$dockHandle.IsVisible -or $compact.IsVisible -or $expandedView.IsVisible) {
            throw "Expected only the dock handle for $Edge."
        }
        $bounds = [WidgetCloseSmokeNative+Bounds]::new()
        if (![WidgetCloseSmokeNative]::GetWindowRect($handle, [ref]$bounds)) {
            throw 'Could not read the dock handle bounds.'
        }
        $work = [System.Windows.Forms.Screen]::FromHandle($handle).WorkingArea
        if (($Edge -eq 'Left' -and $bounds.Left -ne $work.Left) -or
            ($Edge -eq 'Right' -and $bounds.Right -ne $work.Right) -or
            $bounds.Top -lt $work.Top -or $bounds.Bottom -gt $work.Bottom) {
            throw "Dock handle is outside its $Edge work-area edge."
        }
    }

    function Click-WidgetButton($Button) {
        $Button.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
    }

    $work = [System.Windows.Forms.Screen]::FromHandle($handle).WorkingArea
    foreach ($edge in 'Left', 'Right') {
        $x = if ($edge -eq 'Left') { $work.Left + $work.Width / 8 } else { $work.Right - $work.Width / 5 }
        $anchor = [System.Drawing.Point]::new([int]$x, $work.Top + 50)
        Open-TestWidget $anchor $true 'None'
        Click-WidgetButton $dockButton
        Assert-Docked $edge
        Click-WidgetButton $dockHandle
        if (!$expandedView.IsVisible -or $compact.IsVisible -or $dockHandle.IsVisible) {
            throw "Expanded view was not restored from $edge."
        }

        Open-TestWidget $anchor $false $edge
        Assert-Docked $edge
        Click-WidgetButton $dockHandle
        if (!$compact.IsVisible -or $expandedView.IsVisible -or $dockHandle.IsVisible) {
            throw "Compact view was not restored from saved $edge."
        }
    }

    if ($state.HideRequests -ne 0 -or $state.ExpansionChanges -ne 0 -or
        ($state.Placements -join ',') -ne 'Left,None,None,Right,None,None') {
        throw "Unexpected preferences changed while docking and restoring: $($state.Placements -join ',')."
    }

    $deviceType = $assembly.GetType('WirelessBattery.BatteryDevice', $true)
    function Set-TestReading($Percent, $LastKnownAt = $null) {
        $rows = [Array]::CreateInstance($deviceType, 2)
        $mouse = [Activator]::CreateInstance($deviceType, [object[]]@('mouse', '测试鼠标', 'mouse', '2.4G 接收器', 80, $null, $null))
        $row = [Activator]::CreateInstance($deviceType, [object[]]@('test', '测试键盘', 'keyboard', '蓝牙', $Percent, $null, $LastKnownAt))
        $rows.SetValue($mouse, 0)
        $rows.SetValue($row, 1)
        $type.GetMethod('SetDevices', $members).Invoke($widget, (, $rows))
    }

    function Assert-RefreshOnOpen([string] $Scenario, [int] $Expected) {
        $count = $state.Refreshes
        Open-TestWidget $null $false 'None'
        Click-WidgetButton $compact
        if ($state.Refreshes -ne $count + $Expected) { throw "$Scenario - unexpected refresh count on expand." }
        Click-WidgetButton $dockButton
        if ($state.Refreshes -ne $count + $Expected) { throw "$Scenario - docking triggered a refresh." }
        Click-WidgetButton $dockHandle
        if ($state.Refreshes -ne $count + 2 * $Expected) { throw "$Scenario - unexpected refresh count on undock." }
        Click-WidgetButton ($widget.FindName('CollapseButton'))
        if ($state.Refreshes -ne $count + 2 * $Expected) { throw "$Scenario - collapsing triggered a refresh." }
    }

    Set-TestReading 45 ([DateTimeOffset]::Now)
    Assert-RefreshOnOpen 'Historical reading' 1
    Set-TestReading $null
    Assert-RefreshOnOpen 'Unknown reading' 1
    Set-TestReading 45
    Assert-RefreshOnOpen 'Current reading' 0
    $chargingController = [Array]::CreateInstance($deviceType, 1)
    $chargingController[0] = [Activator]::CreateInstance($deviceType, [object[]]@('pad', '飞智 黑武士 3 Pro', 'controller', '2.4G 接收器', $null, $true, $null))
    $type.GetMethod('SetDevices', $members).Invoke($widget, (, $chargingController))
    Assert-RefreshOnOpen 'Charging-only controller' 0
    $type.GetMethod('SetError', $members).Invoke($widget, $null)
    Assert-RefreshOnOpen 'Scan failed' 1
    $emptyRows = [Array]::CreateInstance($deviceType, 0)
    $type.GetMethod('SetDevices', $members).Invoke($widget, (, $emptyRows))
    Assert-RefreshOnOpen 'No devices' 0

    function New-Reading($Id, $Name, $Kind, $Connection, $Percent, $LastKnownAt = $null, $IsCharging = $null) {
        [Activator]::CreateInstance($deviceType, [object[]]@($Id, $Name, $Kind, $Connection, $Percent, $IsCharging, $LastKnownAt))
    }

    $modes = [Array]::CreateInstance($deviceType, 5)
    $modes[0] = New-Reading 'k-usb' '双模键盘' 'keyboard' '2.4G 接收器' $null
    $modes[1] = New-Reading 'k-bt' '双模键盘' 'keyboard' '蓝牙' 80
    $modes[2] = New-Reading 'm-usb' '双模鼠标' 'mouse' '2.4G 接收器' 57
    $modes[3] = New-Reading 'm-bt' '双模鼠标' 'mouse' '蓝牙' $null
    $modes[4] = New-Reading 'controller' 'Flydigi VADER3' 'controller' 'USB 手柄接口' $null
    $type.GetMethod('SetDevices', $members).Invoke($widget, (, $modes))
    $compactRows = $widget.FindName('CompactItems').ItemsSource
    $allRows = $widget.FindName('DeviceItems').ItemsSource
    if ($compactRows.Count -ne 2 -or $compactRows[0].Kind -ne 'keyboard' -or $compactRows[0].Battery -ne '80%' -or
        $compactRows[1].Kind -ne 'mouse' -or $compactRows[1].Battery -ne '57%') {
        throw 'Compact view should reserve slots for the keyboard and mouse and prefer their current readings.'
    }
    if ($allRows.Count -ne 5 -or $allRows[0].ReadingNote -ne '接收器未上报电量' -or
        $allRows[4].Connection -ne '接收器 / USB' -or $allRows[4].BatteryLabel -ne '接口未上报电量') {
        throw 'Expanded view lost a connection or presented an unknown controller battery or transport incorrectly.'
    }
    $stationReason = $deviceType.GetProperty('StationUnavailableReason', $members)
    foreach ($reason in '空间站界面运行中，暂缓读取', '空间站后台服务未启动') {
        $stationReason.SetValue($modes[4], $reason)
        $type.GetMethod('SetDevices', $members).Invoke($widget, (, $modes))
        $row = $widget.FindName('DeviceItems').ItemsSource[4]
        if ($row.Battery -ne '—' -or $row.BatteryLabel -ne $reason -or $row.ReadingNote -ne $reason) {
            throw 'Missing Flydigi data must show the known service condition with an unknown battery.'
        }
    }
    $modes[4] = New-Reading 'controller' 'Flydigi VADER3' 'controller' 'USB 手柄接口' 45
    $stationReason.SetValue($modes[4], '空间站后台服务未启动')
    $type.GetMethod('SetDevices', $members).Invoke($widget, (, $modes))
    if ($widget.FindName('DeviceItems').ItemsSource[4].BatteryLabel -ne '电量 45%') {
        throw 'A current Windows reading must take priority over an unavailable vendor channel.'
    }
    $modes[4] = New-Reading 'controller' 'Flydigi VADER3' 'controller' 'USB 手柄接口' $null
    $stationPercent = $deviceType.GetProperty('StationLastPercent', $members)
    foreach ($level in 62, 0) {
        $stationPercent.SetValue($modes[4], [int]$level)
        $type.GetMethod('SetDevices', $members).Invoke($widget, (, $modes))
        $row = $widget.FindName('DeviceItems').ItemsSource[4]
        $note = if ($level -eq 0) { '空间站上报待确认' } else { '空间站上次上报' }
        if (!$row.IsHistorical -or $row.Battery -ne "$level%" -or $row.ReadingNote -ne $note -or
            $row.BatteryLabel -ne "电量 $level% · $note" -or $null -ne $modes[4].Percent) {
            throw 'Station cache must stay separate from current and low battery readings.'
        }
    }
    $mainRow = $assembly.GetType('WirelessBattery.MainWindow').GetMethod('ToRow', [Reflection.BindingFlags]'Static, NonPublic')
    $trayType = $assembly.GetType('WirelessBattery.BatteryTray')
    $tray = [Activator]::CreateInstance($trayType, $true)
    try {
        $controller = [Array]::CreateInstance($deviceType, 1)
        $controller[0] = New-Reading 'pad' '飞智 黑武士 3 Pro' 'controller' '2.4G 接收器' 60
        $deviceType.GetProperty('BatteryLevel', $members).SetValue($controller[0], 3)
        foreach ($chargingOnly in $false, $true) {
            if ($chargingOnly) {
                $controller[0] = New-Reading 'pad' '飞智 黑武士 3 Pro' 'controller' '2.4G 接收器' $null -IsCharging $true
            }
            $deviceType.GetProperty('FromStation4', $members).SetValue($controller[0], $true)
            $type.GetMethod('SetDevices', $members).Invoke($widget, (, $controller))
            $trayType.GetMethod('Update', $members).Invoke($tray, (, $controller))
            $tooltip = $trayType.GetField('notifyIcon', $members).GetValue($tray).Text
            $iconText = $trayType.GetField('displayedText', $members).GetValue($tray)
            $expected = if ($chargingOnly) { '—' } else { '3/5' }
            $label = if ($chargingOnly) { '充电中 · 空间站 4 上报' } else { '电量 3/5 格 · 空间站 4 上报' }
            $panel = $mainRow.Invoke($null, [object[]]@($controller[0]))
            foreach ($row in $panel, $widget.FindName('DeviceItems').ItemsSource[0], $widget.FindName('CompactItems').ItemsSource[0]) {
                if ($row.Battery -ne $expected -or $row.BatteryLabel -ne $label) {
                    throw "Controller reading differed between views: expected $expected and $label."
                }
            }
            if ($iconText -ne $expected -or $tooltip.Contains('%') -or !$tooltip.Contains('空间站 4 上报') -or
                ($chargingOnly -and ([regex]::Matches($tooltip, '充电中').Count -ne 1 -or $tooltip.Contains('最低'))) -or
                (!$chargingOnly -and !$tooltip.Contains('最低 3/5'))) {
                throw "Tray did not distinguish controller levels from charging: $tooltip"
            }
        }
    }
    finally {
        $tray.Dispose()
    }
    $modes[2] = New-Reading 'm-usb' '双模鼠标' 'mouse' '2.4G 接收器' 57 ([DateTimeOffset]::Now)
    $type.GetMethod('SetDevices', $members).Invoke($widget, (, $modes))
    if ($widget.FindName('CompactItems').ItemsSource[1].Connection -ne '蓝牙') {
        throw 'A cached receiver reading displaced the connected Bluetooth mouse.'
    }
    # After switching back, the next scan has a matching receiver report and no Bluetooth endpoint.
    $nextScan = [Array]::CreateInstance($deviceType, 2)
    $nextScan[0] = $modes[1]
    $nextScan[1] = New-Reading 'm-usb' '双模鼠标' 'mouse' '2.4G 接收器' 56
    $type.GetMethod('SetDevices', $members).Invoke($widget, (, $nextScan))
    $mouseRow = $widget.FindName('CompactItems').ItemsSource[1]
    if ($mouseRow.Battery -ne '56%' -or $mouseRow.Connection -ne '2.4 GHz 接收器') {
        throw 'Switching back did not replace the Bluetooth mouse with its current receiver reading.'
    }

    # A low-battery current device (<= 20%) must take priority over high-battery keyboard/mouse slots.
    $lowMix = [Array]::CreateInstance($deviceType, 3)
    $lowMix[0] = New-Reading 'k-hi' '主力键盘' 'keyboard' '2.4G 接收器' 96
    $lowMix[1] = New-Reading 'm-hi' '主力鼠标' 'mouse' '2.4G 接收器' 78
    $lowMix[2] = New-Reading 'pad-lo' '飞智 黑武士 3 Pro' 'controller' '2.4G 接收器' 20
    $deviceType.GetProperty('BatteryLevel', $members).SetValue($lowMix[2], 1)
    $type.GetMethod('SetDevices', $members).Invoke($widget, (, $lowMix))
    $lowCompact = $widget.FindName('CompactItems').ItemsSource
    if ($lowCompact.Count -ne 2 -or $lowCompact[0].Kind -ne 'controller' -or $lowCompact[0].Battery -ne '1/5' -or
        $lowCompact[1].Kind -ne 'keyboard') {
        throw 'Compact island did not prioritize a low-battery device.'
    }

    # Verify DeviceChangeMonitor debounces rapid WM_DEVICECHANGE bursts and ignores unrelated wParams.
    $monitorType = $assembly.GetType('WirelessBattery.DeviceChangeMonitor', $true)
    $monitorCtor = $monitorType.GetConstructors([Reflection.BindingFlags]'Instance, NonPublic')[0]
    $monitorState = @{ Calls = 0 }
    $monitor = $monitorCtor.Invoke(@($app.Dispatcher, [Action]({ $monitorState.Calls++ }.GetNewClosure()), [TimeSpan]::FromMilliseconds(80)))
    try {
        $monitorHwnd = [IntPtr]$monitorType.GetProperty('Handle', $members).GetValue($monitor)
        function Pump-Dispatcher([int] $ms) {
            $frame = [System.Windows.Threading.DispatcherFrame]::new()
            $dt = [System.Windows.Threading.DispatcherTimer]::new([System.Windows.Threading.DispatcherPriority]::Background, $app.Dispatcher)
            $dt.Interval = [TimeSpan]::FromMilliseconds($ms)
            $dt.Add_Tick({ $dt.Stop(); $frame.Continue = $false }.GetNewClosure())
            $dt.Start()
            [System.Windows.Threading.Dispatcher]::PushFrame($frame)
        }
        foreach ($evt in 0x0007, 0x8000, 0x8004, 0x0018) {
            $res = [intptr]::Zero
            [void][WidgetCloseSmokeNative]::SendMessageTimeout($monitorHwnd, 0x0219, [intptr]$evt, 0, 2, 1000, [ref]$res)
        }
        Pump-Dispatcher 220
        if ($monitorState.Calls -ne 1) {
            throw "DeviceChangeMonitor did not debounce WM_DEVICECHANGE burst (calls=$($monitorState.Calls))."
        }
        $res = [intptr]::Zero
        [void][WidgetCloseSmokeNative]::SendMessageTimeout($monitorHwnd, 0x0219, [intptr]0x0018, 0, 2, 1000, [ref]$res)
        Pump-Dispatcher 140
        if ($monitorState.Calls -ne 1) {
            throw "DeviceChangeMonitor fired on unrelated WM_DEVICECHANGE wParam (calls=$($monitorState.Calls))."
        }
    }
    finally {
        $monitor.Dispose()
    }

    Send-WidgetMessage 0x0112 0xF060       # WM_SYSCOMMAND / SC_CLOSE
    if ($state.HideRequests -ne 1 -or $widget.IsVisible) {
        throw 'Explicit system close did not produce exactly one user hide.'
    }

    'Widget close, edge docking and refresh-on-open smoke passed.'
}
finally {
    $type.GetProperty('AllowClose', $members).SetValue($widget, $true)
    $widget.Close()
    $app.Shutdown()
    if ($previousDpi -ne 0) { [void][WidgetCloseSmokeNative]::SetThreadDpiAwarenessContext($previousDpi) }
}
