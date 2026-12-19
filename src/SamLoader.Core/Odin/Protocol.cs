using System.Buffers.Binary;
using SamLoader.Core.Pit;

namespace SamLoader.Core.Odin;

/// <summary>
/// Samsung Odin protocol command wire format.
/// </summary>
/// <remarks>
/// Flashing is structured into three layers:
/// <list type="number">
/// <item>Control layer: fixed-size 1024-byte command packets; the bootloader replies with an
/// 8-byte response <c>(command_echo, value_or_status)</c>.</item>
/// <item>Slices: staging buffers bounded by device RAM (30 MB), announced, streamed in chunks and
/// committed with a <c>0x66</c> end command.</item>
/// <item>Chunks: USB transport units negotiated via the packet size command (1 MB or 128 KB),
/// each acknowledged with <c>(0x00, chunk_index)</c>.</item>
/// </list>
/// </remarks>
internal sealed class Command
{
    public const uint StreamingChunkAck = 0x00;
    public const uint CmdSessionInit = 0x64;
    public const uint CmdPit = 0x65;
    public const uint CmdTransmit = 0x66;
    public const uint CmdCloseConnection = 0x67;
    public const uint CmdDevInfo = 0x69;
    public const uint CmdDdp = 0x6a;

    public const int PacketLength = 1024;

    private readonly uint[] _words;
    private readonly ulong? _u64Arg;

    public uint Opcode { get; }
    public uint SubCommand { get; }
    public string Name { get; }

    private Command(string name, uint opcode, uint sub, params uint[] args)
    {
        Name = name;
        Opcode = opcode;
        SubCommand = sub;
        _words = args;
    }

    private Command(string name, uint opcode, uint sub, ulong arg)
    {
        Name = name;
        Opcode = opcode;
        SubCommand = sub;
        _words = [];
        _u64Arg = arg;
    }

    /// <summary>The response opcode the device echoes back for this command.</summary>
    public uint ExpectedResponseType => Opcode;

    public byte[] Pack()
    {
        var buf = new byte[PacketLength];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, Opcode);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], SubCommand);
        var offset = 8;
        if (_u64Arg is { } v)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(s[offset..], v);
        }
        else
        {
            foreach (var w in _words)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(s[offset..], w);
                offset += 4;
            }
        }
        return buf;
    }

    public override string ToString() =>
        $"{Name} [0x{Opcode:X2}/{SubCommand}" +
        (_u64Arg is { } v ? $" {v}" : _words.Length > 0 ? " " + string.Join(", ", _words.Select(w => $"0x{w:X}")) : "") + "]";

    // --- Session (0x64) ---
    public static Command BeginSession() => new("Session.Begin", CmdSessionInit, 0, 0x05u);
    public static Command TotalBytes(ulong total) => new("Session.TotalBytes", CmdSessionInit, 2, total);
    public static Command PacketSize(uint size) => new("Session.PacketSize", CmdSessionInit, 5, size);
    public static Command NandErase() => new("Session.NandErase", CmdSessionInit, 7);

    public static Command SalesCode(ReadOnlySpan<byte> code) =>
        new("Session.SalesCode", CmdSessionInit, 9, code[0], code[1], code[2]);

    // --- PIT (0x65) ---
    public static Command PitFlash() => new("Pit.Flash", CmdPit, 0);
    public static Command PitDump() => new("Pit.Dump", CmdPit, 1);
    public static Command PitSlice(uint value) => new("Pit.Slice", CmdPit, 2, value);
    public static Command PitEnd(uint size) => new("Pit.End", CmdPit, 3, size);

    // --- Transmit (0x66) ---
    public static Command TransmitFlash(bool lz4) =>
        lz4 ? new("Transmit.Lz4Flash", CmdTransmit, 5) : new("Transmit.Flash", CmdTransmit, 0);

    /// <summary>Raw slice announcement; the size is rounded up to a 128 KB boundary like odin4.</summary>
    public static Command StartSlice(uint sliceByteCount)
    {
        var aligned = (uint)(((ulong)sliceByteCount + 0x1FFFF) & ~0x1FFFFUL);
        return new("Transmit.Slice", CmdTransmit, 2, aligned);
    }

    public static Command StartLz4Slice(uint compressedSize, uint uncompressedSize) =>
        new("Transmit.Lz4Slice", CmdTransmit, 6, compressedSize, uncompressedSize);

    /// <summary>Commits a staged slice to storage.</summary>
    public static Command CommitSlice(uint sliceSize, PitEntry entry, bool isEndOfFile, bool lz4, uint protocolVersion)
    {
        var eof = isEndOfFile ? 1u : 0u;
        uint[] commit = protocolVersion >= 3 || entry.BinaryType == BinaryType.ApplicationProcessor
            // Modern unified layout (magic 0)
            ? [0, sliceSize, (uint)entry.BinaryType, (uint)entry.DeviceType, entry.PartitionId, eof]
            // Legacy Odin 3 / Heimdall layout for CP/modem partitions (magic 1)
            : [1, sliceSize, (uint)entry.BinaryType, (uint)entry.DeviceType, eof, 0, entry.PartitionId];
        return lz4
            ? new("Transmit.Lz4End", CmdTransmit, 7, commit)
            : new("Transmit.End", CmdTransmit, 3, commit);
    }

    // --- Close connection (0x67) ---
    public static Command CloseConnection() => new("Close", CmdCloseConnection, 0);
    public static Command RebootDevice() => new("Close.Reboot", CmdCloseConnection, 1);
    public static Command RebootToDownload() => new("Close.RebootDownload", CmdCloseConnection, 2);

    // --- Device info (0x69) ---
    public static Command DeviceInfoDump() => new("DevInfo.Dump", CmdDevInfo, 0);
    public static Command DeviceInfoSlice(uint slice) => new("DevInfo.Slice", CmdDevInfo, 1, slice);
    public static Command DeviceInfoEnd() => new("DevInfo.End", CmdDevInfo, 2);

    // --- Dynamic partitions (0x6a) ---
    public static Command CheckSuperSize(uint superUsedSize) => new("Ddp.CheckSuperSize", CmdDdp, 0, superUsedSize);
}

/// <summary>8-byte response returned by the LOKE bootloader.</summary>
internal readonly record struct Response(uint ResponseType, uint Value)
{
    public const int Size = 8;
    public const uint StatusFail = 0xFFFFFFFF;

    public static Response Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length != Size)
            throw new OdinException(
                $"Incorrect response size received - expected size = {Size}, received size = {buffer.Length}.");
        return new Response(BinaryPrimitives.ReadUInt32LittleEndian(buffer),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]));
    }

    public bool IsFail => ResponseType == StatusFail;
    public int SignedValue => unchecked((int)Value);

    public override string ToString() => $"Response(type=0x{ResponseType:X2}, value=0x{Value:X})";
}
