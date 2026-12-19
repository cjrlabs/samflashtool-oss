using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Core.Adb;
using SamLoader.Core.Fus;
using SamLoader.Core.Odin;
using SamLoader.Gui.Resources;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

public enum VersionBadge
{
    None,
    Latest,
    Installed,
    Installable,
    Blocked,
    Beta,
}

/// <summary>One firmware version in the list ("PDA/CSC/CP").</summary>
public sealed record VersionItem(string Version, bool IsLatest, bool IsBeta, string Title, string Detail, VersionBadge Badge)
{
    public string Pda => Version.Split('/')[0];

    public string BadgeText => Badge switch
    {
        VersionBadge.Latest => Strings.BadgeLatest,
        VersionBadge.Installed => Strings.BadgeInstalled,
        VersionBadge.Installable => Strings.BadgeInstallable,
        VersionBadge.Blocked => Strings.BadgeBlocked,
        VersionBadge.Beta => Strings.VersionBeta,
        _ => "",
    };

    public bool HasBadge => Badge != VersionBadge.None;

    /// <summary>The selected-version card already says "latest"; only other badges are repeated there.</summary>
    public bool HasCardBadge => HasBadge && Badge != VersionBadge.Latest;
    public bool IsBadgeAccent => Badge is VersionBadge.Latest or VersionBadge.Installed;
    public bool IsBadgeOk => Badge == VersionBadge.Installable;
    public bool IsBlocked => Badge == VersionBadge.Blocked;
    public double RowOpacity => IsBlocked ? 0.55 : 1;
}

/// <summary>The firmware page: find the versions for a model/region, pick one, download and prepare it.</summary>
public sealed partial class DownloadViewModel : ObservableObject
{
    private static readonly CompositeFormat ZipDeletedFormat = CompositeFormat.Parse(Strings.DownloadZipDeletedFormat);
    private static readonly CompositeFormat ReadyToFlashFormat = CompositeFormat.Parse(Strings.DownloadReadyToFlashFormat);
    private static readonly CompositeFormat FilledFromDeviceFormat = CompositeFormat.Parse(Strings.DownloadFilledFromDeviceFormat);

    private readonly MainWindowViewModel _main;
    private VersionInfo? _versionInfo;

    /// <summary>Model and region the list was fetched for; editing either clears the list.</summary>
    private (string Model, string Region)? _versionsFor;

    public ObservableCollection<VersionItem> Versions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private string _model;

    [ObservableProperty]
    private string _region;

    /// <summary>Expert mode: download exactly this version (PDA/CSC/CP) instead of the selected one.</summary>
    [ObservableProperty]
    private string _manualVersion = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedIsBlocked), nameof(SelectedIsInstalled))]
    [NotifyCanExecuteChangedFor(nameof(StartDownloadCommand))]
    private VersionItem? _selectedVersion;

    [ObservableProperty]
    private int _threads;

    [ObservableProperty]
    private string _outputDirectory;

    [ObservableProperty]
    private bool _force;

    [ObservableProperty]
    private string? _firmwareInfo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadedFile))]
    private string? _lastDownloadedFile;

    [ObservableProperty]
    private bool _autoExtract;

    [ObservableProperty]
    private bool _deleteZipAfterExtract;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private string? _displayName;

    /// <summary>Step of the flow (2 = choose, 3 = download and extract).</summary>
    [ObservableProperty]
    private int _flowStep = 2;

    public DownloadViewModel(MainWindowViewModel main, AppSettings settings)
    {
        _main = main;
        _model = settings.Model;
        _region = settings.Region;
        _threads = Math.Clamp(settings.Threads, 1, 32);
        _autoExtract = settings.AutoExtract;
        _deleteZipAfterExtract = settings.DeleteZipAfterExtract;
        _outputDirectory = string.IsNullOrEmpty(settings.OutputDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : settings.OutputDirectory;
        main.PropertyChanged += OnMainChanged;
    }

    public MainWindowViewModel Main => _main;

    public string PageTitle
    {
        get
        {
            var name = DisplayName ?? (string.IsNullOrWhiteSpace(Model) ? null : Model.Trim().ToUpperInvariant());
            return name != null ? Loc.F(Strings.FirmwareTitleFormat, name) : Strings.FirmwareTitle;
        }
    }

    public bool HasVersions => Versions.Count > 0;
    public bool HasSelection => SelectedVersion != null;
    public bool SelectedIsBlocked => SelectedVersion?.IsBlocked == true;
    public bool SelectedIsInstalled => SelectedVersion?.Badge == VersionBadge.Installed;
    public bool HasDownloadedFile => LastDownloadedFile != null;

    /// <summary>"Keep data" (HOME_CSC) or "Clean install" (CSC), shared with the flash page.</summary>
    public bool KeepData
    {
        get => _main.Flash.PreferHomeCsc;
        set
        {
            if (_main.Flash.PreferHomeCsc == value)
                return;
            _main.Flash.PreferHomeCsc = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CleanInstall));
        }
    }

    public bool CleanInstall
    {
        get => !KeepData;
        set => KeepData = !value;
    }

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.CurrentOperation))
            FlowStep = _main.CurrentOperation == OperationKind.Download ? 3 : 2;
    }

    public void SaveTo(AppSettings settings)
    {
        settings.Model = Model;
        settings.Region = Region;
        settings.Threads = Threads;
        settings.OutputDirectory = OutputDirectory;
        settings.AutoExtract = AutoExtract;
        settings.DeleteZipAfterExtract = DeleteZipAfterExtract;
    }

    /// <summary>Expert mode off: only the selected version, normal resume behavior.</summary>
    public void ResetExpertOptions()
    {
        ManualVersion = "";
        Force = false;
    }

    partial void OnModelChanged(string value) => ClearIfStale();

    partial void OnRegionChanged(string value) => ClearIfStale();

    private void ClearIfStale()
    {
        if (_versionsFor is not { } fetched)
            return;
        if (string.Equals(fetched.Model, Model.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(fetched.Region, Region.Trim(), StringComparison.OrdinalIgnoreCase))
            return;
        _versionsFor = null;
        _versionInfo = null;
        DisplayName = null;
        Versions.Clear();
        SelectedVersion = null;
        FirmwareInfo = null;
        OnPropertyChanged(nameof(HasVersions));
    }

    partial void OnSelectedVersionChanged(VersionItem? value)
    {
        if (value == null)
        {
            FirmwareInfo = null;
            return;
        }
        var release = Release(value.Version);
        FirmwareInfo = FirmwareText.Details(value.Version, _versionInfo?.DisplayName, release?.AndroidVersion,
            release?.ReleaseDate, null, Installed());
    }

    /// <summary>Installed firmware of the connected device, only when it is the model searched for.</summary>
    private InstalledFirmware? Installed() => _main.InstalledFirmwareFor(Model.Trim());

    /// <summary>A device with USB debugging appeared: fill in model and region if the fields are still empty.</summary>
    public void OnDeviceConnected(AndroidDeviceInfo device)
    {
        if (string.IsNullOrWhiteSpace(Model) && string.IsNullOrWhiteSpace(Region))
            Fill(device.Model, device.SalesCode);
        else
            RefreshInstalledMarks();
    }

    /// <summary>
    /// Start page "Update or reinstall": take model and region from the connected device and look up the
    /// versions, so the page opens with the matching firmware selected.
    /// </summary>
    public async Task PrepareForConnectedDeviceAsync()
    {
        var summary = _main.Summary;
        if (summary.CanSuggestFirmware)
            Fill(summary.Model, summary.Region);
        // Data of a custom ROM cannot be kept by stock firmware.
        if (summary.IsCustomRom)
            CleanInstall = true;
        if (!HasVersions && Model.Trim().Length > 0 && Region.Trim().Length > 0)
            await FetchVersions();
    }

    private void Fill(string? model, string? region)
    {
        if (string.IsNullOrEmpty(model))
            return;
        if (string.Equals(Model, model, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Region, region ?? Region, StringComparison.OrdinalIgnoreCase))
        {
            RefreshInstalledMarks();
            return;
        }
        Model = model;
        if (!string.IsNullOrEmpty(region))
            Region = region;
        _main.Log.Append(string.Format(CultureInfo.CurrentCulture, FilledFromDeviceFormat, Model, Region));
        RefreshInstalledMarks();
    }

    /// <summary>Re-evaluates "installed" / "not installable" in the list after the device changed.</summary>
    private void RefreshInstalledMarks()
    {
        if (Versions.Count == 0)
            return;
        var selected = SelectedVersion?.Version;
        var items = Versions.Select(v => Item(v.Version, v.IsLatest, v.IsBeta)).ToList();
        Versions.Clear();
        foreach (var item in items)
            Versions.Add(item);
        SelectedVersion = Versions.FirstOrDefault(v => v.Version == selected);
    }

    /// <summary>Model and region from the device: ADB when available, otherwise DVIF in download mode.</summary>
    [RelayCommand]
    private async Task UseConnectedDevice()
    {
        if (_main.Adb.Device is { } adb)
        {
            Fill(adb.Model, adb.SalesCode);
            return;
        }

        if (_main.Device.IsDownloadModeConnected)
        {
            DeviceInfo? info = _main.Device.LastDownloadModeInfo;
            if (info == null)
                await _main.RunExclusiveAsync(Strings.DownloadUseDevice, async _ => info = await _main.Device.QueryDownloadModeInfoAsync());
            if (info != null)
                Fill(info.Model, info.SalesCode);
            return;
        }

        await _main.Ui.ShowMessageAsync(Strings.DownloadNoDeviceTitle, Strings.DownloadNoDeviceText);
    }

    private FirmwareReleaseInfo? Release(string version) =>
        _versionInfo?.Releases.GetValueOrDefault(version);

    private VersionItem Item(string version, bool isLatest, bool isBeta) =>
        FirmwareText.Describe(version, Release(version), Installed(), isLatest, isBeta);

    private bool ValidateInput(out string model, out string region)
    {
        model = Model.Trim().ToUpperInvariant();
        region = Region.Trim().ToUpperInvariant();
        Model = model;
        Region = region;
        return model.Length > 0 && region.Length > 0;
    }

    [RelayCommand]
    private async Task FetchVersions()
    {
        if (!ValidateInput(out var model, out var region))
        {
            await _main.Ui.ShowMessageAsync(Strings.InputMissingTitle, Strings.InputMissingModelRegionExample);
            return;
        }

        await _main.RunExclusiveAsync(Strings.DownloadFetchVersionsOp, async ct =>
        {
            var info = await FusClient.FetchVersionsAsync(model, region, ct);
            _versionInfo = info;
            _versionsFor = (model, region);
            DisplayName = info.DisplayName;
            Versions.Clear();
            Versions.Add(Item(info.Latest, isLatest: true, isBeta: false));
            foreach (var v in info.Previous)
                Versions.Add(Item(v, isLatest: false, isBeta: false));
            foreach (var v in info.Beta)
                Versions.Add(Item(v, isLatest: false, isBeta: true));
            SelectedVersion = Versions[0];
            OnPropertyChanged(nameof(HasVersions));
            _main.Log.Append(Loc.F(Strings.VersionsFoundFormat, Versions.Count, model, region, info.Latest));
        }, cancellable: true);
    }

    [RelayCommand]
    private async Task BrowseOutput()
    {
        var folder = await _main.Ui.PickFolderAsync(Strings.PickTargetFolder);
        if (folder != null)
            OutputDirectory = folder;
    }

    [RelayCommand]
    private void OpenOutput()
    {
        var target = LastDownloadedFile != null && (File.Exists(LastDownloadedFile) || Directory.Exists(LastDownloadedFile))
            ? LastDownloadedFile
            : OutputDirectory;
        if (!File.Exists(target) && !Directory.Exists(target))
            return;
        try
        {
            Process.Start("explorer.exe", File.Exists(target) ? $"/select,\"{target}\"" : $"\"{target}\"");
        }
        catch (Exception e)
        {
            _main.Log.Append(Loc.F(Strings.OpenFolderFailedFormat, e.Message));
        }
    }

    private bool CanStartDownload() => SelectedVersion != null || ManualVersion.Trim().Length > 0;

    partial void OnManualVersionChanged(string value) => StartDownloadCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanStartDownload))]
    private async Task StartDownload()
    {
        if (!ValidateInput(out var model, out var region))
        {
            await _main.Ui.ShowMessageAsync(Strings.InputMissingTitle, Strings.InputMissingModelRegion);
            return;
        }
        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            await _main.Ui.ShowMessageAsync(Strings.InputMissingTitle, Strings.InputMissingTarget);
            return;
        }

        var requestedVersion = _main.IsExpert && ManualVersion.Trim().Length > 0 ? ManualVersion.Trim() : SelectedVersion?.Version;
        var outDir = OutputDirectory;
        var threads = Threads;
        var force = Force;
        var autoExtract = AutoExtract;
        var deleteZip = DeleteZipAfterExtract;
        var prepared = false;

        await _main.RunExclusiveAsync(Strings.DownloadOp, async ct =>
        {
            var progress = _main.CreateProgress();
            progress.Start(Strings.ConnectingToSamsung, 0);

            using var client = await FusClient.CreateAsync(ct);
            var version = requestedVersion;
            if (version == null)
            {
                try
                {
                    version = (await client.FetchHistoryAsync(model, region, ct)).Latest;
                }
                catch (Exception e) when (e is FusException or HttpRequestException)
                {
                    version = (await FusClient.FetchVersionXmlAsync(model, region, ct)).Latest;
                }
            }

            var info = await client.FetchBinaryInfoAsync(model, region, version, ct);
            var release = Release(info.Version);
            FirmwareInfo = FirmwareText.Details(info.Version, info.DisplayName ?? _versionInfo?.DisplayName,
                info.AndroidVersion ?? release?.AndroidVersion, release?.ReleaseDate, info.Size, Installed());
            _main.Log.Append(Loc.F(Strings.FirmwareVersionLogFormat, info.Version));

            var target = Path.Combine(outDir, info.DecryptedFilename);
            _main.Log.Append(Loc.F(Strings.DownloadingLogFormat, info.Filename, target, Format.Bytes(info.Size), threads));
            progress.Start(Loc.F(Strings.DownloadingFormat, info.DecryptedFilename), info.Size);

            await FirmwareDownloader.DownloadAsync(client, target, new DownloadOptions { Threads = threads, Force = force },
                progress, ct);
            LastDownloadedFile = target;
            _main.Log.Append(Loc.F(Strings.DownloadDoneFormat, target));
            if (!autoExtract)
            {
                _main.Flash.SuggestFirmwareArchive(target);
                prepared = true;
                return;
            }

            var folder = await _main.Flash.ExtractAndAssignAsync(target, progress, ct);
            LastDownloadedFile = folder;
            if (deleteZip)
            {
                File.Delete(target);
                _main.Log.Append(string.Format(CultureInfo.CurrentCulture, ZipDeletedFormat, Path.GetFileName(target)));
            }
            _main.Log.Append(string.Format(CultureInfo.CurrentCulture, ReadyToFlashFormat, folder));
            prepared = true;
        }, cancellable: true, kind: OperationKind.Download);

        // Next step of the flow.
        if (prepared)
            _main.Navigate(AppPage.Flash);
    }
}
