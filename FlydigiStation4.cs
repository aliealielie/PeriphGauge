using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace WirelessBattery;

internal static class FlydigiStation4
{
    private static readonly byte[] Header = "FDG_PROTOCOL\n"u8.ToArray();
    // IpcCommand { cmdId = 4097, getConnectedDeviceParam = {} }
    private static readonly byte[] Request = [.. Header, 5, 0, 0, 0, 0x08, 0x81, 0x20, 0x1a, 0];

    internal static async Task<(int? Code, string? Reason)> ReadBatteryCodeAsync()
    {
        var (servicePid, stopped) = FlydigiStation3.GetServiceStatus("Flydigi Space Station Service");
        if (servicePid == 0)
            return (null, stopped ? "空间站 4 后台未启动" : null);

        const string unavailable = "空间站 4 暂无电量";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
        try
        {
            using var pipe = new NamedPipeClientStream(".", "fcs.sock", PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
            // Leave the vendor UI's connection alone if the single pipe instance is busy.
            try { await pipe.ConnectAsync(0, timeout.Token).ConfigureAwait(false); }
            catch (TimeoutException) { return (null, "空间站 4 通道忙"); }
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || pid != servicePid)
                return (null, unavailable);

            await pipe.WriteAsync(Request, timeout.Token).ConfigureAwait(false);
            int? code = await ReadReplyAsync(pipe, timeout.Token).ConfigureAwait(false);
            return (code, code.HasValue ? null : unavailable);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException
            or OperationCanceledException or InvalidDataException or FormatException or InvalidOperationException)
        {
            return (null, unavailable);
        }
    }

    private static async Task<int?> ReadReplyAsync(Stream stream, CancellationToken token)
    {
        var prefix = new byte[Header.Length + sizeof(int)];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(Header.Length));
            // shortcut: 4097 uses ordinary frames on the tested service. Revisit if a new version chunks them.
            if (!prefix.AsSpan(0, Header.Length).SequenceEqual(Header) || length is <= 0 or > 65536)
                return null;
            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);

            var result = ReadFields(payload).ToLookup(f => f.Id);
            if (result[1].SingleOrDefault().Value != 4097)
                continue;
            if (result[3].Any(field => field.Value != 0))
                return null;

            int? code = null;
            bool found = false;
            foreach (var list in result[5])
            foreach (var entry in ReadFields(list.Message).Where(f => f.Id == 1))
            {
                var device = ReadFields(entry.Message).ToLookup(f => f.Id);
                if (device[2].SingleOrDefault().Value != 1 || device[3].SingleOrDefault().Value != 2 ||
                    !device[4].SingleOrDefault().Bytes.AsSpan().SequenceEqual("f3p"u8) ||
                    device[8].SingleOrDefault().Value != 1 || device[11].SingleOrDefault().Value != 0x045e ||
                    device[12].SingleOrDefault().Value != 0x028e)
                    continue;
                if (found)
                    return null;
                found = true;
                long? battery = device[9].SingleOrDefault().Value;
                if (battery is >= 1 and <= 6)
                    code = (int)battery;
            }
            return code;
        }
    }

    private readonly record struct Field(int Id, long? Value = null, byte[]? Bytes = null)
    {
        internal byte[] Message => Bytes ?? throw new InvalidDataException();
    }

    private static IEnumerable<Field> ReadFields(byte[] message)
    {
        using var stream = new MemoryStream(message, writable: false);
        using var reader = new BinaryReader(stream);
        while (stream.Position < stream.Length)
        {
            int tag = reader.Read7BitEncodedInt();
            int id = tag >> 3;
            if (id <= 0)
                throw new InvalidDataException();
            switch (tag & 7)
            {
                case 0:
                    yield return new Field(id, Value: reader.Read7BitEncodedInt64());
                    break;
                case 2:
                    int size = reader.Read7BitEncodedInt();
                    if (size < 0 || size > stream.Length - stream.Position)
                        throw new InvalidDataException();
                    yield return new Field(id, Bytes: reader.ReadBytes(size));
                    break;
                case 1:
                    reader.ReadUInt64();
                    yield return new Field(id);
                    break;
                case 5:
                    reader.ReadUInt32();
                    yield return new Field(id);
                    break;
                default:
                    throw new InvalidDataException();
            }
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
