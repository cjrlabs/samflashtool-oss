using System.Buffers.Binary;
using System.Text;
using SamLoader.Core.Pit;

namespace SamLoader.Core.Usb;

/// <summary>
/// A simulated Samsung download-mode device implementing enough of the LOKE protocol to
/// exercise the complete flash pipeline without hardware.
/// </summary>
public sealed class MockTransport : IUsbTransport
{
    private readonly Queue<byte[]> _outgoing = new();
    private readonly object _lock = new();
    private readonly uint _protocolVersion;
    private readonly bool _lz4;

    private int _packetSize = 0x20000;
    private int _expectedChunks;
    private int _chunkIndex;
    private bool _expectPitData;
    private long _sliceBytes;
    private bool _commandMode;

    /// <summary>The PIT reported by the simulated device.</summary>
    public byte[] PitBytes { get; set; }

    /// <summary>Partition IDs committed with the end-of-file flag, in order.</summary>
    public List<uint> FlashedPartitions { get; } = [];

    /// <summary>Total bytes received as data chunks (including padding).</summary>
    public long ReceivedDataBytes { get; private set; }

    /// <summary>Uploaded PIT data (if a PIT was flashed).</summary>
    public byte[]? UploadedPit { get; private set; }

    /// <summary>Sales code set via the session command.</summary>
    public string? SalesCode { get; private set; }

    public bool Erased { get; private set; }
    public bool RebootRequested { get; private set; }
    public uint? SuperSizeChecked { get; private set; }

    /// <summary>Optional simulated per-chunk delay to make GUI progress observable.</summary>
    public int ChunkDelayMs { get; set; }

    public string? ProductName => "SAMSUNG USB (mock)";
    public string Description => "Simulated device (mock)";

    public MockTransport(uint protocolVersion = 4, bool lz4 = true, byte[]? pit = null)
    {
        _protocolVersion = protocolVersion;
        _lz4 = lz4;
        PitBytes = pit ?? CreateDefaultPit().Pack();
    }

    /// <summary>Creates a small synthetic UFS PIT with common partitions.</summary>
    public static PitData CreateDefaultPit()
    {
        var bytes = new byte[28 + 7 * 132];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x12349876);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 7);
        Encoding.ASCII.GetBytes("MOCK").CopyTo(bytes, 8);
        Encoding.ASCII.GetBytes("MOCKBL").CopyTo(bytes, 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(24), 1);
        var pit = PitData.Parse(bytes);

        (string Name, string File, uint Id, uint Blocks, BinaryType Type)[] parts =
        [
            ("BOOTLOADER", "sboot.bin", 1, 2048, BinaryType.ApplicationProcessor),
            ("BOOT", "boot.img", 10, 16384, BinaryType.ApplicationProcessor),
            ("RECOVERY", "recovery.img", 11, 16384, BinaryType.ApplicationProcessor),
            ("SUPER", "super.img", 20, 2_621_440, BinaryType.ApplicationProcessor),
            ("CACHE", "cache.img", 21, 51200, BinaryType.ApplicationProcessor),
            ("USERDATA", "userdata.img", 30, 10_000_000, BinaryType.ApplicationProcessor),
            ("RADIO", "modem.bin", 40, 32768, BinaryType.CommunicationProcessor),
        ];
        for (var i = 0; i < parts.Length; i++)
        {
            var e = pit.Entries[i];
            e.BinaryType = parts[i].Type;
            e.DeviceType = DeviceType.Ufs;
            e.PartitionId = parts[i].Id;
            e.Attributes = 1;
            e.BlockCount = parts[i].Blocks;
            e.PartitionName = parts[i].Name;
            e.FlashFilename = parts[i].File;
        }
        return pit;
    }

    public void Reset()
    {
        lock (_lock)
            _outgoing.Clear();
    }

    private void Respond(uint type, uint value)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, type);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), value);
        _outgoing.Enqueue(buf);
    }

    public bool Send(ReadOnlySpan<byte> data, int timeoutMs, bool retry)
    {
        lock (_lock)
        {
            if (data.Length == 0)
                return true;

            if (_expectPitData)
            {
                UploadedPit = data.ToArray();
                _expectPitData = false;
                Respond(0x00, 0);
                return true;
            }

            if (_expectedChunks > 0)
            {
                ReceivedDataBytes += data.Length;
                Respond(0x00, (uint)_chunkIndex);
                _chunkIndex++;
                _expectedChunks--;
                if (ChunkDelayMs > 0)
                    Thread.Sleep(ChunkDelayMs);
                return true;
            }

            if (data.Length < 1024)
            {
                var s = Encoding.ASCII.GetString(data);
                // Like a real bootloader: after the handshake only binary commands are answered, until a reboot.
                if (_commandMode)
                {
                    if (s == "ODIN")
                        _outgoing.Enqueue("FAILunknown command"u8.ToArray());
                    return true;
                }
                if (s == "ODIN")
                {
                    _outgoing.Enqueue("LOKE"u8.ToArray());
                    _commandMode = true;
                }
                else if (s == "DVIF")
                    _outgoing.Enqueue(
                        "@#MODEL=SM-MOCK1;UN=R58M00000000;VER=MOCK1XXU1AZZ1;SALES=XAA;CAPA=256;VENDOR=SAMSUNG;TMU_TEMP=31;"u8.ToArray());
                return true;
            }

            var op = BinaryPrimitives.ReadUInt32LittleEndian(data);
            var sub = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            var a0 = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
            switch (op)
            {
                case 0x64:
                    switch (sub)
                    {
                        case 0:
                            Respond(0x64, (_protocolVersion << 16) | (_lz4 ? 0x8000u : 0));
                            break;
                        case 5:
                            _packetSize = (int)a0;
                            Respond(0x64, 0);
                            break;
                        case 7:
                            Erased = true;
                            Respond(0x64, 4096);
                            break;
                        case 9:
                            SalesCode = $"{(char)a0}{(char)BinaryPrimitives.ReadUInt32LittleEndian(data[12..])}{(char)BinaryPrimitives.ReadUInt32LittleEndian(data[16..])}";
                            Respond(0x64, 0);
                            break;
                        default:
                            Respond(0x64, 0);
                            break;
                    }
                    break;
                case 0x65:
                    switch (sub)
                    {
                        case 1:
                            Respond(0x65, (uint)PitBytes.Length);
                            break;
                        case 2 when UploadedPitPending:
                            UploadedPitPending = false;
                            _expectPitData = true;
                            Respond(0x65, 0);
                            break;
                        case 2:
                            {
                                var start = (int)a0 * 500;
                                var len = Math.Min(500, PitBytes.Length - start);
                                _outgoing.Enqueue(PitBytes.AsSpan(start, Math.Max(len, 0)).ToArray());
                                break;
                            }
                        case 0:
                            UploadedPitPending = true;
                            Respond(0x65, 0);
                            break;
                        default:
                            Respond(0x65, 0);
                            break;
                    }
                    break;
                case 0x66:
                    switch (sub)
                    {
                        case 2:
                            _sliceBytes = a0;
                            _expectedChunks = (int)((_sliceBytes + _packetSize - 1) / _packetSize);
                            _chunkIndex = 0;
                            Respond(0x66, 0);
                            break;
                        case 6:
                            _sliceBytes = a0; // compressed size
                            _expectedChunks = (int)((_sliceBytes + _packetSize - 1) / _packetSize);
                            _chunkIndex = 0;
                            Respond(0x66, 0);
                            break;
                        case 3:
                        case 7:
                            {
                                var magic = a0;
                                var eof = magic == 0
                                    ? BinaryPrimitives.ReadUInt32LittleEndian(data[28..])
                                    : BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);
                                var id = magic == 0
                                    ? BinaryPrimitives.ReadUInt32LittleEndian(data[24..])
                                    : BinaryPrimitives.ReadUInt32LittleEndian(data[32..]);
                                if (eof == 1)
                                    FlashedPartitions.Add(id);
                                Respond(0x66, 0);
                                break;
                            }
                        default:
                            Respond(0x66, 0);
                            break;
                    }
                    break;
                case 0x67:
                    if (sub is 1 or 2)
                    {
                        RebootRequested = true;
                        _commandMode = false;
                    }
                    Respond(0x67, 0);
                    break;
                case 0x6a:
                    SuperSizeChecked = a0;
                    Respond(0x6a, 0);
                    break;
                default:
                    Respond(Response.StatusFail, unchecked((uint)-1));
                    break;
            }
            return true;
        }
    }

    private bool UploadedPitPending { get; set; }

    public int Receive(Span<byte> data, int timeoutMs, bool retry)
    {
        lock (_lock)
        {
            if (!_outgoing.TryDequeue(out var msg))
                return retry ? -1 : 0;
            var n = Math.Min(msg.Length, data.Length);
            msg.AsSpan(0, n).CopyTo(data);
            return n;
        }
    }

    public void Dispose() { }

    private static class Response
    {
        public const uint StatusFail = 0xFFFFFFFF;
    }
}
