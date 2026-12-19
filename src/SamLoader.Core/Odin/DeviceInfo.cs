using System.Buffers.Binary;
using System.Text;

namespace SamLoader.Core.Odin;

/// <summary>
/// Diagnostic and identity information returned by the pre-handshake <c>DVIF</c> query.
/// </summary>
public sealed class DeviceInfo
{
    public string? Model { get; private set; }
    public string? SerialNumber { get; private set; }
    public int? StorageCapacityGb { get; private set; }
    public string? StorageVendor { get; private set; }
    public string? StorageFirmwareVersion { get; private set; }
    public string? StorageProductName { get; private set; }
    public string? ProvisioningStatus { get; private set; }
    public string? SalesCode { get; private set; }
    public string? BootloaderVersion { get; private set; }

    /// <summary>
    /// The bootloader revision ("bit"). DVIF's <c>VER</c> holds it as a plain number (SM-T505 with
    /// T505XXS8CXG1 reports "8"); a full bootloader string is decoded as a fallback.
    /// </summary>
    public int? BootloaderRevision =>
        int.TryParse(BootloaderVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bit)
            ? bit
            : Fus.FirmwareVersion.TryParse(BootloaderVersion ?? "")?.BootloaderRevision;
    public int? Temperature { get; private set; }
    public Dictionary<string, string> RawProperties { get; } = new();

    /// <summary>Parses <c>@#KEY1=VALUE1;KEY2=VALUE2;...;</c>.</summary>
    public static DeviceInfo Parse(string response)
    {
        var trimmed = response.Trim();
        var idx = trimmed.IndexOf("@#", StringComparison.Ordinal);
        var payload = idx >= 0 ? trimmed[(idx + 2)..] : trimmed;

        var info = new DeviceInfo();
        var foundAny = false;
        foreach (var raw in payload.Split(';'))
        {
            var token = raw.Trim();
            var eq = token.IndexOf('=');
            if (token.Length == 0 || eq < 0)
                continue;
            var key = token[..eq].Trim();
            var val = token[(eq + 1)..].Trim();
            if (key.Length == 0)
                continue;

            foundAny = true;
            info.RawProperties[key] = val;
            if (val.Length == 0)
                continue;

            switch (key)
            {
                case "MODEL": info.Model = val; break;
                case "UN": info.SerialNumber = val; break;
                case "CAPA": info.StorageCapacityGb = int.TryParse(val, out var c) ? c : null; break;
                case "VENDOR": info.StorageVendor = val; break;
                case "FWVER": info.StorageFirmwareVersion = val; break;
                case "PRODUCT": info.StorageProductName = val; break;
                case "PROV": info.ProvisioningStatus = val; break;
                case "SALES": info.SalesCode = val; break;
                case "VER": info.BootloaderVersion = val; break;
                case "TMU_TEMP": info.Temperature = int.TryParse(val, out var t) ? t : null; break;
            }
        }

        if (!foundAny)
            throw new OdinException("Device information is not available on this device.");
        return info;
    }

    /// <summary>JSON compatible with <c>odin4 -i</c>.</summary>
    public string ToJson() =>
        $"{{\"modelName\":\"{Model ?? ""}\",\"serialNumber\":\"{SerialNumber ?? ""}\"}}";

    public string StorageDescription
    {
        get
        {
            if (StorageCapacityGb is not { } capa)
                return StorageVendor ?? "";
            var sb = new StringBuilder($"{capa} GB");
            if (StorageVendor != null) sb.Append(' ').Append(StorageVendor);
            if (StorageProductName != null) sb.Append(' ').Append(StorageProductName);
            if (StorageFirmwareVersion != null) sb.Append(" (FW: ").Append(StorageFirmwareVersion).Append(')');
            return sb.ToString();
        }
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Model != null) sb.AppendLine($"  Model:               {Model}");
        if (SerialNumber != null) sb.AppendLine($"  Serial Number:       {SerialNumber}");
        if (BootloaderVersion != null) sb.AppendLine($"  Bootloader Version:  {BootloaderVersion}");
        if (SalesCode != null) sb.AppendLine($"  Sales Code:          {SalesCode}");
        if (StorageCapacityGb != null) sb.AppendLine($"  Storage:             {StorageDescription}");
        else if (StorageVendor != null) sb.AppendLine($"  Storage Vendor:      {StorageVendor}");
        if (ProvisioningStatus != null) sb.AppendLine($"  Provisioning:        {ProvisioningStatus}");
        if (Temperature != null) sb.AppendLine($"  Temperature:         {Temperature}°C");
        return sb.ToString();
    }
}

/// <summary>Device information returned by the in-session binary protocol (opcode 0x69).</summary>
public sealed class SessionDeviceInfo
{
    public string? Model { get; private set; }
    public string? UniqueNumber { get; private set; }
    public string? SalesCode { get; private set; }
    public string? Carrier { get; private set; }
    public Dictionary<uint, byte[]> RawEntries { get; } = new();

    public static SessionDeviceInfo Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
            throw new OdinException("Device information is not available on this device.");
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (magic != 0x12345678)
            throw new OdinException($"Failed to parse device information: Invalid session device info magic: 0x{magic:X8}");

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var info = new SessionDeviceInfo();
        var offset = 8;
        for (var i = 0; i < count && offset + 12 <= data.Length; i++)
        {
            var tag = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            var entryOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            var entryLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 8)..]);
            offset += 12;

            var abs = 8 + entryOffset;
            if (abs < 0 || abs >= data.Length)
                continue;
            var entry = data.Slice(abs, Math.Min(data.Length - abs, entryLen)).ToArray();
            var end = Array.IndexOf(entry, (byte)0);
            var str = Encoding.UTF8.GetString(entry, 0, end < 0 ? entry.Length : end).Trim();
            switch (tag)
            {
                case 0: info.Model = str; break;
                case 1: info.UniqueNumber = str; break;
                case 2: info.SalesCode = str; break;
                case 3: info.Carrier = str; break;
            }
            info.RawEntries[tag] = entry;
        }
        return info;
    }
}
