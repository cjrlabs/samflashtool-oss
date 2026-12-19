using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Core.Adb;
using SamLoader.Gui.Resources;

namespace SamLoader.Gui.ViewModels;

public enum AdbState
{
    NotInstalled,
    Installing,
    Starting,
    NoDevice,
    Unauthorized,
    Ready,
    Failed,
}

/// <summary>
/// Watches for a normally booted Android device over ADB. Sets ADB up on first start (pinned platform-tools
/// from Google), uses an ADB server that is already running (e.g. from another tool), and only stops a
/// server it started itself.
/// </summary>
public sealed partial class AdbViewModel : ObservableObject
{
    private static readonly CompositeFormat InstallingFormat = CompositeFormat.Parse(Strings.AdbStateInstallingFormat);
    private static readonly CompositeFormat ReadyFormat = CompositeFormat.Parse(Strings.AdbStateReadyFormat);
    private static readonly CompositeFormat FailedFormat = CompositeFormat.Parse(Strings.AdbStateFailedFormat);
    private static readonly CompositeFormat ConnectedLogFormat = CompositeFormat.Parse(Strings.AdbConnectedLogFormat);
    private static readonly CompositeFormat HintFormat = CompositeFormat.Parse(Strings.AdbHintFormat);
    private static readonly CompositeFormat InstalledLogFormat = CompositeFormat.Parse(Strings.AdbInstalledLogFormat);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly MainWindowViewModel _main;
    private readonly PlatformTools _tools;
    private readonly AdbClient _client = new();
    private readonly DispatcherTimer _timer;
    private string? _adbPath;
    private string? _startedServerWith;
    private bool _polling;
    private bool _setupTried;

    public AdbViewModel(MainWindowViewModel main)
    {
        _main = main;
        _tools = new PlatformTools(AppPaths.DataDirectory, Http);
        _adbPath = _tools.FindAdb();
        _state = _adbPath != null ? AdbState.Starting : AdbState.NotInstalled;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, async (_, _) => await PollAsync());
    }

    public ObservableCollection<KeyValueRow> DeviceProperties { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsReady), nameof(CanRetry))]
    private AdbState _state = AdbState.NotInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private int _installProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _error;

    /// <summary>The ready device (first Samsung device with USB debugging allowed).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(HasDevice))]
    private AndroidDeviceInfo? _device;

    public bool IsReady => State == AdbState.Ready;
    public bool HasDevice => Device != null;
    public bool CanRetry => State is AdbState.Failed or AdbState.NotInstalled;

    public string Hint => string.Format(CultureInfo.CurrentCulture, HintFormat, _tools.Version);

    public string StatusText => State switch
    {
        AdbState.NotInstalled => Strings.AdbStateNotInstalled,
        AdbState.Installing => string.Format(CultureInfo.CurrentCulture, InstallingFormat, InstallProgress),
        AdbState.Starting => Strings.AdbStateStarting,
        AdbState.NoDevice => Strings.AdbStateNoDevice,
        AdbState.Unauthorized => Strings.AdbStateUnauthorized,
        AdbState.Ready => string.Format(CultureInfo.CurrentCulture, ReadyFormat, Describe(Device)),
        AdbState.Failed => string.Format(CultureInfo.CurrentCulture, FailedFormat, Error),
        _ => "",
    };

    /// <summary>Raised on the UI thread when a device became ready.</summary>
    public event Action<AndroidDeviceInfo>? DeviceConnected;

    public void Start()
    {
        _timer.Start();
        _ = PollAsync();
    }

    [RelayCommand]
    private Task Retry()
    {
        _setupTried = false;
        Error = null;
        State = AdbState.NotInstalled;
        return PollAsync();
    }

    public async Task RebootToDownloadAsync(CancellationToken ct)
    {
        var device = Device ?? throw new InvalidOperationException("No ADB device");
        await _client.RebootAsync(device.Serial, "download", ct);
        Device = null;
        DeviceProperties.Clear();
        State = AdbState.NoDevice;
    }

    /// <summary>On exit: stop the ADB server only if we started it.</summary>
    public void Shutdown()
    {
        _timer.Stop();
        if (_startedServerWith is { } adb)
        {
            // Off the UI thread: the awaits inside must not need the (now blocked) dispatcher.
            try { Task.Run(() => PlatformTools.KillServerAsync(adb)).Wait(TimeSpan.FromSeconds(5)); }
            catch (Exception e) when (e is AggregateException or InvalidOperationException) { }
        }
    }

    private async Task PollAsync()
    {
        // After a failure, wait for "Set up ADB again" instead of retrying (and logging) every two seconds.
        if (_polling || _main.IsBusy || State is AdbState.Installing or AdbState.Failed)
            return;
        _polling = true;
        try
        {
            if (!await _client.IsServerRunningAsync())
            {
                if (!await EnsureServerAsync())
                    return;
            }

            var devices = await _client.ListDevicesAsync();
            var ready = devices.FirstOrDefault(d => d.IsReady);
            if (ready == null)
            {
                SetNoDevice(devices.Any(d => d.IsUnauthorized) ? AdbState.Unauthorized : AdbState.NoDevice);
                return;
            }

            if (Device?.Serial == ready.Serial)
            {
                State = AdbState.Ready;
                return;
            }

            var info = AndroidDeviceInfo.FromGetprop(ready.Serial, await _client.ShellAsync(ready.Serial, "getprop"));
            Device = info;
            FillProperties(info);
            State = AdbState.Ready;
            _main.Log.Append(string.Format(CultureInfo.CurrentCulture, ConnectedLogFormat, Describe(info)));
            DeviceConnected?.Invoke(info);
        }
        catch (Exception e) when (e is AdbException or IOException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            // The server went away or the device was unplugged mid-request; the next poll sorts it out.
            SetNoDevice(AdbState.NoDevice);
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>Installs ADB if needed (once per session unless retried) and starts the server.</summary>
    private async Task<bool> EnsureServerAsync()
    {
        try
        {
            if (_adbPath == null)
            {
                if (_setupTried)
                    return false;
                _setupTried = true;
                State = AdbState.Installing;
                InstallProgress = 0;
                var progress = new Progress<double>(p => InstallProgress = (int)(p * 100));
                _adbPath = await _tools.InstallAsync(progress);
                _main.Log.Append(string.Format(CultureInfo.CurrentCulture, InstalledLogFormat, _tools.Version, _adbPath));
            }

            State = AdbState.Starting;
            await PlatformTools.StartServerAsync(_adbPath);
            _startedServerWith = _adbPath;
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException
                                      or PlatformToolsVerificationException or AdbException or InvalidOperationException
                                      or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            Error = e.Message;
            State = AdbState.Failed;
            _main.Log.Append(StatusText);
            return false;
        }
    }

    private void SetNoDevice(AdbState state)
    {
        if (Device != null)
        {
            Device = null;
            DeviceProperties.Clear();
        }
        State = state;
    }

    private void FillProperties(AndroidDeviceInfo info)
    {
        DeviceProperties.Clear();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                DeviceProperties.Add(new KeyValueRow(key, value));
        }
        Add(Strings.AdbPropModel, info.Model);
        if (info.IsCustomRom)
            Add(Strings.AdbPropSoftware, info.CustomRomName ?? Strings.SummaryCustomRom);
        Add(Strings.AdbPropCsc, info.SalesCode);
        Add(Strings.AdbPropFirmware, info.Pda);
        Add(Strings.AdbPropCscVersion, info.CscVersion);
        Add(Strings.AdbPropBaseband, info.Baseband);
        Add(Strings.AdbPropBootloader, info.Bootloader);
        Add(Strings.AdbPropBit, info.BootloaderRevision?.ToString(CultureInfo.CurrentCulture));
        Add(Strings.AdbPropAndroid, info.AndroidVersion);
        Add(Strings.AdbPropPatch, info.SecurityPatch);
        Add(Strings.AdbPropSerial, info.Serial);
    }

    private static string Describe(AndroidDeviceInfo? info) =>
        info == null ? "" : string.Join(" · ", new[] { info.Model, info.SalesCode, info.Pda }.Where(v => !string.IsNullOrEmpty(v)));
}
