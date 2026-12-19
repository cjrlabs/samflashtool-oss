using System.Text.RegularExpressions;

namespace SamLoader.Core.Fus;

/// <summary>Kind of a firmware release, from the update-type letter in the version string.</summary>
public enum FirmwareUpdateKind
{
    Unknown,

    /// <summary>"U": feature update (may contain security fixes too).</summary>
    Feature,

    /// <summary>"S": security update only.</summary>
    Security,
}

/// <summary>
/// Decodes a Samsung build string such as <c>S931BXXUDDZJB</c>. The last six characters are fixed:
/// update type (U/S), bootloader revision ("bit", 1–9 then A=10, B=11, …), One UI major revision
/// (A = launch version, B = first major upgrade, …), year (A=2001 … Z=2026), month (A=Jan … L=Dec)
/// and build number. The bootloader revision matters most: a device only accepts firmware with the same
/// or a higher revision, and after installing a higher one there is no way back.
/// </summary>
public sealed partial record FirmwareVersion(
    string Pda,
    FirmwareUpdateKind Kind,
    int BootloaderRevision,
    int MajorRevision,
    int Year,
    int Month,
    char Build)
{
    /// <summary>Parses the PDA part of a version (anything after the first '/' is ignored).</summary>
    public static FirmwareVersion? TryParse(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;
        var pda = version.Split('/')[0].Trim().ToUpperInvariant();
        if (pda.Length < 8)
            return null;

        var tail = pda.AsSpan(pda.Length - 6);
        var kind = tail[0] switch
        {
            'U' => FirmwareUpdateKind.Feature,
            'S' => FirmwareUpdateKind.Security,
            _ => FirmwareUpdateKind.Unknown,
        };
        var bit = tail[1] switch
        {
            >= '0' and <= '9' => tail[1] - '0',
            >= 'A' and <= 'Z' => tail[1] - 'A' + 10,
            _ => -1,
        };
        var major = tail[2] is >= 'A' and <= 'Z' ? tail[2] - 'A' : -1;
        var year = tail[3] is >= 'A' and <= 'Z' ? 2001 + (tail[3] - 'A') : -1;
        var month = tail[4] is >= 'A' and <= 'L' ? tail[4] - 'A' + 1 : -1;
        if (bit < 0 || major < 0 || year < 0 || month < 0)
            return null;

        // Samsung started the letters at 2001; after Z (2026) they wrap around.
        if (year < 2015)
            year += 26;

        return new FirmwareVersion(pda, kind, bit, major, year, month, tail[5]);
    }

    /// <summary>The Android major version from a package file name such as <c>AP_…_meta_OS17.tar.md5</c>.</summary>
    public static int? AndroidVersionFromFileName(string? fileName)
    {
        if (fileName == null)
            return null;
        var m = OsSuffixRegex().Match(fileName);
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    /// <summary>The Android major version from FUS text such as <c>V(Android 15)</c> or <c>Android 16</c>.</summary>
    public static int? AndroidVersionFromOsName(string? osName)
    {
        if (osName == null)
            return null;
        var m = OsNameRegex().Match(osName);
        // Beta builds report a placeholder ("Android 99").
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) && v < 90 ? v : null;
    }

    [GeneratedRegex(@"_OS(\d{1,2})(?:\.|_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex OsSuffixRegex();

    [GeneratedRegex(@"Android\s*(\d{1,2})", RegexOptions.IgnoreCase)]
    private static partial Regex OsNameRegex();
}

/// <summary>What the server says about one release (from the FUS history or version.xml).</summary>
public sealed record FirmwareReleaseInfo(int? AndroidVersion, DateTime? ReleaseDate);
