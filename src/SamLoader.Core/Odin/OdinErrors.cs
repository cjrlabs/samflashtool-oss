namespace SamLoader.Core.Odin;

/// <summary>Errors occurring while communicating with a device using the Odin protocol.</summary>
public class OdinException : Exception
{
    public OdinException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>No compatible download-mode device was found.</summary>
public sealed class DeviceNotFoundException()
    : OdinException("Failed to detect compatible download-mode device.");

/// <summary>Error status reported by the Samsung LOKE bootloader.</summary>
public sealed class LokeException(int statusCode) : OdinException(Describe(statusCode))
{
    public int StatusCode { get; } = statusCode;

    public static string Describe(int code) => code switch
    {
        -2 or -20 => "Storage partition is write-protected (FAIL! WP) [code: -2]",
        -3 => "Flash block erase failure (FAIL! Erase) [code: -3]",
        -4 => "Flash storage write failure (FAIL! Write) [code: -4]",
        -5 => "Security or signature verification failure (FAIL! Auth) [code: -5]",
        -6 => "Image exceeds partition size limit (FAIL! Size) [code: -6]",
        -7 => "Corrupt filesystem or sparse image format error (FAIL! Ext4) [code: -7]",
        2 => "Binary rejected by device: invalid binary name (code: 2)",
        3 => "Partition table mismatch: PIT and GPT do not match (code: 3)",
        5 => "Image size exceeds partition boundary (code: 5)",
        14 => "Partition not found in device partition table (code: 14)",
        int.MinValue => "Unsupported storage device type (code: 0x80000000)",
        0 or -1 => $"LOKE returned general failure (FAIL!) [code: {code}]",
        _ => $"LOKE returned error status {code} (FAIL!)",
    };
}

/// <summary>Errors occurring in the high-level flashing pipeline.</summary>
public sealed class FlashException : Exception
{
    public FlashException(string message, Exception? inner = null) : base(message, inner) { }
}
