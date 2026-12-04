using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WirelessBattery;

internal static class FlydigiStation3
{
    private const string ServiceName = "FDGMonitorService";

    internal static async Task<(int? Percent, string? UnavailableReason)> ReadLastPercentAsync()
    {
        try
        {
            string? image = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + ServiceName,
                "ImagePath", null) as string)?.Trim().Trim('"');
            if (image is null || !string.Equals(Path.GetFileName(image), "GameControllerService.exe", StringComparison.OrdinalIgnoreCase)
                || Path.GetDirectoryName(image) is not { Length: > 0 } directory)
                return default;

            var (pid, stopped) = GetServiceStatus(ServiceName);
            if (stopped)
                return (null, "空间站后台服务未启动");
            if (pid == 0 || !int.TryParse(await File.ReadAllTextAsync(Path.Combine(directory, "port.txt")).ConfigureAwait(false),
                    out int port) || port is <= 0 or >= 65535 || !OwnsLocalPort(pid, port + 1))
                return default;

            // The service always sends its reply to the UI port. Leave that port to an open Space Station.
            Process[] clients = Process.GetProcessesByName("FlydigiSpaceStation");
            foreach (var client in clients)
                client.Dispose();
            if (clients.Length != 0)
                return (null, "空间站界面运行中，暂缓读取");

            using var socket = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
            socket.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
            byte[] payload = """{"Action":"GetGamepadInfo","ActionNew":24,"ActionData":""}"""u8.ToArray();
            byte[] request = [0, 3, 0, (byte)payload.Length, .. payload];
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
            await socket.SendAsync(request, new IPEndPoint(IPAddress.Loopback, port + 1), timeout.Token).ConfigureAwait(false);
            while (!timeout.IsCancellationRequested)
            {
                var reply = await socket.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (reply.RemoteEndPoint.Address.Equals(IPAddress.Loopback) && OwnsLocalPort(pid, reply.RemoteEndPoint.Port)
                    && TryReadReport(reply.Buffer, out int? percent))
                    return (percent, null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException
            or SocketException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            // The optional service or its UI may change state while the scan is running.
        }
        return default;
    }

    private sealed record Envelope(string? Action, int? ActionNew, string? ActionData);
    private sealed record Device(string? GameHadleName, int? DeviceId, bool? IsConnect, int? ConnectType,
        string? ConnectMode, int? BatteryPercent);

    private static bool TryReadReport(byte[] frame, out int? percent)
    {
        percent = null;
        if (frame.Length < 5 || frame[0] != 0 || frame[1] != 3
            || BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(2)) != frame.Length - 4)
            return false;
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(frame.AsSpan(4));
            if (envelope is not { Action: "UpdateGamepadInfo", ActionNew: 0, ActionData: { } data })
                return false;
            var devices = JsonSerializer.Deserialize<Dictionary<string, Device?>>(data);
            if (devices is null)
                return false;
            Device? online = null;
            foreach (var device in devices.Values)
            {
                if (device is not { IsConnect: bool connected })
                    return true;
                if (!connected)
                    continue;
                if (online is not null)
                    return true;
                online = device;
            }
            if (online is { GameHadleName: "f3p", DeviceId: 80, ConnectType: 1, BatteryPercent: >= 0 and <= 100 }
                && string.Equals(online.ConnectMode, "XInput", StringComparison.OrdinalIgnoreCase))
                percent = online.BatteryPercent;
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal static (int Pid, bool Stopped) GetServiceStatus(string serviceName)
    {
        IntPtr manager = OpenSCManagerW(null, null, 1); // SC_MANAGER_CONNECT
        if (manager == IntPtr.Zero)
            return default;
        try
        {
            IntPtr service = OpenServiceW(manager, serviceName, 4); // SERVICE_QUERY_STATUS
            if (service == IntPtr.Zero)
                return default;
            try
            {
                int[] status = new int[9]; // SERVICE_STATUS_PROCESS, dwCurrentState and dwProcessId
                if (!QueryServiceStatusEx(service, 0, status, status.Length * sizeof(int), out _))
                    return default;
                return (status[1] == 4 ? status[7] : 0, status[1] == 1);
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    private static bool OwnsLocalPort(int pid, int port)
    {
        // MIB_UDPTABLE_OWNER_PID contains a count followed by IPv4 address, network port and PID per row.
        int size = 0;
        if (GetExtendedUdpTable(null, ref size, false, 2, 1, 0) != 122)
            return false;
        byte[] table = new byte[size];
        if (GetExtendedUdpTable(table, ref size, false, 2, 1, 0) != 0)
            return false;
        int count = BitConverter.ToInt32(table);
        bool found = false;
        for (int index = 0; index < count; index++)
        {
            var row = table.AsSpan(4 + 12 * index, 12);
            uint address = BinaryPrimitives.ReadUInt32BigEndian(row);
            if (address is not (0 or 0x7f000001) || BinaryPrimitives.ReadUInt16BigEndian(row[4..]) != port)
                continue;
            if (BitConverter.ToInt32(row[8..]) != pid)
                return false;
            found = true;
        }
        return found;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr OpenServiceW(IntPtr manager, string serviceName, uint desiredAccess);
    [DllImport("advapi32.dll")]
    private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, [Out] int[] buffer, int size, out int needed);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr service);
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable([Out] byte[]? table, ref int size, bool order, int family, int tableClass, int reserved);
}
