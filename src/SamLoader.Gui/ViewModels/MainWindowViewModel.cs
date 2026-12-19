using SamLoader.Gui.Resources;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Core.Fus;
using SamLoader.Core.Odin;
using SamLoader.Core.Pit;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

/// <summary>Sidebar order. The navigation ListBox in MainWindow.axaml uses the same order.</summary>
public enum AppPage
{
    Start,
    Device,
    Firmware,
    Flash,
    Tools,
    Pit,
    Settings,
}

/// <summary>
/// Root view model. Coordinates the pages, the shared operation panel (progress + log) and exclusive
/// execution of long-running operations.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly Dictionary<AppPage, object> _pages;

    private readonly AppSettings _settings;
    private readonly RateMeter _rate = new();
    private OperationProgress? _progress;
    private CancellationTokenSource? _cts;

    public IUiServices Ui { get; }
    public LogViewModel Log { get; }
    public DeviceViewModel Device { get; }
    public DownloadViewModel Download { get; }
    public FlashViewModel Flash { get; }
    public PitViewModel Pit { get; }
    public ToolsViewModel Tools { get; }
    public StartViewModel Start { get; }
    public SettingsViewModel SettingsPage { get; }
    public DeviceSummaryViewModel Summary { get; }
    public UpdatesViewModel Updates { get; }
    public AdbViewModel Adb { get; }
    public AppSettings Settings => _settings;

    public string Title => $"SamFlashTool {typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString(3)}";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isCancellable;

    [ObservableProperty]
    private string _operationName = Strings.StatusReady;

    [ObservableProperty]
    private string _progressLabel = "";

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _progressIndeterminate;

    [ObservableProperty]
    private string _progressDetails = "";

    [ObservableProperty]
    private int _selectedPageIndex;

    [ObservableProperty]
    private object _currentPage;

    /// <summary>Shows the risky options (see <see cref="AppSettings.ExpertMode"/>).</summary>
    [ObservableProperty]
    private bool _isExpert;

    /// <summary>The operation panel stays after an operation until it is closed, so the result can be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseOperation))]
    private bool _showOperation;

    [ObservableProperty]
    private bool _operationFailed;

    [ObservableProperty]
    private bool _showLog;

    /// <summary>What is running, so pages can show the step they are in.</summary>
    [ObservableProperty]
    private OperationKind _currentOperation;

    /// <summary>The Samsung USB driver (needed for download mode) is installed.</summary>
    [ObservableProperty]
    private bool _driverInstalled = SamsungDriver.IsInstalled();

    public bool IsIdle => !IsBusy;
    public bool CanCloseOperation => ShowOperation && !IsBusy;

    public MainWindowViewModel(IUiServices ui)
    {
        Ui = ui;
        _settings = AppSettings.Load();
        Log = new LogViewModel(ui) { Verbose = _settings.Verbose };
        Updates = new UpdatesViewModel(Log.Append);
        Adb = new AdbViewModel(this);
        Device = new DeviceViewModel(this, _settings);
        Download = new DownloadViewModel(this, _settings);
        Flash = new FlashViewModel(this, _settings);
        Pit = new PitViewModel(this);
        Tools = new ToolsViewModel(this);
        Summary = new DeviceSummaryViewModel(Adb, Device);
        Flash.Attach(Summary);
        Start = new StartViewModel(this);
        SettingsPage = new SettingsViewModel(this);
        _isExpert = _settings.ExpertMode;
        _pages = new()
        {
            [AppPage.Start] = Start,
            [AppPage.Device] = Device,
            [AppPage.Firmware] = Download,
            [AppPage.Flash] = Flash,
            [AppPage.Tools] = Tools,
            [AppPage.Pit] = Pit,
            [AppPage.Settings] = SettingsPage,
        };
        _currentPage = Start;

        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdateProgress());
        timer.Start();

        Log.Append(Loc.F(Strings.StartedFormat, Title, Device.SelectedBackend.Name));
        if (Device.BackendWarning != null)
            Log.Append(Loc.F(Strings.NoteFormat, Device.BackendWarning));

        Adb.DeviceConnected += Download.OnDeviceConnected;
        Adb.Start();
        Dispatcher.UIThread.Post(() => _ = Updates.CheckOnStartAsync(), DispatcherPriority.Background);
    }

    [RelayCommand]
    public void Navigate(AppPage page) => SelectedPageIndex = (int)page;

    /// <summary>Opens the operation panel with the log, also when nothing runs (settings, support).</summary>
    [RelayCommand]
    private void ShowLogPanel()
    {
        ShowOperation = true;
        ShowLog = true;
    }

    partial void OnSelectedPageIndexChanged(int value)
    {
        if (Enum.IsDefined((AppPage)value))
            CurrentPage = _pages[(AppPage)value];
    }

    /// <summary>Leaving expert mode resets every risky option, so nothing hidden stays active.</summary>
    partial void OnIsExpertChanged(bool value)
    {
        _settings.ExpertMode = value;
        if (!value)
        {
            Flash.ResetExpertOptions();
            Device.ResetExpertOptions();
            Download.ResetExpertOptions();
            if (CurrentPage == Pit)
                Navigate(AppPage.Start);
        }
        SaveSettings();
    }

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanCloseOperation));

    /// <summary>Short operations (looking up versions, reading info) need no lasting panel when they worked.</summary>
    private void HideAfterSuccess()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!IsBusy && !ShowLog && !OperationFailed)
                ShowOperation = false;
        };
        timer.Start();
    }

    [RelayCommand]
    private void CheckDriver() => DriverInstalled = SamsungDriver.IsInstalled();

    /// <summary>Opens Samsung's driver page in the browser; the driver is never shipped with the app.</summary>
    [RelayCommand]
    private void OpenDriverPage()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SamsungDriver.DownloadPage.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Append(e.Message);
        }
    }

    [RelayCommand]
    private void CloseOperation()
    {
        if (IsBusy)
            return;
        ShowOperation = false;
        ShowLog = false;
        OperationFailed = false;
    }

    /// <summary>
    /// What is installed on the connected device, if it is this model: from ADB (normal boot) or from the
    /// last DVIF query (download mode). Null otherwise, so other models are never compared.
    /// </summary>
    public InstalledFirmware? InstalledFirmwareFor(string model)
    {
        if (Adb.Device is { } adb && string.Equals(adb.Model, model, StringComparison.OrdinalIgnoreCase))
            return new InstalledFirmware(adb.Pda, adb.BootloaderRevision);
        if (Device.LastDownloadModeInfo is { } dvif && string.Equals(dvif.Model, model, StringComparison.OrdinalIgnoreCase))
            return new InstalledFirmware(null, dvif.BootloaderRevision);
        return null;
    }

    public void SaveSettings()
    {
        Download.SaveTo(_settings);
        Device.SaveTo(_settings);
        Flash.SaveTo(_settings);
        _settings.Verbose = Log.Verbose;
        _settings.Save();
    }

    /// <summary>Creates a progress sink for the current operation.</summary>
    public OperationProgress CreateProgress()
    {
        var p = new OperationProgress(Log.Append, () => Log.Verbose);
        _progress = p;
        return p;
    }

    /// <summary>
    /// Runs a background query exclusively without the operation panel; failures only go to the log.
    /// Skipped when something else is running.
    /// </summary>
    public async Task RunQuietAsync(Func<Task> action)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try
        {
            await action();
        }
        catch (Exception e)
        {
            Log.Append("✘ " + Describe(e));
        }
        finally
        {
            IsBusy = false;
            _progress = null;
        }
    }

    /// <summary>
    /// Runs an operation exclusively (only one at a time), reporting errors in the log and in a dialog.
    /// </summary>
    public async Task RunExclusiveAsync(string name, Func<CancellationToken, Task> action, bool cancellable = false,
        OperationKind kind = OperationKind.Other)
    {
        if (IsBusy)
        {
            await Ui.ShowMessageAsync(Strings.BusyTitle, Strings.BusyText);
            return;
        }

        IsBusy = true;
        IsCancellable = cancellable;
        CurrentOperation = kind;
        ShowOperation = true;
        OperationFailed = false;
        OperationName = name;
        _progress = null;
        _cts = new CancellationTokenSource();
        Log.Append($"▶ {name}");
        try
        {
            await action(_cts.Token);
            OperationName = Loc.F(Strings.OpDoneFormat, name);
            Log.Append("■ " + OperationName);
            if (kind == OperationKind.Other)
                HideAfterSuccess();
        }
        catch (OperationCanceledException)
        {
            OperationName = Loc.F(Strings.OpCancelledFormat, name);
            Log.Append("■ " + OperationName);
        }
        catch (Exception e)
        {
            var message = Describe(e);
            OperationName = Loc.F(Strings.OpFailedFormat, name);
            OperationFailed = true;
            Log.Append($"✘ {OperationName}: {message}");
            await Ui.ShowMessageAsync(OperationName, message);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsCancellable = false;
            CurrentOperation = OperationKind.None;
            IsBusy = false;
            UpdateProgress();
        }
    }

    private static string Describe(Exception e) => e switch
    {
        DeviceNotFoundException =>
            Strings.DeviceNotFoundText,
        HttpRequestException h => Loc.F(Strings.NetworkErrorFormat, h.Message),
        AggregateException { InnerExceptions.Count: 1 } a => Describe(a.InnerException!),
        OdinException or FlashException or FusException or PitParseException or IOException or InvalidDataException
            or TimeoutException or UnauthorizedAccessException => e.Message,
        _ => $"{e.GetType().Name}: {e.Message}",
    };

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _cts?.Cancel();
        Log.Append(Strings.CancelRequested);
    }

    private bool CanCancel() => IsBusy && IsCancellable;

    private void UpdateProgress()
    {
        var p = _progress;
        if (p == null || !IsBusy)
        {
            ProgressIndeterminate = IsBusy;
            if (!IsBusy)
            {
                ProgressLabel = "";
                ProgressDetails = "";
                ProgressPercent = 0;
            }
            return;
        }

        var length = p.Length;
        var pos = Math.Min(p.Position, Math.Max(length, 0));
        ProgressLabel = p.Label;
        if (length <= 0)
        {
            ProgressIndeterminate = true;
            ProgressDetails = "";
            return;
        }

        ProgressIndeterminate = false;
        ProgressPercent = 100.0 * pos / length;
        var speed = _rate.Sample(pos, p.Generation);
        var details = $"{Format.Bytes(pos)} / {Format.Bytes(length)} ({ProgressPercent:F1} %)";
        if (speed > 0)
        {
            var eta = TimeSpan.FromSeconds((length - pos) / speed);
            details += $"  •  {Format.Bytes((long)speed)}/s  •  {Loc.F(Strings.EtaFormat, Format.Duration(eta))}";
        }
        ProgressDetails = details;
    }
}

/// <summary>Kinds of operations that pages show as a step of the flow.</summary>
public enum OperationKind
{
    None,
    Other,
    Download,
    Flash,
}
