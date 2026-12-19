using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Core.Odin;
using SamLoader.Core.Usb;
using SamLoader.Gui.Resources;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

public sealed record BackendOption(UsbBackend Backend, string Name, string Description)
{
    public override string ToString() => Name;
}

public sealed record RebootOption(RebootMode Mode, string Name)
{
    public override string ToString() => Name;
}

public sealed record KeyValueRow(string Key, string Value);

/// <summary>
/// Connection settings, device detection and device actions. Also owns the global "busy" state
/// so that only one device/network operation runs at a time.
/// </summary>
public sealed partial class DeviceViewModel : ObservableObject
{
    private static readonly string AutoPort = Strings.DevicePortAuto;

    private readonly MainWindowViewModel _main;
    private readonly DispatcherTimer _pollTimer;
    private bool _polling;
    private bool _autoQueried;

    /// <summary>Whether the device is still in command mode from an earlier operation (reset on disconnect).</summary>
    private readonly DeviceProtocolState _protocolState = new();

    public IReadOnlyList<BackendOption> Backends { get; } =
    [
        new(UsbBackend.Vcom, Strings.BackendVcom, Strings.BackendVcomDesc),
        new(UsbBackend.Mock, Strings.BackendMock, Strings.BackendMockDesc),
    ];

    public static IReadOnlyList<RebootOption> RebootOptions { get; } =
    [
        new(RebootMode.Normal, Strings.RebootNormal),
        new(RebootMode.None, Strings.RebootStay),
        new(RebootMode.Download, Strings.RebootDownload),
    ];

    public ObservableCollection<string> SerialPorts { get; } = [AutoPort];
    public ObservableCollection<KeyValueRow> DeviceProperties { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVcom), nameof(BackendDescription))]
    private BackendOption _selectedBackend;

    [ObservableProperty]
    private string _selectedPort = AutoPort;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private string _connectionStatus = Strings.DownloadNoDeviceTitle;

    [ObservableProperty]
    private string? _backendWarning;

    [ObservableProperty]
    private RebootOption _pitRebootOption = RebootOptions[1];

    /// <summary>The last DVIF answer of a device in download mode (model, CSC, bootloader).</summary>
    [ObservableProperty]
    private DeviceInfo? _lastDownloadModeInfo;

    /// <summary>Whether a device in download mode is connected right now.</summary>
    public bool IsDownloadModeConnected => IsConnected;

    public bool IsVcom => SelectedBackend.Backend == UsbBackend.Vcom;
    public AdbViewModel Adb => _main.Adb;
    public MainWindowViewModel Main => _main;
    public DeviceSummaryViewModel Summary => _main.Summary;
    public string BackendDescription => SelectedBackend.Description;

    public DeviceViewModel(MainWindowViewModel main, AppSettings settings)
    {
        _main = main;
        _selectedBackend = Backends.FirstOrDefault(b => b.Backend == settings.Backend) ?? Backends[0];
        RefreshPorts();
        if (settings.SerialPort != null && SerialPorts.Contains(settings.SerialPort))
            SelectedPort = settings.SerialPort;
        CheckBackend();

        _pollTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, async (_, _) => await PollAsync());
        _pollTimer.Start();
    }

    partial void OnSelectedBackendChanged(BackendOption value)
    {
        CheckBackend();
        LastDownloadModeInfo = null;
        _autoQueried = false;
        _protocolState.HandshakeDone = false;
        _ = PollAsync();
    }

    /// <summary>Expert mode off: back to the real device connection.</summary>
    public void ResetExpertOptions()
    {
        SelectedBackend = Backends[0];
        SelectedPort = AutoPort;
        PitRebootOption = RebootOptions[1];
    }

    /// <summary>Everything known about the device as text, for support.</summary>
    [RelayCommand]
    private Task CopyInfo()
    {
        var rows = Adb.DeviceProperties.Concat(DeviceProperties);
        return _main.Ui.SetClipboardTextAsync(string.Join(Environment.NewLine, rows.Select(r => $"{r.Key}: {r.Value}")));
    }

    private void CheckBackend()
    {
        BackendWarning = null;
    }

    /// <summary>The connection options for device operations.</summary>
    public DeviceConnectionOptions ConnectionOptions => new()
    {
        Backend = SelectedBackend.Backend,
        SerialPort = SelectedPort == AutoPort ? null : SelectedPort,
        Verbose = _main.Log.Verbose,
        State = _protocolState,
    };

    public void SaveTo(AppSettings settings)
    {
        settings.Backend = SelectedBackend.Backend;
        settings.SerialPort = SelectedPort == AutoPort ? null : SelectedPort;
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        var current = SelectedPort;
        SerialPorts.Clear();
        SerialPorts.Add(AutoPort);
        foreach (var p in SerialTransport.GetPortNames())
            SerialPorts.Add(p);
        SelectedPort = SerialPorts.Contains(current) ? current : AutoPort;
    }

    private async Task PollAsync()
    {
        if (_polling || _main.IsBusy)
            return;
        _polling = true;
        try
        {
            var backend = SelectedBackend.Backend;
            var devices = await Task.Run(() =>
            {
                try { return DeviceManager.FindDownloadDevices(backend); }
                catch { return []; }
            });
            if (backend != SelectedBackend.Backend)
                return;
            IsConnected = devices.Count > 0;
            ConnectionStatus = devices.Count > 0
                ? Loc.F(Strings.DeviceInDownloadModeFormat, devices[0])
                : Strings.DeviceNoDownloadMode;
            if (!IsConnected)
            {
                _autoQueried = false;
                _protocolState.HandshakeDone = false;
                LastDownloadModeInfo = null;
            }
            else if (!_autoQueried && LastDownloadModeInfo == null && !_protocolState.HandshakeDone)
            {
                // Once per connection: model, CSC and bootloader bit for the device card and the downgrade check.
                // DVIF opens no session and changes nothing on the device.
                _autoQueried = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = _main.RunQuietAsync(QueryDownloadModeInfoAsync));
            }
        }
        finally
        {
            _polling = false;
        }
    }

    [RelayCommand]
    private Task QueryInfo() => _main.RunExclusiveAsync(Strings.DeviceQueryInfo, async _ =>
    {
        // After an operation that left the device in download mode it no longer answers DVIF.
        if (_protocolState.HandshakeDone)
        {
            if (LastDownloadModeInfo is not { } known)
                throw new OdinException(Strings.DeviceInfoReplug);
            _main.Log.Append(Strings.DeviceInfoCached);
            _main.Log.Append(Strings.DeviceInfoLog + "\n" + known);
            return;
        }
        var info = await QueryDownloadModeInfoAsync();
        _main.Log.Append(Strings.DeviceInfoLog + "\n" + info);
    });

    partial void OnLastDownloadModeInfoChanged(DeviceInfo? value)
    {
        DeviceProperties.Clear();
        if (value == null)
            return;
        void Add(string k, string? v)
        {
            if (!string.IsNullOrEmpty(v))
                DeviceProperties.Add(new KeyValueRow(k, v));
        }
        Add(Strings.AdbPropModel, value.Model);
        Add(Strings.AdbPropSerial, value.SerialNumber);
        Add(Strings.AdbPropBit, value.BootloaderRevision?.ToString(CultureInfo.CurrentCulture) ?? value.BootloaderVersion);
        Add(Strings.AdbPropCsc, value.SalesCode);
        Add(Strings.DvifStorage, value.StorageDescription);
        Add(Strings.DvifProvisioning, value.ProvisioningStatus);
        Add(Strings.DvifTemperature, value.Temperature is { } t ? $"{t} °C" : null);
        if (_main.IsExpert)
        {
            foreach (var (k, v) in value.RawProperties.OrderBy(p => p.Key))
                DeviceProperties.Add(new KeyValueRow($"[{k}]", v));
        }
    }

    /// <summary>
    /// Queries DVIF for the connected download-mode device (no session, nothing is changed on the device).
    /// Runs inside an exclusive operation.
    /// </summary>
    public async Task<DeviceInfo> QueryDownloadModeInfoAsync()
    {
        var conn = ConnectionOptions;
        var info = await Task.Run(() => DeviceManager.QueryDeviceInfo(conn.Backend, conn.SerialPort, _main.CreateProgress()));
        LastDownloadModeInfo = info;
        return info;
    }

    /// <summary>
    /// Through ADB when a device with USB debugging is connected (works on all current devices). Otherwise
    /// explain the options; the old AT command over the Samsung modem stays as a fallback for older devices.
    /// </summary>
    [RelayCommand]
    private async Task RebootToDownload()
    {
        var adb = _main.Adb;
        if (adb.Device is { } device)
        {
            await _main.RunExclusiveAsync(Strings.RebootTitle, async ct =>
            {
                await adb.RebootToDownloadAsync(ct);
                _main.Log.Append(Loc.F(Strings.RebootSentFormat, device.Model ?? device.Serial));
            });
            return;
        }

        if (adb.State == AdbState.Unauthorized)
        {
            await _main.Ui.ShowMessageAsync(Strings.RebootTitle, Strings.AdbStateUnauthorized);
            return;
        }

        if (!await _main.Ui.ConfirmAsync(Strings.RebootTitle, Strings.RebootNoDeviceText, Strings.RebootTryAtButton))
            return;

        await _main.RunExclusiveAsync(Strings.RebootTitle, async _ =>
        {
            var conn = ConnectionOptions;
            await Task.Run(() => DeviceManager.RebootToDownloadMode(conn.Backend, conn.SerialPort));
            _main.Log.Append(Strings.RebootAtSent);
        });
    }

    [RelayCommand]
    private Task ReadPit() => _main.RunExclusiveAsync(Strings.DeviceReadPitOp, async _ =>
    {
        var conn = ConnectionOptions;
        var progress = _main.CreateProgress();
        var reboot = PitRebootOption.Mode;
        var data = await Task.Run(() => OdinOperations.DumpPit(conn, reboot, progress));
        _main.Pit.Load(data, Strings.PitSourceDevice);
        _main.Navigate(AppPage.Pit);
    });

    [RelayCommand]
    private async Task DumpPit()
    {
        var path = await _main.Ui.SaveFileAsync(Strings.PitSaveTitle, "device.pit", new FileFilter(Strings.FilterPit, "*.pit"));
        if (path == null)
            return;
        await _main.RunExclusiveAsync(Strings.DeviceSavePitOp, async _ =>
        {
            var conn = ConnectionOptions;
            var progress = _main.CreateProgress();
            var reboot = PitRebootOption.Mode;
            var data = await Task.Run(() => OdinOperations.DumpPit(conn, reboot, progress));
            await File.WriteAllBytesAsync(path, data);
            _main.Log.Append(Loc.F(Strings.PitSavedBytesFormat, path, data.Length));
            _main.Pit.Load(data, path);
        });
    }
}
