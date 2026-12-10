using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace WirelessBattery;

internal sealed class BatteryHistory
{
    internal const int LowThreshold = 20;
    private const int AlertRecoveryLevel = 25;
    private const int JumpThreshold = 10;
    private const int ConfirmationTolerance = 2;
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private sealed record Confirmed(BatteryDevice Device, DateTimeOffset At, bool AlertSent)
    {
        internal int Percent => Device.Percent!.Value;
    }

    private readonly Dictionary<string, Confirmed> latest = new(StringComparer.OrdinalIgnoreCase);

    internal async Task ApplyAsync(List<BatteryDevice> readings, bool bluetoothScanIncomplete,
        Func<IReadOnlySet<string>, Task<List<BatteryDevice>>> recheck, Func<DateTimeOffset> now,
        Action<List<BatteryDevice>, List<BatteryDevice>> publish)
    {
        var first = readings.DistinctBy(device => device.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        DateTimeOffset firstAt = now();
        var present = first.Select(device => device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string id in latest.Keys.Where(id => !IsRecent(latest[id].At, firstAt)).ToArray())
            latest.Remove(id);

        void Publish(List<BatteryDevice> batch, List<BatteryDevice> alerts, DateTimeOffset at)
        {
            foreach (var (id, last) in latest.Where(entry => !present.Contains(entry.Key)).ToArray())
            {
                if (bluetoothScanIncomplete && last.Device.Connection == "蓝牙" && IsRecent(last.At, at))
                    batch.Add(last.Device with { IsCharging = null, LastKnownAt = last.At });
                else
                    latest.Remove(id);
            }
            publish(batch, alerts);
        }

        var jumps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var devices = new List<BatteryDevice>(first.Length);
        var low = new List<BatteryDevice>();
        foreach (var device in first)
        {
            int? percent = ValidPercent(device);
            if (percent is int candidate && latest.TryGetValue(device.Id, out var previous) &&
                IsJump(previous.Device, device, previous.Percent, candidate))
            {
                jumps.Add(device.Id);
                percent = null;
            }
            devices.Add(Record(device, percent, firstAt, low));
        }
        Publish(devices, low, firstAt);
        if (jumps.Count == 0)
            return;

        Dictionary<string, BatteryDevice>? second = null;
        try
        {
            second = (await recheck(jumps)).DistinctBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(device => device.Id, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error)
        {
            Trace.TraceWarning(error.ToString());
        }

        DateTimeOffset finishedAt = now();
        var updated = new List<BatteryDevice>(first.Length);
        var confirmedLow = new List<BatteryDevice>();
        for (int i = 0; i < first.Length; i++)
        {
            var device = first[i];
            if (!jumps.Contains(device.Id))
            {
                updated.Add(devices[i]);
                continue;
            }
            BatteryDevice? reread = null;
            if (second is not null && !second.TryGetValue(device.Id, out reread))
            {
                latest.Remove(device.Id);
                continue;
            }
            if (reread?.IsChargingOnly == true)
                updated.Add(Record(reread, null, finishedAt, confirmedLow));
            else if (reread is not null && ValidPercent(reread) is int confirmed && device.Percent is int candidate &&
                IsConfirmed(latest[device.Id].Device, device, reread, latest[device.Id].Percent, candidate, confirmed))
                updated.Add(Record(reread, confirmed, finishedAt, confirmedLow));
            else
                updated.Add(Record(device, null, finishedAt, confirmedLow));
        }
        Publish(updated, confirmedLow, finishedAt);
    }

    private BatteryDevice Record(BatteryDevice device, int? percent, DateTimeOffset at, List<BatteryDevice> low)
    {
        if (percent is int fresh)
        {
            var current = device with { Percent = fresh, LastKnownAt = null };
            latest.TryGetValue(device.Id, out var last);
            bool alertSent = last?.AlertSent == true && fresh < AlertRecoveryLevel;
            if (!alertSent && last?.Percent > LowThreshold && fresh <= LowThreshold)
            {
                low.Add(current);
                alertSent = true;
            }
            latest[device.Id] = new Confirmed(current, at, alertSent);
            return current;
        }
        if (device.IsChargingOnly)
        {
            latest.Remove(device.Id);
            return device with { BatteryLevel = null, StationLastPercent = null, LastKnownAt = null };
        }
        if (latest.TryGetValue(device.Id, out var previous) && IsRecent(previous.At, at))
        {
            var source = previous.Device;
            return device with
            {
                Name = source.BatteryLevel.HasValue ? source.Name : device.Name,
                Connection = source.BatteryLevel.HasValue ? source.Connection : device.Connection,
                Percent = previous.Percent,
                BatteryLevel = source.BatteryLevel,
                FromStation4 = source.FromStation4,
                IsCharging = null,
                LastKnownAt = previous.At
            };
        }

        latest.Remove(device.Id);
        return device with { Percent = null, BatteryLevel = null, IsCharging = null, LastKnownAt = null };
    }

    private static bool IsJump(BatteryDevice previous, BatteryDevice current, int previousPercent, int candidatePercent) =>
        previous.BatteryLevel is int oldLevel && current.BatteryLevel is int newLevel
            ? Math.Abs(oldLevel - newLevel) >= 2
            : Math.Abs(previousPercent - candidatePercent) >= JumpThreshold;

    private static bool IsConfirmed(BatteryDevice previous, BatteryDevice candidate, BatteryDevice reread,
        int previousPercent, int candidatePercent, int rereadPercent) =>
        previous.BatteryLevel is int oldLevel && candidate.BatteryLevel is int candLevel &&
        reread.BatteryLevel is int rereadLevel
            ? Math.Abs(rereadLevel - oldLevel) < 2 || rereadLevel == candLevel
            : Math.Abs(rereadPercent - previousPercent) < JumpThreshold ||
              Math.Abs(rereadPercent - candidatePercent) <= ConfirmationTolerance;

    private static int? ValidPercent(BatteryDevice device) => device.Percent is >= 0 and <= 100 ? device.Percent : null;

    private static bool IsRecent(DateTimeOffset measuredAt, DateTimeOffset now) =>
        now >= measuredAt && now - measuredAt < MaxAge;
}
