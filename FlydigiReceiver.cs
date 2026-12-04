using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HidSharp;

namespace WirelessBattery;

internal static class FlydigiReceiver
{
    internal static int? ReadLevel(uint root)
    {
        try
        {
            var paths = ReceiverBattery.HidPaths(root).Where(path =>
                path.Contains("vid_04b4&pid_2412&mi_02#", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (paths.Count != 1)
                return null;

            var pad = DeviceList.Local.GetHidDevices(0x04b4, 0x2412)
                .FirstOrDefault(device => paths.Contains(device.DevicePath));
            if (pad is null || !string.Equals(pad.GetProductName(), "Flydigi VADER3", StringComparison.OrdinalIgnoreCase))
                return null;

            var descriptor = pad.GetReportDescriptor();
            var output = descriptor.OutputReports.FirstOrDefault(report => report.ReportID == 5);
            if (output is null || output.Length < 12 ||
                !descriptor.InputReports.Any(report => report.ReportID == 4 && report.Length >= 16) ||
                !descriptor.DeviceItems.Any(item => item.Usages.GetAllValues().Contains(0xffa00001u)))
                return null;

            using var stream = pad.Open();
            stream.WriteTimeout = 400;
            var request = new byte[output.Length];
            request[0] = 5;
            request[1] = 0xec; // Read device info on the DInput vendor collection.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                stream.Write(request);
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 1200)
                {
                    stream.ReadTimeout = Math.Max(1, 1200 - (int)watch.ElapsedMilliseconds);
                    try
                    {
                        if (ParseLevel(stream.Read()) is int level)
                            return level;
                    }
                    catch (TimeoutException) { break; }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException)
        {
            // The receiver can disconnect or change mode during the request.
        }
        return null;
    }

    internal static int? ParseLevel(byte[] report)
    {
        // Older firmware can encode voltage in this byte. Only decode the tested wireless firmware.
        if (report.Length < 16 || report[0] != 4 || report[15] != 0xec || report[3] != 80 ||
            report[9] != 0x51 || report[10] != 0x67 || report[13] != 0)
            return null;

        return report[11] switch
        {
            >= 1 and <= 5 => report[11],
            >= 0x10 and <= 0x15 => 6, // The SDK maps the charging flag to a separate state.
            _ => null // A zero-initialized status is indistinguishable from an empty battery.
        };
    }
}
