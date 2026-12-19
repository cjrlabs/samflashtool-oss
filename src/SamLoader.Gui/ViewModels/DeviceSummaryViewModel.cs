using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SamLoader.Gui.Resources;

namespace SamLoader.Gui.ViewModels;

/// <summary>How the device is connected right now.</summary>
public enum DeviceMode
{
    None,

    /// <summary>Booted normally, USB debugging allowed.</summary>
    Adb,

    /// <summary>Booted normally, the device still has to allow USB debugging.</summary>
    AdbUnauthorized,

    /// <summary>Download mode (Odin), COM port of the Samsung driver.</summary>
    Download,
}

/// <summary>
/// The one device the app works with, as the sidebar, the start page and the flow show it. Combines the ADB
/// watcher (normal boot) and the download-mode poller.
/// </summary>
public sealed partial class DeviceSummaryViewModel : ObservableObject
{
    private readonly AdbViewModel _adb;
    private readonly DeviceViewModel _device;

    /// <summary>The last device seen over ADB: it still describes the device after it restarted into download mode.</summary>
    private Core.Adb.AndroidDeviceInfo? _lastAdb;

    public DeviceSummaryViewModel(AdbViewModel adb, DeviceViewModel device)
    {
        _adb = adb;
        _device = device;
        _adb.PropertyChanged += OnSourceChanged;
        _device.PropertyChanged += OnSourceChanged;
        Refresh();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDevice), nameof(IsOk), nameof(IsAttention), nameof(IsAdb), nameof(IsDownloadMode))]
    private DeviceMode _mode;

    [ObservableProperty]
    private string _title = Strings.SummaryNoDevice;

    [ObservableProperty]
    private string _subtitle = Strings.SummaryNoDeviceHint;

    /// <summary>Model number, e.g. "SM-S931B", when known.</summary>
    [ObservableProperty]
    private string? _model;

    /// <summary>Region / CSC, e.g. "DBT", when known.</summary>
    [ObservableProperty]
    private string? _region;

    /// <summary>Installed firmware (PDA), only known over ADB.</summary>
    [ObservableProperty]
    private string? _installedPda;

    [ObservableProperty]
    private int? _bootloaderRevision;

    /// <summary>The device runs a custom ROM (known from ADB, kept while the model stays the same).</summary>
    [ObservableProperty]
    private bool _isCustomRom;

    /// <summary>"LineageOS 22.1", or "Custom ROM" when the ROM does not say what it is.</summary>
    [ObservableProperty]
    private string? _customRomLabel;

    public bool HasDevice => Mode != DeviceMode.None;
    public bool IsOk => Mode is DeviceMode.Adb or DeviceMode.Download;
    public bool IsAttention => Mode == DeviceMode.AdbUnauthorized;
    public bool IsAdb => Mode == DeviceMode.Adb;
    public bool IsDownloadMode => Mode == DeviceMode.Download;

    /// <summary>Model and region are known, so the matching firmware can be looked up.</summary>
    public bool CanSuggestFirmware => !string.IsNullOrEmpty(Model) && !string.IsNullOrEmpty(Region);

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AdbViewModel.Device) or nameof(AdbViewModel.State)
            or nameof(DeviceViewModel.IsConnected) or nameof(DeviceViewModel.ConnectionStatus)
            or nameof(DeviceViewModel.LastDownloadModeInfo))
            Refresh();
    }

    private void Refresh()
    {
        if (_adb.Device is { } adb)
        {
            _lastAdb = adb;
            Mode = DeviceMode.Adb;
            Model = adb.Model;
            Region = adb.SalesCode;
            InstalledPda = adb.Pda;
            BootloaderRevision = adb.BootloaderRevision;
            Title = adb.Model ?? Strings.SummaryAndroidDevice;
            SetCustomRom(adb);
            Subtitle = Join(Strings.SummaryModeAdb, IsCustomRom ? CustomRomLabel : adb.SalesCode);
        }
        else if (_adb.State == AdbState.Unauthorized)
        {
            Mode = DeviceMode.AdbUnauthorized;
            Model = Region = InstalledPda = null;
            BootloaderRevision = null;
            Title = Strings.SummaryAndroidDevice;
            Subtitle = Strings.SummaryModeUnauthorized;
            SetCustomRom(null);
        }
        else if (_device.IsConnected)
        {
            var info = _device.LastDownloadModeInfo;
            Mode = DeviceMode.Download;
            Model = info?.Model;
            Region = info?.SalesCode;
            InstalledPda = null;
            BootloaderRevision = info?.BootloaderRevision;
            Title = info?.Model ?? Strings.SummaryDownloadDevice;
            var known = _lastAdb != null && info?.Model != null
                        && string.Equals(_lastAdb.Model, info.Model, StringComparison.OrdinalIgnoreCase);
            SetCustomRom(known ? _lastAdb : null);
            Subtitle = Join(Strings.SummaryModeDownload, info?.SalesCode);
        }
        else
        {
            Mode = DeviceMode.None;
            Model = Region = InstalledPda = null;
            BootloaderRevision = null;
            Title = Strings.SummaryNoDevice;
            Subtitle = Strings.SummaryNoDeviceHint;
            SetCustomRom(null);
        }
        OnPropertyChanged(nameof(CanSuggestFirmware));
    }

    private void SetCustomRom(Core.Adb.AndroidDeviceInfo? info)
    {
        IsCustomRom = info?.IsCustomRom == true;
        CustomRomLabel = IsCustomRom ? info!.CustomRomName ?? Strings.SummaryCustomRom : null;
    }

    private static string Join(string mode, string? region) =>
        string.IsNullOrEmpty(region) ? mode : $"{mode} · {region}";
}
