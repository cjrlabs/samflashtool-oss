using System.Buffers.Binary;
using System.Text;

namespace SamLoader.Core.Pit;

/// <summary>Target processor for a binary image.</summary>
public enum BinaryType : uint
{
    /// <summary>Application processor (AP / system firmware).</summary>
    ApplicationProcessor = 0,

    /// <summary>Communication processor (CP / modem baseband).</summary>
    CommunicationProcessor = 1,
}

/// <summary>Physical flash/storage media type.</summary>
public enum DeviceType : uint
{
    OneNand = 0,
    File = 1,

    /// <summary>MMC / eMMC (512 byte sectors).</summary>
    Mmc = 2,
    All = 3,

    /// <summary>Universal Flash Storage (4096 byte sectors).</summary>
    Ufs = 8,
}

/// <summary>Raised when PIT data cannot be parsed.</summary>
public sealed class PitParseException(string message) : Exception(message);

/// <summary>An individual partition entry of the Partition Information Table.</summary>
public sealed class PitEntry
{
    internal const int Size = 132;
    private const int NameLength = 32;

    public BinaryType BinaryType { get; set; }
    public DeviceType DeviceType { get; set; }
    public uint PartitionId { get; set; }
    public uint Attributes { get; set; }
    public uint UpdateAttributes { get; set; }
    public uint StartBlock { get; set; }
    public uint BlockCount { get; set; }
    public uint FileOffset { get; set; }
    public uint FileSize { get; set; }

    // Raw fixed-size fields are kept so that packing reproduces the input byte-for-byte.
    internal byte[] PartitionNameRaw { get; set; } = new byte[NameLength];
    internal byte[] FlashFilenameRaw { get; set; } = new byte[NameLength];
    internal byte[] FotaFilenameRaw { get; set; } = new byte[NameLength];

    public string PartitionName
    {
        get => FixedString.Decode(PartitionNameRaw);
        set => PartitionNameRaw = FixedString.Encode(value, NameLength);
    }

    public string FlashFilename
    {
        get => FixedString.Decode(FlashFilenameRaw);
        set => FlashFilenameRaw = FixedString.Encode(value, NameLength);
    }

    public string FotaFilename
    {
        get => FixedString.Decode(FotaFilenameRaw);
        set => FotaFilenameRaw = FixedString.Encode(value, NameLength);
    }

    /// <summary>Whether the partition is writable.</summary>
    public bool IsWritable => (Attributes & 1) != 0;

    /// <summary>Whether the partition uses Samsung's sector translation layer.</summary>
    public bool IsStl => (Attributes & 2) != 0;

    /// <summary>Whether the partition is updated via FOTA.</summary>
    public bool IsFota => (UpdateAttributes & 1) != 0;

    /// <summary>Whether the partition is cryptographically secured.</summary>
    public bool IsSecure => (UpdateAttributes & 2) != 0;

    /// <summary>Partition size in bytes (MMC: 512 B sectors, UFS: 4096 B sectors, else 0).</summary>
    public long PartitionSize => DeviceType switch
    {
        DeviceType.Mmc => 512L * BlockCount,
        DeviceType.Ufs => 4096L * BlockCount,
        _ => 0,
    };

    public string BinaryTypeName => BinaryType switch
    {
        BinaryType.ApplicationProcessor => "AP",
        BinaryType.CommunicationProcessor => "CP",
        _ => "?",
    };

    public string DeviceTypeName => DeviceType switch
    {
        DeviceType.OneNand => "OneNAND",
        DeviceType.File => "File/FAT",
        DeviceType.Mmc => "MMC",
        DeviceType.All => "All (?)",
        DeviceType.Ufs => "UFS",
        _ => "Unknown",
    };

    public string AttributesDescription => (IsStl ? "STL " : "") + (IsWritable ? "Read/Write" : "Read-Only");

    public string UpdateAttributesDescription
    {
        get
        {
            if (UpdateAttributes == 0) return "";
            if (IsFota) return IsSecure ? "FOTA, Secure" : "FOTA";
            return IsSecure ? "Secure" : "";
        }
    }

    internal static PitEntry Read(ReadOnlySpan<byte> s)
    {
        var binaryType = BinaryPrimitives.ReadUInt32LittleEndian(s);
        if (binaryType > 1)
            throw new PitParseException($"Invalid binary type {binaryType}");
        var deviceType = BinaryPrimitives.ReadUInt32LittleEndian(s[4..]);
        if (deviceType is not (0 or 1 or 2 or 3 or 8))
            throw new PitParseException($"Invalid device type {deviceType}");

        return new PitEntry
        {
            BinaryType = (BinaryType)binaryType,
            DeviceType = (DeviceType)deviceType,
            PartitionId = BinaryPrimitives.ReadUInt32LittleEndian(s[8..]),
            Attributes = BinaryPrimitives.ReadUInt32LittleEndian(s[12..]),
            UpdateAttributes = BinaryPrimitives.ReadUInt32LittleEndian(s[16..]),
            StartBlock = BinaryPrimitives.ReadUInt32LittleEndian(s[20..]),
            BlockCount = BinaryPrimitives.ReadUInt32LittleEndian(s[24..]),
            FileOffset = BinaryPrimitives.ReadUInt32LittleEndian(s[28..]),
            FileSize = BinaryPrimitives.ReadUInt32LittleEndian(s[32..]),
            PartitionNameRaw = s.Slice(36, NameLength).ToArray(),
            FlashFilenameRaw = s.Slice(68, NameLength).ToArray(),
            FotaFilenameRaw = s.Slice(100, NameLength).ToArray(),
        };
    }

    internal void Write(Span<byte> s)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(s, (uint)BinaryType);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], (uint)DeviceType);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], PartitionId);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], Attributes);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], UpdateAttributes);
        BinaryPrimitives.WriteUInt32LittleEndian(s[20..], StartBlock);
        BinaryPrimitives.WriteUInt32LittleEndian(s[24..], BlockCount);
        BinaryPrimitives.WriteUInt32LittleEndian(s[28..], FileOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(s[32..], FileSize);
        PartitionNameRaw.CopyTo(s[36..]);
        FlashFilenameRaw.CopyTo(s[68..]);
        FotaFilenameRaw.CopyTo(s[100..]);
    }
}

internal static class FixedString
{
    public static string Decode(ReadOnlySpan<byte> data)
    {
        var nul = data.IndexOf((byte)0);
        return Encoding.UTF8.GetString(nul >= 0 ? data[..nul] : data);
    }

    public static byte[] Encode(string value, int length)
    {
        var result = new byte[length];
        var bytes = Encoding.UTF8.GetBytes(value);
        Array.Copy(bytes, result, Math.Min(bytes.Length, length));
        return result;
    }
}

/// <summary>A parsed Samsung Partition Information Table (PIT).</summary>
public sealed class PitData
{
    private const uint FileIdentifier = 0x12349876;
    private const int HeaderSize = 28;

    private byte[] _projectNameRaw = new byte[8];
    private byte[] _cpuBlIdRaw = new byte[8];

    /// <summary>Device project name (validated by the bootloader).</summary>
    public string ProjectName => FixedString.Decode(_projectNameRaw);

    /// <summary>CPU / bootloader target tag.</summary>
    public string CpuBootloaderId => FixedString.Decode(_cpuBlIdRaw);

    /// <summary>Logical unit count.</summary>
    public ushort LuCount { get; private set; }

    public List<PitEntry> Entries { get; } = [];

    /// <summary>Parses binary PIT data. Trailing data (e.g. a signature) is ignored.</summary>
    public static PitData Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
            throw new PitParseException("Buffer too small for PIT header");

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var entryCount = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var expected = HeaderSize + (long)entryCount * PitEntry.Size;
        if (data.Length < expected)
            throw new PitParseException(
                $"Buffer size ({data.Length}) is smaller than declared PIT size ({expected})");
        if (magic != FileIdentifier)
            throw new PitParseException($"Invalid PIT magic 0x{magic:X8}");

        var pit = new PitData
        {
            _projectNameRaw = data.Slice(8, 8).ToArray(),
            _cpuBlIdRaw = data.Slice(16, 8).ToArray(),
            LuCount = BinaryPrimitives.ReadUInt16LittleEndian(data[24..]),
        };
        for (var i = 0; i < entryCount; i++)
            pit.Entries.Add(PitEntry.Read(data.Slice(HeaderSize + i * PitEntry.Size, PitEntry.Size)));
        return pit;
    }

    public static PitData Load(string path) => Parse(File.ReadAllBytes(path));

    public PitEntry? FindByName(string name) => Entries.FirstOrDefault(e => e.PartitionName == name);

    public PitEntry? FindById(uint id) => Entries.FirstOrDefault(e => e.PartitionId == id);

    public PitEntry? FindByFlashFilename(string filename) =>
        Entries.FirstOrDefault(e => string.Equals(e.FlashFilename, filename, StringComparison.OrdinalIgnoreCase));

    /// <summary>Serializes the PIT back into its binary form.</summary>
    public byte[] Pack()
    {
        var result = new byte[HeaderSize + Entries.Count * PitEntry.Size];
        var s = result.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, FileIdentifier);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], (uint)Entries.Count);
        _projectNameRaw.CopyTo(s[8..]);
        _cpuBlIdRaw.CopyTo(s[16..]);
        BinaryPrimitives.WriteUInt16LittleEndian(s[24..], LuCount);
        for (var i = 0; i < Entries.Count; i++)
            Entries[i].Write(s.Slice(HeaderSize + i * PitEntry.Size, PitEntry.Size));
        return result;
    }

    /// <summary>Formats the PIT in the same human readable layout as samloader / Heimdall.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.AppendLine("--- PIT Header ---");
        sb.AppendLine($"Entry Count: {Entries.Count}");
        sb.AppendLine($"Project Name: {ProjectName}");
        sb.AppendLine($"CPU/bootloader tag: {CpuBootloaderId}");
        sb.AppendLine($"Logic unit count: {LuCount}");

        for (var i = 0; i < Entries.Count; i++)
        {
            var e = Entries[i];
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine($"--- Entry #{i} ---");
            sb.AppendLine($"Binary Type: {(uint)e.BinaryType} ({e.BinaryTypeName})");
            sb.AppendLine($"Device Type: {(uint)e.DeviceType} ({e.DeviceTypeName})");
            sb.AppendLine($"Partition ID: {e.PartitionId}");
            sb.AppendLine($"Attributes: {e.Attributes} ({e.AttributesDescription})");
            var upd = e.UpdateAttributesDescription;
            sb.AppendLine($"Update Attributes: {e.UpdateAttributes}{(upd.Length > 0 ? $" ({upd})" : "")}");
            sb.AppendLine($"Start Block: {e.StartBlock}");
            sb.AppendLine($"Partition Block Count: {e.BlockCount}");
            sb.AppendLine($"File Offset (Obsolete): {e.FileOffset}");
            sb.AppendLine($"File Size (Obsolete): {e.FileSize}");
            sb.AppendLine($"Partition Name: {e.PartitionName}");
            sb.AppendLine($"Flash Filename: {e.FlashFilename}");
            sb.AppendLine($"FOTA Filename: {e.FotaFilename}");
        }
        sb.AppendLine();
        return sb.ToString();
    }
}
