using System.Globalization;
using System.Text;
using SamLoader.Core.Fus;
using SamLoader.Gui.Resources;
using SamLoader.Gui.ViewModels;

namespace SamLoader.Gui.Services;

/// <summary>What is installed on the connected device (from ADB or download mode), as far as known.</summary>
public sealed record InstalledFirmware(string? Pda, int? BootloaderRevision);

/// <summary>Plain-language descriptions of a firmware version for the UI.</summary>
public static class FirmwareText
{
    private static readonly CompositeFormat AndroidFormat = CompositeFormat.Parse(Strings.FwAndroidFormat);
    private static readonly CompositeFormat BootloaderFormat = CompositeFormat.Parse(Strings.FwBootloaderFormat);
    private static readonly CompositeFormat DowngradeFormat = CompositeFormat.Parse(Strings.FwDowngradeBlockedFormat);
    private static readonly CompositeFormat BitFormat = CompositeFormat.Parse(Strings.FwBitFormat);
    private static readonly CompositeFormat ReleasedFormat = CompositeFormat.Parse(Strings.FwReleasedFormat);

    /// <summary>Title, detail line and badge for one entry of the version list.</summary>
    public static VersionItem Describe(string version, FirmwareReleaseInfo? release, InstalledFirmware? installed,
        bool isLatest, bool isBeta)
    {
        var v = FirmwareVersion.TryParse(version);
        var pda = version.Split('/')[0];
        string title;
        if (v == null)
            title = pda;
        else if (release?.AndroidVersion is { } android)
            title = $"{string.Format(CultureInfo.CurrentCulture, AndroidFormat, android)} · {BuildMonth(v)}";
        else
            title = BuildMonth(v);
        if (isBeta)
            title = $"{Strings.VersionBeta} · {title}";

        var detail = new List<string>();
        if (v != null)
        {
            if (Kind(v) is { } kind)
                detail.Add(kind);
            detail.Add(string.Format(CultureInfo.CurrentCulture, BitFormat, v.BootloaderRevision));
        }
        if (release?.ReleaseDate is { } date)
            detail.Add(string.Format(CultureInfo.CurrentCulture, ReleasedFormat, date.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)));

        var badge = v == null ? VersionBadge.None
            : IsBlocked(v, installed) ? VersionBadge.Blocked
            : IsInstalled(v, installed) ? VersionBadge.Installed
            : isBeta ? VersionBadge.Beta
            : isLatest ? VersionBadge.Latest
            : installed?.BootloaderRevision != null ? VersionBadge.Installable
            : VersionBadge.None;
        return new VersionItem(version, isLatest, isBeta, title, string.Join(" · ", detail), badge);
    }

    /// <summary>The details card: what exactly is being downloaded.</summary>
    public static string Details(string version, string? displayName, int? androidVersion, DateTime? released, long? size,
        InstalledFirmware? installed = null)
    {
        var v = FirmwareVersion.TryParse(version);
        var sb = new StringBuilder();
        void Line(string label, string? value) => sb.Append(label).Append(": ").AppendLine(value ?? Strings.FwUnknown);

        if (displayName != null)
            Line(Strings.FwInfoDevice, displayName);
        Line(Strings.FwInfoVersion, version.Split('/')[0]);
        Line(Strings.FwInfoAndroid, androidVersion?.ToString(CultureInfo.CurrentCulture));
        Line(Strings.FwInfoBootloader, v?.BootloaderRevision.ToString(CultureInfo.CurrentCulture));
        Line(Strings.FwInfoBuild, v == null ? null : BuildMonth(v));
        if (released is { } date)
            Line(Strings.FwInfoReleased, date.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
        Line(Strings.FwInfoKind, v == null ? null : Kind(v));
        if (size is { } bytes)
            Line(Strings.FwInfoSize, Format.Bytes(bytes));
        if (installed?.Pda is { } pda)
            Line(Strings.FwInfoInstalled, installed.BootloaderRevision is { } bit
                ? $"{pda} ({string.Format(CultureInfo.CurrentCulture, BootloaderFormat, bit)})"
                : pda);

        sb.AppendLine();
        if (v != null && IsBlocked(v, installed))
            sb.Append("⚠ ").AppendLine(string.Format(CultureInfo.CurrentCulture, DowngradeFormat, v.BootloaderRevision,
                installed!.BootloaderRevision)).AppendLine();
        else if (v != null && IsInstalled(v, installed))
            sb.Append("✓ ").AppendLine(Strings.FwAlreadyInstalled).AppendLine();
        sb.Append(Strings.FwInfoBootloaderHint);
        return sb.ToString();
    }

    /// <summary>Whether the device would reject this firmware (lower bootloader bit than installed).</summary>
    public static bool IsBlocked(string version, InstalledFirmware? installed) =>
        FirmwareVersion.TryParse(version) is { } v && IsBlocked(v, installed);

    private static bool IsBlocked(FirmwareVersion v, InstalledFirmware? installed) =>
        installed?.BootloaderRevision is { } deviceBit && v.BootloaderRevision < deviceBit;

    private static bool IsInstalled(FirmwareVersion v, InstalledFirmware? installed) =>
        installed?.Pda != null && string.Equals(installed.Pda, v.Pda, StringComparison.OrdinalIgnoreCase);

    private static string BuildMonth(FirmwareVersion v) =>
        new DateTime(v.Year, v.Month, 1).ToString("MMMM yyyy", CultureInfo.CurrentUICulture);

    private static string? Kind(FirmwareVersion v) => v.Kind switch
    {
        FirmwareUpdateKind.Feature => Strings.FwKindFeature,
        FirmwareUpdateKind.Security => Strings.FwKindSecurity,
        _ => null,
    };
}
