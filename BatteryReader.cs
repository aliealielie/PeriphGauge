using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace WirelessBattery;

internal sealed record BatteryDevice(string Id, string Name, string Kind, string Connection, int? Percent,
    bool? IsCharging = null, DateTimeOffset? LastKnownAt = null)
{
    internal int? BatteryLevel { get; init; }
    internal bool FromStation4 { get; init; }
    internal int? StationLastPercent { get; init; }
    internal string? StationUnavailableReason { get; init; }
    internal int? DisplayPercent => Percent is >= 0 and <= 100 ? Percent
        : StationLastPercent is >= 0 and <= 100 ? StationLastPercent : null;
    internal bool IsCurrent => Percent is >= 0 and <= 100 && LastKnownAt is null;
    internal bool IsHistorical => DisplayPercent.HasValue && !IsCurrent;
    internal bool IsChargingOnly => Kind == "controller" && IsCharging == true && Percent is null;
    internal string BatteryText => BatteryLevel is int level ? $"{level}/5"
        : DisplayPercent is int percent ? $"{percent}%" : "—";

    internal string ReadingNote
    {
        get
        {
            if (LastKnownAt is { } last)
                return $"上次 {last.ToLocalTime():HH:mm}";
            if (IsHistorical)
                return StationLastPercent == 0 ? "空间站上报待确认" : "空间站上次上报";
            if (FromStation4)
                return IsChargingOnly ? "充电中 · 空间站 4 上报" : "空间站 4 上报";
            return (IsCurrent || IsChargingOnly) && IsCharging == true ? "充电中" : string.Empty;
        }
    }
}

internal sealed class BatteryScan(List<BatteryDevice> devices, Dictionary<string, Func<Task<BatteryDevice?>>> rechecks,
    bool bluetoothScanIncomplete)
{
    internal List<BatteryDevice> Devices { get; } = devices;
    internal bool BluetoothScanIncomplete { get; } = bluetoothScanIncomplete;

    internal async Task<List<BatteryDevice>> RecheckAsync(IReadOnlySet<string> ids)
    {
        var tasks = ids.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(rechecks.ContainsKey)
            .Select(id => rechecks[id]());
        var readings = await Task.WhenAll(tasks).ConfigureAwait(false);
        return readings.OfType<BatteryDevice>().ToList();
    }
}

internal static class BatteryReader
{
    private const string AddressProperty = "System.Devices.Aep.DeviceAddress";
    private const string CategoryProperty = "System.Devices.Aep.Category";
    private const string ContainerProperty = "System.Devices.Aep.ContainerId";
    private const string ConnectedProperty = "System.Devices.Aep.IsConnected";
    private const uint DevpropByte = 0x03;
    private const uint DevpropGuid = 0x0D;

    private static readonly PropertyKey Battery = new("104ea319-6ee2-4701-bd47-8ddbf425bbe5", 2);
    private static readonly PropertyKey BusName = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);
    private static readonly PropertyKey DeviceDescription = new("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    private static readonly PropertyKey Service = new("a45c254e-df1c-4efd-8020-67d146a850e0", 6);
    private static readonly PropertyKey LocationPaths = new("a45c254e-df1c-4efd-8020-67d146a850e0", 37);
    private static readonly PropertyKey Container = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2);
    private static readonly PropertyKey Category = new("78c34fc8-104a-4aca-9ea4-524d52996e57", 90);

    internal static List<BatteryDevice> Read() => ReadAsync().GetAwaiter().GetResult();

    internal static async Task<List<BatteryDevice>> ReadAsync() =>
        (await ScanAsync().ConfigureAwait(false)).Devices;

    internal static async Task<BatteryScan> ScanAsync()
    {
        string[] instanceIds = PresentDeviceIds();
        BluetoothNode[] bluetoothNodes = instanceIds
            .Where(id => StartsWith(id, @"BTHLE\") || StartsWith(id, @"BTHENUM\")
                || StartsWith(id, @"BTHHFENUM\") || StartsWith(id, @"BTHLEDEVICE\"))
            .Select(ReadBluetoothNode)
            .OfType<BluetoothNode>()
            .ToArray();

        var bluetooth = ReadBluetoothDevicesAsync(bluetoothNodes, EnumerateBluetoothAsync(true), EnumerateBluetoothAsync(false));
        var usb = ReadUsbDevicesAsync(instanceIds);
        await Task.WhenAll(bluetooth, usb).ConfigureAwait(false);
        var (bluetoothDevices, incomplete) = await bluetooth.ConfigureAwait(false);
        var readings = bluetoothDevices.Concat(await usb.ConfigureAwait(false))
            .OrderBy(reading => reading.Device.Connection == "蓝牙" ? 0 : 1)
            .ThenBy(reading => reading.Device.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        return new BatteryScan(readings.Select(reading => reading.Device).ToList(),
            readings.ToDictionary(reading => reading.Device.Id, reading => reading.Recheck, StringComparer.OrdinalIgnoreCase),
            incomplete);
    }

    private static async Task<(DeviceReading[] Devices, bool Incomplete)> ReadBluetoothDevicesAsync(BluetoothNode[] nodes,
        Task<BluetoothEndpoint[]?> le, Task<BluetoothEndpoint[]?> classic)
    {
        var queries = await Task.WhenAll(le, classic).ConfigureAwait(false);
        bool incomplete = queries.Any(group => group is null);
        var endpoints = queries.OfType<BluetoothEndpoint[]>().SelectMany(group => group);
        var devices = await Task.WhenAll(endpoints.Select(endpoint => ReadEndpointAsync(endpoint, nodes)))
            .ConfigureAwait(false);

        var grouped = devices.OfType<DeviceReading>().GroupBy(reading => reading.Device.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var preferred = group.FirstOrDefault(reading => reading.Device.Percent.HasValue) ?? group.First();
                var alternatives = group.Where(reading => reading != preferred).ToArray();
                return alternatives.Length == 0 && !incomplete
                    ? preferred
                    : preferred with { Recheck = () => RecheckBluetoothAliasesAsync(preferred, alternatives, incomplete) };
            })
            .ToArray();
        return (grouped, incomplete);
    }

    private static async Task<BatteryDevice?> RecheckBluetoothAliasesAsync(DeviceReading preferred, DeviceReading[] alternatives,
        bool incomplete)
    {
        var available = await preferred.Recheck().ConfigureAwait(false);
        if (available?.Percent is not null)
            return available;

        foreach (var alias in alternatives)
        {
            var reading = await alias.Recheck().ConfigureAwait(false);
            if (reading?.Percent is not null)
                return reading;
            available ??= reading;
        }
        // LE and classic endpoints may share a physical ID. A failed query can hide a connected alias.
        return available ?? (incomplete ? preferred.Device with { Percent = null, IsCharging = null } : null);
    }

    private static async Task<BluetoothEndpoint[]?> EnumerateBluetoothAsync(bool isLowEnergy)
    {
        try
        {
            string selector = isLowEnergy
                ? BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)
                : BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var devices = await DeviceInformation.FindAllAsync(selector,
                [AddressProperty, CategoryProperty, ContainerProperty],
                DeviceInformationKind.AssociationEndpoint).AsTask(timeout.Token).ConfigureAwait(false);
            return devices.Where(device => !string.IsNullOrWhiteSpace(device.Name))
                .Select(device => new BluetoothEndpoint(device, isLowEnergy))
                .ToArray();
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<DeviceReading?> ReadEndpointAsync(BluetoothEndpoint endpoint, BluetoothNode[] nodes)
    {
        var info = endpoint.Info;
        var properties = info.Properties;
        properties.TryGetValue(AddressProperty, out object? addressValue);
        string address = (addressValue as string ?? "").Replace(":", "").Replace("-", "");
        if (address.Length != 12 || !address.All(Uri.IsHexDigit))
            address = "";

        properties.TryGetValue(ContainerProperty, out object? containerValue);
        Guid containerId = containerValue is Guid guid ? guid : Guid.Empty;
        var addressNodes = nodes.Where(node => address.Length > 0 && Contains(node.Id, address)).ToArray();
        var primaryNode = addressNodes.FirstOrDefault(node =>
            StartsWith(node.Id, @"BTHLE\DEV_") || StartsWith(node.Id, @"BTHENUM\DEV_"));
        if (primaryNode?.ContainerId is Guid primaryContainer && primaryContainer != Guid.Empty)
            containerId = primaryContainer;

        var matchingNodes = nodes.Where(node => containerId != Guid.Empty && node.ContainerId == containerId)
            .Concat(addressNodes);
        if (primaryNode is not null)
            matchingNodes = matchingNodes.Prepend(primaryNode);
        var batteryNodes = matchingNodes.Distinct().ToArray();
        int? windowsLevel = batteryNodes.Select(node => node.Level).FirstOrDefault(level => level.HasValue);
        (int? gattLevel, bool? connected) = endpoint.IsLowEnergy
            ? await ReadGattBatteryAsync(info.Id).ConfigureAwait(false)
            : (null, null);
        if (connected == false)
            return null;

        properties.TryGetValue(CategoryProperty, out object? categoryValue);
        string categories = $"{string.Join(' ', categoryValue as string[] ?? [])} {primaryNode?.Category}";
        string stableId = containerId != Guid.Empty ? containerId.ToString() : address;
        var device = new BatteryDevice($"bluetooth:{(stableId.Length > 0 ? stableId : info.Id)}",
            info.Name.Trim(), DeviceKind(info.Name, categories), "蓝牙", gattLevel ?? windowsLevel);
        string[] batteryNodeIds = batteryNodes.Select(node => node.Id).ToArray();
        string endpointId = info.Id;
        bool isLowEnergy = endpoint.IsLowEnergy;
        return new DeviceReading(device, () => RecheckBluetoothAsync(device, endpointId, isLowEnergy, batteryNodeIds));
    }

    private static async Task<BatteryDevice?> RecheckBluetoothAsync(BatteryDevice previous,
        string endpointId, bool isLowEnergy, string[] batteryNodeIds)
    {
        (int? percent, bool? connected) = isLowEnergy
            ? await ReadGattBatteryAsync(endpointId).ConfigureAwait(false)
            : (null, await IsBluetoothConnectedAsync(endpointId).ConfigureAwait(false));
        if (connected == false)
            return null;

        if (connected == true)
        {
            percent ??= batteryNodeIds
                .Select(id => Locate(id, out uint node) ? ReadBatteryLevel(node) : null)
                .FirstOrDefault(level => level.HasValue);
        }
        return previous with { Percent = percent };
    }

    private static async Task<bool?> IsBluetoothConnectedAsync(string id)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var device = await DeviceInformation.CreateFromIdAsync(id, [ConnectedProperty], DeviceInformationKind.AssociationEndpoint)
                .AsTask(timeout.Token).ConfigureAwait(false);
            return device is not null && device.Properties.TryGetValue(ConnectedProperty, out var connected)
                ? connected as bool?
                : null;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<(int? Percent, bool? Connected)> ReadGattBatteryAsync(string id)
    {
        int? level = null;
        bool? connected = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token).ConfigureAwait(false);
            if (device is null)
                return (null, null);
            connected = device.ConnectionStatus == BluetoothConnectionStatus.Connected;
            if (connected == false)
                return (null, false);

            var services = await device.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached)
                .AsTask(timeout.Token).ConfigureAwait(false);
            if (services.Status != GattCommunicationStatus.Success)
                return (null, connected);

            try
            {
                foreach (var service in services.Services)
                {
                    var characteristics = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel,
                        BluetoothCacheMode.Cached).AsTask(timeout.Token).ConfigureAwait(false);
                    if (characteristics.Status != GattCommunicationStatus.Success)
                        continue;

                    foreach (var characteristic in characteristics.Characteristics)
                    {
                        var result = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached)
                            .AsTask(timeout.Token).ConfigureAwait(false);
                        if (result.Status != GattCommunicationStatus.Success || result.Value.Length != 1)
                            continue;
                        using var reader = DataReader.FromBuffer(result.Value);
                        byte value = reader.ReadByte();
                        if (value <= 100)
                            level = Math.Min(level ?? value, value);
                    }
                }
            }
            finally
            {
                foreach (var service in services.Services)
                    service.Dispose();
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or OperationCanceledException)
        {
            // A device can go to sleep or disconnect between enumeration and the GATT read.
        }
        return (level, connected);
    }

    private static async Task<DeviceReading[]> ReadUsbDevicesAsync(string[] instanceIds)
    {
        var tasks = new List<Task<DeviceReading?>>();
        foreach (string id in instanceIds)
        {
            if (!StartsWith(id, @"USB\VID_") || Contains(id, "&MI_") || !Locate(id, out uint node))
                continue;

            string name = ReadText(node, BusName);
            if (StartsWith(id, @"USB\VID_04B4&PID_2412\") &&
                name.Equals("Flydigi VADER3", StringComparison.OrdinalIgnoreCase) &&
                HasPhysicalUsbPath(ReadText(node, LocationPaths, 4096)))
            {
                var controller = new BatteryDevice(id, name, "controller", "USB 手柄接口", null);
                tasks.Add(ReadFlydigiDInputReadingAsync(controller));
                continue;
            }
            bool isMchoseMouse = StartsWith(id, @"USB\VID_2023&PID_F013\");
            bool is24GHz = isMchoseMouse || Contains(name, "2.4G") || Contains(name, "2.4 GHz");
            string service = ReadText(node, Service);
            if (service.Equals("xusb22", StringComparison.OrdinalIgnoreCase) ||
                service.Equals("xusb21", StringComparison.OrdinalIgnoreCase))
            {
                // Virtual Xbox controllers can present the same USB identifiers and driver.
                if (!HasPhysicalUsbPath(ReadText(node, LocationPaths, 4096)))
                    continue;
                if (name.Length == 0)
                    name = ReadText(node, DeviceDescription);
                var controller = new BatteryDevice(id, name.Length == 0 ? "Xbox 兼容手柄" : name,
                    "controller", is24GHz ? "2.4G 接收器" : "USB 手柄接口", ReadBatteryLevel(node));
                tasks.Add(Task.FromResult<DeviceReading?>(new DeviceReading(controller, () => Task.FromResult(Locate(id, out uint current)
                    ? controller with { Percent = ReadBatteryLevel(current) } : null))));
                continue;
            }
            bool isWireless = is24GHz
                || Contains(name, "wireless receiver") || Contains(name, "wireless dongle")
                || name.Contains("无线接收器", StringComparison.Ordinal);
            if (!isWireless || (!isMchoseMouse && !HasHidInterface(id, node, instanceIds)))
                continue;

            string category = ReadText(node, Category);
            tasks.Add(ReadReceiverDeviceAsync(id, name, isMchoseMouse, is24GHz, category));
        }

        var devices = (await Task.WhenAll(tasks).ConfigureAwait(false)).OfType<DeviceReading>().ToList();
        // The vendor report has no Windows instance ID. Only match a single physical controller.
        if (devices.Where(row => row.Device.Kind == "controller").ToArray() is [var candidate] &&
            StartsWith(candidate.Device.Id, @"USB\VID_045E&PID_028E\") &&
            candidate.Device.Name.Equals("Flydigi VADER3", StringComparison.OrdinalIgnoreCase))
        {
            var original = candidate.Device;
            var refreshed = await ReadFlydigiControllerAsync(original).ConfigureAwait(false);
            if (refreshed is null)
                devices.Remove(candidate);
            else
                devices[devices.IndexOf(candidate)] = new DeviceReading(refreshed, () => ReadFlydigiControllerAsync(original));
        }
        return devices.ToArray();
    }

    private static async Task<DeviceReading?> ReadFlydigiDInputReadingAsync(BatteryDevice controller)
    {
        var reading = await ReadFlydigiDInputAsync(controller).ConfigureAwait(false);
        return reading is null ? null : new DeviceReading(reading, () => ReadFlydigiDInputAsync(controller));
    }

    private static async Task<DeviceReading?> ReadReceiverDeviceAsync(string id, string name,
        bool isMchoseMouse, bool is24GHz, string category)
    {
        var (level, model, isCharging) = await ReceiverBattery.ReadAsync(id).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(model))
            name = model;
        else if (isMchoseMouse)
            name = "MCHOSE A5";
        else if (Contains(name, "2.4G Wireless Receiver"))
            name = "2.4G 无线接收器";

        var device = new BatteryDevice(id, name, isMchoseMouse ? "mouse" : DeviceKind(name, category),
            is24GHz ? "2.4G 接收器" : "USB 无线接收器", level, isCharging);
        return new DeviceReading(device, () => RecheckReceiverAsync(device));
    }

    private static async Task<BatteryDevice?> ReadFlydigiDInputAsync(BatteryDevice original)
    {
        if (!Locate(original.Id, out uint root))
            return null;
        int? code = await Task.Run(() => FlydigiReceiver.ReadLevel(root)).ConfigureAwait(false);
        if (!Locate(original.Id, out uint node))
            return null;
        if (code is null)
            return original with { Percent = ReadBatteryLevel(node) };

        return WithFlydigiBatteryCode(original, code.Value, fromStation4: false);
    }

    private static BatteryDevice WithFlydigiBatteryCode(BatteryDevice device, int code, bool fromStation4)
    {
        int? level = code == 6 ? null : code;
        return device with { Name = "飞智 黑武士 3 Pro", Connection = "2.4G 接收器", BatteryLevel = level,
            Percent = level * 20, IsCharging = code == 6 ? true : null, FromStation4 = fromStation4 };
    }

    private static async Task<BatteryDevice?> ReadFlydigiControllerAsync(BatteryDevice original)
    {
        if (!Locate(original.Id, out uint node))
            return null;
        var current = original with { Percent = ReadBatteryLevel(node) };
        if (current.IsCurrent)
            return current;

        var (code, station4Reason) = await FlydigiStation4.ReadBatteryCodeAsync().ConfigureAwait(false);
        if (code.HasValue)
            return Locate(original.Id, out _) ? WithFlydigiBatteryCode(original, code.Value, fromStation4: true) : null;
        if (ShouldSkipStation3(station4Reason))
            return Locate(original.Id, out _) ? current with { StationUnavailableReason = station4Reason } : null;
        var (reported, reason) = await FlydigiStation3.ReadLastPercentAsync().ConfigureAwait(false);
        if (!Locate(original.Id, out _))
            return null;
        return reported.HasValue
            ? current with { Name = "飞智 黑武士 3 Pro", Connection = "2.4G 接收器", StationLastPercent = reported }
            : current with { StationUnavailableReason = station4Reason ?? reason };
    }

    private static bool ShouldSkipStation3(string? station4Reason) =>
        station4Reason is "空间站 4 通道忙" or "空间站 4 暂无电量";

    private static bool HasPhysicalUsbPath(string paths) =>
        paths.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(path =>
            (StartsWith(path, "PCIROOT(") || StartsWith(path, "ACPI(")) &&
            Contains(path, "#USBROOT(") && Contains(path, "#USB("));

    private static async Task<BatteryDevice?> RecheckReceiverAsync(BatteryDevice previous)
    {
        if (!Locate(previous.Id, out _))
            return null;

        var (level, _, isCharging) = await ReceiverBattery.ReadAsync(previous.Id).ConfigureAwait(false);
        return Locate(previous.Id, out _) ? previous with { Percent = level, IsCharging = isCharging } : null;
    }

    private static bool HasHidInterface(string id, uint node, string[] instanceIds)
    {
        int identifierEnd = id.IndexOf('\\', 4);
        Guid usbContainer = ReadContainer(node);
        if (identifierEnd < 0 || usbContainer == Guid.Empty)
            return false;

        string hidPrefix = "HID" + id[3..identifierEnd];
        return instanceIds.Any(candidate =>
            StartsWith(candidate, hidPrefix) && Locate(candidate, out uint hidNode) && ReadContainer(hidNode) == usbContainer);
    }

    private static string DeviceKind(string name, string categories)
    {
        string? kind = KindFromText(categories) ?? KindFromText(name);
        if (kind is not null)
            return kind;
        string model = name.Replace(" ", "").ToUpperInvariant();
        return model switch
        {
            "MCHOSEA5" => "mouse",
            "FLYDIGIVADER3" or "FLYDIGIVADER3PRO" or "VADER3" or "VADER3PRO"
                or "飞智黑武士3" or "飞智黑武士3PRO" or "黑武士3" or "黑武士3PRO" => "controller",
            _ when StartsWith(name, "MCHOSE K") || model == "MCHOSEK99" => "keyboard",
            _ => "other"
        };
    }

    private static string? KindFromText(string description)
    {
        if (Contains(description, "keyboard") || description.Contains("键盘", StringComparison.Ordinal))
            return "keyboard";
        if (Contains(description, "mouse") || description.Contains("鼠标", StringComparison.Ordinal))
            return "mouse";
        if (Contains(description, "headset") || Contains(description, "headphone")
            || Contains(description, "earbuds") || description.Contains("耳机", StringComparison.Ordinal))
            return "headphones";
        if (Contains(description, "gamepad") || Contains(description, "input.gaming")
            || Contains(description, "controller") || description.Contains("手柄", StringComparison.Ordinal))
            return "controller";
        return null;
    }

    private static BluetoothNode? ReadBluetoothNode(string id)
    {
        if (!Locate(id, out uint node))
            return null;
        return new BluetoothNode(id, ReadContainer(node), ReadText(node, Category), ReadBatteryLevel(node));
    }

    private static int? ReadBatteryLevel(uint node)
    {
        byte[]? battery = ReadProperty(node, Battery, 1, DevpropByte);
        return battery is [<= 100] ? battery[0] : null;
    }

    private static Guid ReadContainer(uint node)
    {
        byte[]? container = ReadProperty(node, Container, 16, DevpropGuid);
        return container is { Length: 16 } ? new Guid(container) : Guid.Empty;
    }

    private static bool StartsWith(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string value, string part) =>
        value.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static string ReadText(uint node, PropertyKey key, uint maxSize = 512)
    {
        const uint devpropString = 0x12;
        const uint devpropStringList = 0x2012;
        byte[]? result = ReadProperty(node, key, maxSize, devpropString, devpropStringList);
        return result is null ? "" : Encoding.Unicode.GetString(result).TrimEnd('\0').Replace('\0', ' ').Trim();
    }

    private static byte[]? ReadProperty(uint node, PropertyKey key, uint maxSize, uint expectedType, uint alternateType = 0)
    {
        byte[] data = new byte[maxSize];
        uint size = maxSize;
        uint code = CM_Get_DevNode_PropertyW(node, in key, out uint type, data, ref size, 0);
        return code == 0 && size <= maxSize && (type == expectedType || type == alternateType)
            ? data[..(int)size]
            : null;
    }

    private static bool Locate(string id, out uint node) => CM_Locate_DevNodeW(out node, id, 0) == 0;

    private static string[] PresentDeviceIds()
    {
        const uint filterPresent = 0x100;
        const uint bufferSmall = 0x1A;
        // A new PnP node can arrive between the size query and the list query.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint code = CM_Get_Device_ID_List_SizeW(out uint count, null, filterPresent);
            if (code != 0)
                throw new InvalidOperationException($"读取设备列表失败（0x{code:X}）。");
            if (count <= 1)
                return [];

            char[] buffer = new char[count];
            code = CM_Get_Device_ID_ListW(null, buffer, count, filterPresent);
            if (code == 0)
                return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (code != bufferSmall)
                throw new InvalidOperationException($"读取设备列表失败（0x{code:X}）。");
        }
        throw new InvalidOperationException("设备列表正在变化，请刷新后重试。");
    }

    private sealed record BluetoothEndpoint(DeviceInformation Info, bool IsLowEnergy);

    private sealed record BluetoothNode(string Id, Guid ContainerId, string Category, int? Level);

    private sealed record DeviceReading(BatteryDevice Device, Func<Task<BatteryDevice?>> Recheck);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey(string format, uint id)
    {
        private readonly Guid formatId = new(format);
        private readonly uint propertyId = id;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type,
        [Out] byte[] buffer, ref uint size, uint flags);
}
