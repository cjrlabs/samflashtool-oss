using System.Text;
using SamLoader.Core.Pit;
using SamLoader.Core.Usb;

namespace SamLoader.Core.Odin;

/// <summary>
/// The initial connection to a Samsung device in Download Mode. Only raw string commands
/// (handshake, DVIF) are possible until <see cref="BeginSession"/> is called.
/// </summary>
public sealed class OdinConnection : IDisposable
{
    private readonly bool _ownsTransport;

    internal IUsbTransport Transport { get; }
    internal IFlashProgress Progress { get; }

    /// <summary>
    /// Whether empty packets (ZLPs) after 1024-byte requests are skipped. Following odin4, they are only sent
    /// to older Exynos bootloaders that advertise the "Gadget Serial" product string.
    /// </summary>
    public bool SkipEmptySend { get; set; }

    public OdinConnection(IUsbTransport transport, IFlashProgress? progress = null, bool ownsTransport = true)
    {
        Transport = transport;
        Progress = progress ?? NullFlashProgress.Instance;
        _ownsTransport = ownsTransport;
        SkipEmptySend = !(transport.ProductName?.StartsWith("Gadget Serial", StringComparison.Ordinal) ?? false);
    }

    /// <summary>
    /// Resets the transport and performs the "ODIN" / "LOKE" handshake. With <paramref name="resume"/> the handshake
    /// is skipped: the device is still in command mode from a session that ended without a reboot and would not
    /// answer it.
    /// </summary>
    public void Initialize(bool resume = false)
    {
        Transport.Reset();
        if (resume)
        {
            Progress.Log("Continuing with the device's open connection (no handshake).");
            return;
        }

        Progress.Log("Initializing protocol...");

        var response = Handshake();
        if (response != "LOKE" && response.StartsWith("FAIL", StringComparison.Ordinal))
        {
            // A stale answer may be followed by LOKE; otherwise ask once more.
            Progress.Log($"Handshake answered with \"{response}\", retrying once.");
            var next = ReceiveString(500, retry: false);
            if (next != "LOKE")
                next = Handshake();
            Progress.Log($"Second handshake answer: \"{next}\"");

            if (next.StartsWith("FAIL", StringComparison.Ordinal))
            {
                // "FAILunknown command" twice: the bootloader is still in command mode from an earlier session that
                // ended without a reboot (e.g. the app was restarted in between). A session can begin right away.
                Progress.Log("The device is still connected from an earlier operation; continuing without handshake.");
                return;
            }
            response = next;
        }

        if (response != "LOKE")
            throw new OdinException($"Unexpected handshake response!\nExpected: \"LOKE\"\nReceived: \"{response}\"");

        Progress.Log("Protocol initialization successful.");
    }

    private string Handshake()
    {
        if (!TrySendString("ODIN", 1000))
            throw new OdinException("Failed to send handshake!");
        return ReceiveString(1000)
               ?? throw new OdinException("Unexpected handshake response!\nFailed to receive handshake response.");
    }

    private bool TrySendString(string s, int timeout)
    {
        Progress.LogVerbose($"Sending string: \"{s}\"");
        return Transport.Send(Encoding.ASCII.GetBytes(s), timeout, true);
    }

    private string? ReceiveString(int timeout, bool retry = true)
    {
        var buffer = new byte[1024];
        var n = Transport.Receive(buffer, timeout, retry);
        if (n < 0 || (n == 0 && !retry))
            return null;
        var s = Encoding.UTF8.GetString(buffer, 0, n);
        Progress.LogVerbose($"Received string data ({n} bytes): \"{s}\"");
        return s;
    }

    /// <summary>Queries diagnostics via the pre-handshake <c>DVIF</c> command.</summary>
    public DeviceInfo QueryDeviceInfo()
    {
        Progress.LogVerbose("Querying device info via DVIF...");
        if (!Transport.Send("DVIF"u8, 1000, false))
            throw new OdinException("Failed to send command!");

        var buffer = new byte[1024];
        var n = Transport.Receive(buffer, 1000, false);
        if (n <= 0)
            throw new OdinException(
                "The device did not answer the device info request (DVIF). It only answers before the first operation: unplug it and connect it again.");

        var s = Encoding.UTF8.GetString(buffer, 0, n);
        Progress.LogVerbose($"DVIF response ({n} bytes): {s}");
        return DeviceInfo.Parse(s);
    }

    /// <summary>Begins a flashing session (negotiates packet size and LZ4 support).</summary>
    public OdinSession BeginSession() => OdinSession.Begin(this);

    public void Dispose()
    {
        if (_ownsTransport)
            Transport.Dispose();
    }
}

/// <summary>An active session coordinating Odin/LOKE command transfers.</summary>
public sealed class OdinSession
{
    internal const int MaxSliceSize = 30 * 1024 * 1024; // 0x1E00000 staging limit in odin4
    private const int PacketSizeDefault = 0x20000;
    private const int SliceTimeoutDefault = 30000;

    /// <summary>Delay after session begin, giving slow bootloaders time to respond (odin4 behavior).</summary>
    internal static int SessionSettleDelayMs { get; set; } = 3000;

    private readonly OdinConnection _connection;
    private int _packetSize = PacketSizeDefault;
    private int _sliceTimeout = SliceTimeoutDefault;

    /// <summary>Whether the device supports LZ4-compressed transfers.</summary>
    public bool IsLz4Supported { get; private set; }

    /// <summary>Negotiated bootloader protocol version.</summary>
    public uint BootloaderProtocolVersion { get; private set; }

    internal IFlashProgress Progress => _connection.Progress;
    private IUsbTransport Usb => _connection.Transport;

    private OdinSession(OdinConnection connection)
    {
        _connection = connection;
    }

    internal static OdinSession Begin(OdinConnection connection)
    {
        connection.Progress.Log("Beginning session...");
        var session = new OdinSession(connection);

        var value = session.RequestAndResponse(Command.BeginSession(), 3000);
        session.BootloaderProtocolVersion = value == 0 ? 1 : value >> 16;

        connection.Progress.Log("Some devices may take up to 2 minutes to respond. Please be patient!");
        Thread.Sleep(SessionSettleDelayMs);

        if (session.BootloaderProtocolVersion >= 2)
        {
            session.IsLz4Supported = (value & 0x8000) != 0;
            session._sliceTimeout = 120000;
            session._packetSize = 0x100000;
            session.ExpectZero(session.RequestAndResponse(Command.PacketSize((uint)session._packetSize), 3000));
        }

        connection.Progress.LogVerbose(
            $"Bootloader protocol v{session.BootloaderProtocolVersion}, LZ4 {(session.IsLz4Supported ? "supported" : "not supported")}, packet size 0x{session._packetSize:X}");
        connection.Progress.Log("Session begun.");
        return session;
    }

    private void ExpectZero(uint value)
    {
        if (value != 0)
            throw new LokeException(unchecked((int)value));
    }

    /// <summary>Ends the session on the device.</summary>
    public void EndSession()
    {
        Progress.Log("Ending session...");
        ExpectZero(RequestAndResponse(Command.CloseConnection(), 3000));
    }

    /// <summary>Reboots the device normally out of Download Mode.</summary>
    public void RebootDevice() => RebootWith(Command.RebootDevice(), "Rebooting device...");

    /// <summary>Reboots the device back into Download Mode.</summary>
    public void RebootToDownload() => RebootWith(Command.RebootToDownload(), "Rebooting device to Download Mode...");

    private void RebootWith(Command cmd, string message)
    {
        Progress.Log(message);
        SendCommand(cmd, 500);
        // Consume any ACK/ZLP sent before the reset (required on e.g. A55). Errors are ignored.
        var buffer = new byte[64];
        Usb.Receive(buffer, 100, false);
    }

    private bool SendCommand(Command cmd, int timeout)
    {
        Progress.LogVerbose($"Sending command: {cmd}");
        if (!Usb.Send(cmd.Pack(), timeout, true))
            return false;
        if (!_connection.SkipEmptySend)
            Usb.Send([], 100, false);
        return true;
    }

    /// <summary>Sends a data chunk, zero-padded to <paramref name="size"/> bytes.</summary>
    private bool SendChunk(ReadOnlySpan<byte> data, int size, int timeout)
    {
        Progress.LogVerbose($"Sending chunk: [u8; {size}]");
        if (data.Length >= size)
            return Usb.Send(data[..size], timeout, true);
        var padded = new byte[size];
        data.CopyTo(padded);
        return Usb.Send(padded, timeout, true);
    }

    private Response ReceiveResponse(int timeout)
    {
        var buffer = new byte[Response.Size];
        var n = Usb.Receive(buffer, timeout, true);
        // Mirror odin4: if a ZLP was received, read again
        if (n == 0)
            n = Usb.Receive(buffer, timeout, true);
        if (n < 0)
            throw new OdinException("Failed to receive packet!");
        var r = Response.Parse(buffer.AsSpan(0, n));
        Progress.LogVerbose($"Received response: {r}");
        return r;
    }

    private uint RequestAndResponse(Command cmd, int timeout)
    {
        if (!SendCommand(cmd, timeout))
            throw new OdinException("Failed to send command!");

        var response = ReceiveResponse(timeout);
        if (response.IsFail)
            throw new LokeException(response.SignedValue);
        if (response.ResponseType != cmd.ExpectedResponseType)
            throw new OdinException(
                $"Response type mismatch! Expected: {cmd.ExpectedResponseType}, Received: {response.ResponseType}");
        if (response.SignedValue < 0)
            throw new LokeException(response.SignedValue);
        return response.Value;
    }

    /// <summary>Uploads a PIT to the device.</summary>
    public void SendPit(byte[] pit)
    {
        var size = (uint)pit.Length;
        ExpectZero(RequestAndResponse(Command.PitFlash(), 3000));
        ExpectZero(RequestAndResponse(Command.PitSlice(size), 3000));

        if (!SendChunk(pit, pit.Length, 3000))
            throw new OdinException("Failed to send command!");

        var response = ReceiveResponse(3000);
        if (response.IsFail)
            throw new LokeException(response.SignedValue);
        if (response.ResponseType != Command.StreamingChunkAck && response.ResponseType != Command.CmdPit)
            throw new OdinException(
                $"Response type mismatch! Expected: {Command.CmdPit}, Received: {response.ResponseType}");
        if (response.SignedValue < 0)
            throw new LokeException(response.SignedValue);

        ExpectZero(RequestAndResponse(Command.PitEnd(size), 3000));
    }

    /// <summary>Downloads the active PIT from the device.</summary>
    public byte[] ReceivePit()
    {
        var fileSize = (int)RequestAndResponse(Command.PitDump(), 3000);
        const int chunkSize = 500;
        var transfers = (fileSize + chunkSize - 1) / chunkSize;
        var result = new List<byte>(fileSize);
        var chunk = new byte[chunkSize];

        for (var i = 0; i < transfers; i++)
        {
            if (!SendCommand(Command.PitSlice((uint)i), 3000))
                throw new OdinException("Failed to send command!");
            var expected = Math.Min(fileSize - result.Count, chunkSize);
            var n = Usb.Receive(chunk.AsSpan(0, expected), 3000, true);
            if (n < 0)
                throw new OdinException("Failed to receive packet!");
            result.AddRange(chunk.AsSpan(0, n));
        }

        // Receive the empty packet after the last PIT transfer (required on e.g. Tab S2 VE).
        var empty = new byte[1];
        Usb.Receive(empty, 100, false);

        ExpectZero(RequestAndResponse(Command.PitEnd(0), 3000));
        return result.ToArray();
    }

    /// <summary>Dumps device info using the in-session opcode 0x69 (protocol version &gt;= 4).</summary>
    public SessionDeviceInfo DumpDeviceInfo()
    {
        var total = (int)RequestAndResponse(Command.DeviceInfoDump(), 3000);
        if (total is 0 or > 0x100000)
            throw new OdinException("Device information is not available on this device.");

        const int chunkSize = 500;
        var transfers = (total + chunkSize - 1) / chunkSize;
        var result = new List<byte>(total);
        var chunk = new byte[chunkSize];
        for (var i = 0; i < transfers; i++)
        {
            if (!SendCommand(Command.DeviceInfoSlice((uint)i), 3000))
                throw new OdinException("Failed to send command!");
            var expected = Math.Min(total - result.Count, chunkSize);
            var n = Usb.Receive(chunk.AsSpan(0, expected), 3000, false);
            if (n < 0)
                throw new OdinException("Failed to receive packet!");
            result.AddRange(chunk.AsSpan(0, n));
        }

        ExpectZero(RequestAndResponse(Command.DeviceInfoEnd(), 3000));
        return SessionDeviceInfo.Parse(result.ToArray());
    }

    /// <summary>Sets the 3-letter CSC / sales code (opcode 0x64, subcommand 9).</summary>
    public void SetSalesCode(string salesCode)
    {
        if (!IsValidSalesCode(salesCode))
            throw new OdinException(
                $"Invalid sales code \"{salesCode}\": must be 3 alphanumeric ASCII characters (e.g. BTU, XAA)");
        ExpectZero(RequestAndResponse(Command.SalesCode(Encoding.ASCII.GetBytes(salesCode)), 3000));
    }

    public static bool IsValidSalesCode(string code) =>
        code.Length == 3 && code.All(char.IsAsciiLetterOrDigit);

    /// <summary>Hardware erase of the USERDATA partition (opcode 0x64, subcommand 7).</summary>
    public uint NandErase()
    {
        Progress.Log("Erasing storage (USERDATA)...");
        var sectors = RequestAndResponse(Command.NandErase(), 60_000);
        Progress.Log($"Storage erased successfully ({sectors} sectors)");
        return sectors;
    }

    /// <summary>Announces the total number of bytes to be flashed.</summary>
    public void SetTotalBytes(long total) => ExpectZero(RequestAndResponse(Command.TotalBytes((ulong)total), 3000));

    /// <summary>Dynamic partition pre-flight size check on modern bootloaders.</summary>
    public void CheckSuperSize(uint superUsedSize) =>
        ExpectZero(RequestAndResponse(Command.CheckSuperSize(superUsedSize), 3000));

    /// <summary>Flashes a firmware payload to its partition.</summary>
    internal void SendFirmware(FirmwareInfo info, CancellationToken ct)
    {
        if (info.Lz4 is { } header)
        {
            if (!IsLz4Supported || header.BlockMaxSize != 1024 * 1024)
            {
                Progress.SetLength(header.ContentSize);
                TransmitRawSlices(info.DecompressedSlices(MaxSliceSize), info.PitEntry, ct);
                return;
            }

            Progress.SetLength(info.Source.Length);
            using var e = info.Lz4Slices(MaxSliceSize).GetEnumerator();
            var hasCurrent = e.MoveNext();
            while (hasCurrent)
            {
                ct.ThrowIfCancellationRequested();
                var (decompressed, data) = e.Current;
                var hasNext = e.MoveNext(); // look one slice ahead (alternating buffers make this safe)
                TransmitSlice(Command.TransmitFlash(true),
                    Command.StartLz4Slice((uint)data.Length, (uint)decompressed),
                    Command.CommitSlice((uint)decompressed, info.PitEntry, !hasNext, true, BootloaderProtocolVersion),
                    data.Span);
                hasCurrent = hasNext;
            }
            return;
        }

        Progress.SetLength(info.Source.Length);
        TransmitRawSlices(info.RawSlices(MaxSliceSize), info.PitEntry, ct);
    }

    private void TransmitRawSlices(IEnumerable<ReadOnlyMemory<byte>> slices, PitEntry entry, CancellationToken ct)
    {
        using var e = slices.GetEnumerator();
        var hasCurrent = e.MoveNext();
        while (hasCurrent)
        {
            ct.ThrowIfCancellationRequested();
            var data = e.Current;
            var hasNext = e.MoveNext();
            TransmitSlice(Command.TransmitFlash(false),
                Command.StartSlice((uint)data.Length),
                Command.CommitSlice((uint)data.Length, entry, !hasNext, false, BootloaderProtocolVersion),
                data.Span);
            hasCurrent = hasNext;
        }
    }

    private void TransmitSlice(Command init, Command start, Command end, ReadOnlySpan<byte> slice)
    {
        ExpectZero(RequestAndResponse(init, 3000));
        ExpectZero(RequestAndResponse(start, 3000));

        var chunkIndex = 0;
        for (var offset = 0; offset < slice.Length; offset += _packetSize, chunkIndex++)
        {
            var chunk = slice.Slice(offset, Math.Min(_packetSize, slice.Length - offset));
            var success = false;
            for (var retry = 0; retry < 5; retry++)
            {
                if (retry > 0)
                    Progress.Log("Retrying...");

                if (!SendChunk(chunk, _packetSize, 3000))
                    continue;

                Response response;
                try
                {
                    response = ReceiveResponse(_sliceTimeout);
                }
                catch (OdinException)
                {
                    continue;
                }

                if (response.IsFail)
                    throw new LokeException(response.SignedValue);
                if (response.ResponseType != Command.StreamingChunkAck)
                    continue;
                if (response.SignedValue < 0)
                    throw new LokeException(response.SignedValue);
                if (response.Value == chunkIndex)
                {
                    success = true;
                    break;
                }
                if (retry == 0)
                    throw new OdinException($"Expected chunk index: {chunkIndex} Received: {response.Value}");
            }

            if (!success)
                throw new OdinException("Failed to receive chunk response!");
            Progress.Increment(chunk.Length);
        }

        ExpectZero(RequestAndResponse(end, _sliceTimeout));
    }
}
