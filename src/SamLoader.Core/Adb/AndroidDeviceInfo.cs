using System.Text.RegularExpressions;
using SamLoader.Core.Fus;

namespace SamLoader.Core.Adb;

/// <summary>
/// What a normally booted Samsung device reports through <c>getprop</c>. Everything is optional:
/// property names differ between Android and One UI versions.
/// </summary>
public sealed partial record AndroidDeviceInfo
{
    public string Serial { get; init; } = "";
    public string? Manufacturer { get; init; }

    /// <summary>Model number, e.g. SM-S931B.</summary>
    public string? Model { get; init; }

    /// <summary>Active CSC / sales code, e.g. DBT or EUX. Usable as FUS region.</summary>
    public string? SalesCode { get; init; }

    /// <summary>Installed AP version, e.g. S931BXXUDDZJB.</summary>
    public string? Pda { get; init; }

    /// <summary>Installed CSC version, e.g. S931BOXMDDZJB.</summary>
    public string? CscVersion { get; init; }

    /// <summary>Installed modem (CP) version.</summary>
    public string? Baseband { get; init; }

    /// <summary>Installed bootloader version, e.g. S931BXXUDDZJB. Its 5th-to-last character is the bit.</summary>
    public string? Bootloader { get; init; }

    public string? AndroidVersion { get; init; }

    /// <summary>Exact security patch level, e.g. 2026-10-01.</summary>
    public string? SecurityPatch { get; init; }

    /// <summary>
    /// The device runs a custom ROM instead of Samsung's firmware (LineageOS and its forks, or a Samsung device
    /// without <c>ro.build.PDA</c>). Keeping data cannot work when flashing stock firmware over it.
    /// </summary>
    public bool IsCustomRom { get; init; }

    /// <summary>Name and version of the custom ROM when it says so, e.g. "LineageOS 22.1".</summary>
    public string? CustomRomName { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();

    public bool IsSamsung => string.Equals(Manufacturer, "samsung", StringComparison.OrdinalIgnoreCase);

    /// <summary>Bootloader revision ("bit") of the installed bootloader, if known.</summary>
    public int? BootloaderRevision =>
        (FirmwareVersion.TryParse(Bootloader) ?? FirmwareVersion.TryParse(Pda))?.BootloaderRevision;

    /// <summary>The full four-part version as FUS uses it (PDA/CSC/CP/PDA), when all parts are known.</summary>
    public string? FullVersion => Pda != null && CscVersion != null
        ? $"{Pda}/{CscVersion}/{Baseband ?? Pda}/{Pda}"
        : null;

    /// <summary>The getprop names, in order of preference (they differ across One UI versions).</summary>
    private static readonly string[] SalesCodeProps =
        ["ro.csc.sales_code", "persist.omc.sales_code", "ro.boot.sales_code", "ril.sales_code", "ro.boot.carrierid"];

    private static readonly string[] CscVersionProps = ["ril.official_cscver", "ro.omc.build.version", "ro.csc.version"];

    public static AndroidDeviceInfo FromGetprop(string serial, string getpropOutput)
    {
        var props = ParseGetprop(getpropOutput);
        string? Get(params string[] names) =>
            names.Select(n => props.GetValueOrDefault(n)?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

        var model = Get("ro.product.model", "ro.product.vendor.model");
        var manufacturer = Get("ro.product.manufacturer", "ro.product.vendor.manufacturer");
        var pda = Get("ro.build.PDA");
        var lineage = Get("ro.lineage.build.version", "ro.lineage.version");
        var romName = lineage != null ? $"LineageOS {lineage}" : Get("ro.modversion");
        return new AndroidDeviceInfo
        {
            IsCustomRom = romName != null
                          || (pda == null && string.Equals(manufacturer, "samsung", StringComparison.OrdinalIgnoreCase)),
            CustomRomName = romName,
            Serial = serial,
            Manufacturer = manufacturer,
            Model = model?.ToUpperInvariant(),
            SalesCode = Get(SalesCodeProps)?.ToUpperInvariant(),
            Pda = pda,
            CscVersion = Get(CscVersionProps),
            Baseband = Get("gsm.version.baseband")?.Split(',')[0],
            Bootloader = Get("ro.boot.bootloader", "ro.bootloader"),
            AndroidVersion = Get("ro.build.version.release"),
            SecurityPatch = Get("ro.build.version.security_patch"),
            Properties = props,
        };
    }

    /// <summary>Parses lines like <c>[ro.product.model]: [SM-S931B]</c>.</summary>
    public static Dictionary<string, string> ParseGetprop(string text)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in GetpropLine().Matches(text))
            props[m.Groups[1].Value] = m.Groups[2].Value;
        return props;
    }

    [GeneratedRegex(@"^\[([^\]]+)\]:\s*\[(.*)\]\s*$", RegexOptions.Multiline)]
    private static partial Regex GetpropLine();
}
