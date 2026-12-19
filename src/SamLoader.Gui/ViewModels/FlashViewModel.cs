using SamLoader.Gui.Resources;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO.Compression;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Core.Fus;
using SamLoader.Core.Odin;
using SamLoader.Core.Usb;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

/// <summary>Where a package is during a flash.</summary>
public enum SlotStatus
{
    None,
    Waiting,
    Checking,
    Flashing,
    Done,
    Failed,
}

/// <summary>An Odin-style package slot (BL, AP, CP, CSC, USERDATA).</summary>
public sealed partial class PackageSlot(string name, string description) : ObservableObject
{
    public string Name { get; } = name;
    public string Description { get; } = description;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName), nameof(HasFile), nameof(DisplayFile))]
    private string? _path;

    [ObservableProperty]
    private bool _enabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(HasStatus), nameof(IsDone), nameof(IsFailed), nameof(IsActive))]
    private SlotStatus _status;

    /// <summary>The partition being written right now (e.g. SUPER).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _currentPartition;

    public bool HasStatus => Status != SlotStatus.None;
    public bool IsDone => Status == SlotStatus.Done;
    public bool IsFailed => Status == SlotStatus.Failed;
    public bool IsActive => Status is SlotStatus.Checking or SlotStatus.Flashing;

    public string StatusText => Status switch
    {
        SlotStatus.Waiting => Strings.SlotWaiting,
        SlotStatus.Checking => Strings.SlotChecking,
        SlotStatus.Flashing => CurrentPartition is { } p ? Loc.F(Strings.SlotFlashingFormat, p) : Strings.SlotFlashing,
        SlotStatus.Done => Strings.SlotDone,
        SlotStatus.Failed => Strings.SlotFailed,
        _ => "",
    };

    public bool IsCsc => Name == "CSC";
    public string FileName => Path == null ? "" : System.IO.Path.GetFileName(Path);
    public bool HasFile => !string.IsNullOrEmpty(Path);
    public string DisplayFile => HasFile ? FileName : Strings.FlashSlotEmpty;
}

/// <summary>An individual image file to flash.</summary>
public sealed partial class PartitionRow : ObservableObject
{
    /// <summary>Partition name or ID; empty means "match via PIT flash filename".</summary>
    [ObservableProperty]
    private string _partition = "";

    [ObservableProperty]
    private string _filePath = "";

    public string FileName => System.IO.Path.GetFileName(FilePath);
}

/// <summary>
/// The flash page: packages (filled by the firmware page or by hand), the summary of what will happen,
/// the backup confirmation and, in expert mode, the risky options.
/// </summary>
public sealed partial class FlashViewModel : ObservableObject
{
    private static readonly FileFilter TarFilter = new(Strings.FilterFirmwarePackage, "*.tar.md5", "*.tar", "*.md5");
    private readonly MainWindowViewModel _main;
    private string? _suggestedArchive;
    private string? _assignedFolder;

    public ObservableCollection<PackageSlot> Slots { get; } =
    [
        new("BL", Strings.SlotBl),
        new("AP", Strings.SlotAp),
        new("CP", Strings.SlotCp),
        new("CSC", Strings.SlotCsc),
        new("USERDATA", Strings.SlotUserdata),
    ];

    public ObservableCollection<PartitionRow> Partitions { get; } = [];

    public IReadOnlyList<RebootOption> RebootOptions => DeviceViewModel.RebootOptions;

    [ObservableProperty]
    private string? _pitPath;

    [ObservableProperty]
    private RebootOption _rebootOption = DeviceViewModel.RebootOptions[0];

    [ObservableProperty]
    private bool _erase;

    [ObservableProperty]
    private bool _skipMd5;

    [ObservableProperty]
    private bool _skipSizeCheck;

    [ObservableProperty]
    private bool _waitForDevice = true;

    /// <summary>Assign HOME_CSC (keep data) rather than CSC (clean install).</summary>
    [ObservableProperty]
    private bool _preferHomeCsc;

    [ObservableProperty]
    private string _salesCode = "";

    [ObservableProperty]
    private string? _archiveHint;

    /// <summary>The user confirmed the backup; required before flashing.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartFlashCommand))]
    private bool _backupConfirmed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle), nameof(PageSubtitle))]
    private bool _isFlashing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle), nameof(PageSubtitle))]
    private bool _hasPackages;

    public string PageTitle => IsFlashing ? Strings.FlashRunningTitle : HasPackages ? Strings.FlashTitle : Strings.FlashEmptyTitle;

    public string PageSubtitle => IsFlashing ? Strings.FlashRunningText : HasPackages ? Strings.FlashSubtitle : Strings.FlashEmptySubtitle;

    /// <summary>Firmware in the AP/BL slot (PDA from the file name), e.g. "S931BXXUDDZJB".</summary>
    [ObservableProperty]
    private string? _targetPda;

    [ObservableProperty]
    private string _dataText = "";

    [ObservableProperty]
    private bool _wipesData;

    [ObservableProperty]
    private string? _downgradeWarning;

    /// <summary>Keeping data over a custom ROM cannot work.</summary>
    [ObservableProperty]
    private bool _customRomWarning;

    /// <summary>What happens to the partition table; null when it stays as it is.</summary>
    [ObservableProperty]
    private string? _pitText;

    /// <summary>Whether a package contains a PIT (cached per path; CSC packages usually do, HOME_CSC does not).</summary>
    private readonly Dictionary<string, bool> _containsPit = new(StringComparer.OrdinalIgnoreCase);

    public FlashViewModel(MainWindowViewModel main, AppSettings settings)
    {
        _main = main;
        _preferHomeCsc = settings.KeepData;
        foreach (var slot in Slots)
            slot.PropertyChanged += (_, _) => RefreshSummary();
        Partitions.CollectionChanged += (_, _) => RefreshSummary();
        main.PropertyChanged += OnMainChanged;
        RefreshSummary();
    }

    public MainWindowViewModel Main => _main;

    public void SaveTo(AppSettings settings) => settings.KeepData = PreferHomeCsc;

    /// <summary>Called once the device summary exists (it is created after this view model).</summary>
    public void Attach(DeviceSummaryViewModel summary) => summary.PropertyChanged += (_, _) => RefreshSummary();

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.CurrentOperation))
            IsFlashing = _main.CurrentOperation == OperationKind.Flash;
        else if (e.PropertyName == nameof(MainWindowViewModel.IsBusy))
            StartFlashCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Expert mode off: no hidden option may stay active.</summary>
    public void ResetExpertOptions()
    {
        Erase = false;
        SkipMd5 = false;
        SkipSizeCheck = false;
        SalesCode = "";
        PitPath = null;
        Partitions.Clear();
        RebootOption = DeviceViewModel.RebootOptions[0];
        WaitForDevice = true;
        foreach (var slot in Slots)
            slot.Enabled = true;
    }

    partial void OnEraseChanged(bool value) => RefreshSummary();

    partial void OnPitPathChanged(string? value) => RefreshSummary();

    partial void OnSalesCodeChanged(string value) => RefreshSummary();

    /// <summary>Switching between "keep data" and "clean install" swaps HOME_CSC / CSC of the assigned folder.</summary>
    partial void OnPreferHomeCscChanged(bool value)
    {
        if (_assignedFolder != null && Directory.Exists(_assignedFolder))
            AssignFromFolder(_assignedFolder);
    }

    private static bool IsWipingCsc(PackageSlot slot) =>
        slot.IsCsc && slot.Enabled && slot.HasFile && slot.FileName.StartsWith("CSC_", StringComparison.OrdinalIgnoreCase);

    private void RefreshSummary()
    {
        var active = Slots.Where(s => s.Enabled && s.HasFile).ToList();
        HasPackages = Slots.Any(s => s.HasFile) || Partitions.Count > 0;

        // AP_S931BXXUDDZJB_CL..., BL_S931BXXUDDZJB_CL...: the second part is the PDA.
        TargetPda = active.Where(s => s.Name is "AP" or "BL")
            .Select(s => s.FileName.Split('_'))
            .Where(parts => parts.Length > 2)
            .Select(parts => parts[1])
            .FirstOrDefault();

        var pitPackage = active.FirstOrDefault(s => s.IsCsc && ContainsPit(s.Path!));
        PitText = PitPath != null ? Loc.F(Strings.FlashPitFromFileFormat, Path.GetFileName(PitPath))
            : pitPackage != null ? Strings.FlashPitFromCsc
            : null;

        WipesData = Erase || PitPath != null || pitPackage != null || Slots.Any(IsWipingCsc);
        CustomRomWarning = !WipesData && _main.Summary?.IsCustomRom == true;
        DataText = WipesData ? Strings.FlashDataErased
            : active.Any(s => s.IsCsc) ? Strings.FlashDataKept
            : Strings.FlashDataKeptNoCsc;

        var deviceBit = _main.Summary?.BootloaderRevision;
        var targetBit = FirmwareVersion.TryParse(TargetPda)?.BootloaderRevision;
        DowngradeWarning = deviceBit is { } d && targetBit is { } t && t < d
            ? Loc.F(Strings.FwDowngradeBlockedFormat, t, d)
            : null;
    }

    private bool ContainsPit(string path)
    {
        if (_containsPit.TryGetValue(path, out var known))
            return known;
        bool result;
        try
        {
            result = TarIndex.Read(path).Any(e => e.Name.EndsWith(".pit", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            result = false; // the flash itself reports unreadable packages
        }
        return _containsPit[path] = result;
    }

    /// <summary>Follows the flash events: which package is checked, written, done or failed.</summary>
    private void OnFlashEvent(FlashEvent e)
    {
        var slot = Slots.FirstOrDefault(s => s.Enabled && s.HasFile
                                             && string.Equals(s.Path, e.Package, StringComparison.OrdinalIgnoreCase));
        if (slot == null)
            return;
        switch (e.Kind)
        {
            case FlashEventKind.Md5Start:
                slot.Status = SlotStatus.Checking;
                break;
            case FlashEventKind.Md5End:
                slot.Status = SlotStatus.Waiting;
                break;
            case FlashEventKind.PartitionStart:
                // Packages are written one after the other: one that was being written before is finished.
                foreach (var other in Slots.Where(s => s != slot && s.Status == SlotStatus.Flashing))
                {
                    other.Status = SlotStatus.Done;
                    other.CurrentPartition = null;
                }
                slot.CurrentPartition = e.Name;
                slot.Status = SlotStatus.Flashing;
                break;
            case FlashEventKind.Md5Fail or FlashEventKind.PartitionFail:
                slot.Status = SlotStatus.Failed;
                break;
        }
    }

    /// <summary>Moves every slot in state <paramref name="from"/> to <paramref name="to"/> (empty slots get none).</summary>
    private void SetSlotStatus(SlotStatus from, SlotStatus to)
    {
        foreach (var slot in Slots.Where(s => s.Status == from))
        {
            slot.Status = slot.Enabled && slot.HasFile ? to : SlotStatus.None;
            slot.CurrentPartition = null;
        }
    }

    /// <summary>Called after a successful download to offer extraction of the firmware ZIP.</summary>
    public void SuggestFirmwareArchive(string zipPath)
    {
        _suggestedArchive = zipPath;
        ArchiveHint = Loc.F(Strings.ArchiveDownloadedFormat, Path.GetFileName(zipPath), Strings.FlashExtractZip);
    }

    [RelayCommand]
    private async Task BrowseSlot(PackageSlot slot)
    {
        var file = await _main.Ui.PickFileAsync(Loc.F(Strings.PickPackageFormat, slot.Name), TarFilter);
        if (file != null)
            slot.Path = file;
    }

    [RelayCommand]
    private static void ClearSlot(PackageSlot slot) => slot.Path = null;

    [RelayCommand]
    private async Task BrowsePit()
    {
        var file = await _main.Ui.PickFileAsync(Strings.PickPit, new FileFilter(Strings.FilterPit, "*.pit"));
        if (file != null)
            PitPath = file;
    }

    [RelayCommand]
    private void ClearPit() => PitPath = null;

    [RelayCommand]
    private async Task AddPartitionFiles()
    {
        var files = await _main.Ui.PickFilesAsync(Strings.PickImages,
            new FileFilter(Strings.FilterImages, "*.img", "*.bin", "*.lz4", "*.mbn", "*.elf"));
        foreach (var f in files)
            Partitions.Add(new PartitionRow { FilePath = f });
    }

    [RelayCommand]
    private void RemovePartition(PartitionRow row) => Partitions.Remove(row);

    [RelayCommand]
    private void ClearAll()
    {
        foreach (var s in Slots)
            s.Path = null;
        _assignedFolder = null;
        BackupConfirmed = false;
        Partitions.Clear();
        PitPath = null;
        SalesCode = "";
        Erase = false;
        ArchiveHint = null;
    }

    [RelayCommand]
    private async Task AssignFolder()
    {
        var folder = await _main.Ui.PickFolderAsync(Strings.PickFirmwareFolder);
        if (folder != null)
            AssignFromFolder(folder);
    }

    /// <summary>Auto-assigns BL_/AP_/CP_/CSC_/HOME_CSC_/USERDATA_ packages found in a folder.</summary>
    private void AssignFromFolder(string folder)
    {
        _assignedFolder = folder;
        var files = Directory.GetFiles(folder)
            .Where(f => f.EndsWith(".tar.md5", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            .ToList();

        string? Find(string prefix) => files.FirstOrDefault(f =>
            Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

        var assigned = 0;
        void Set(string slot, string? path)
        {
            if (path == null) return;
            Slots.First(s => s.Name == slot).Path = path;
            assigned++;
        }

        Set("BL", Find("BL_"));
        Set("AP", Find("AP_"));
        Set("CP", Find("CP_"));
        var csc = PreferHomeCsc ? Find("HOME_CSC_") ?? Find("CSC_") : Find("CSC_") ?? Find("HOME_CSC_");
        Set("CSC", csc);
        Set("USERDATA", Find("USERDATA_"));

        _main.Log.Append(assigned == 0
            ? Loc.F(Strings.NoPackagesFoundFormat, folder)
            : Loc.F(Strings.PackagesAssignedFormat, assigned, folder) +
              (csc != null ? " " + Loc.F(Strings.CscSlotFormat, Path.GetFileName(csc)) : ""));
    }

    [RelayCommand]
    private async Task ExtractArchive()
    {
        var zip = _suggestedArchive != null && File.Exists(_suggestedArchive)
            ? _suggestedArchive
            : await _main.Ui.PickFileAsync(Strings.PickZip, new FileFilter(Strings.FilterZip, "*.zip"));
        if (zip == null)
            return;

        await _main.RunExclusiveAsync(Strings.ExtractOp,
            ct => ExtractAndAssignAsync(zip, _main.CreateProgress(), ct), cancellable: true);
    }

    /// <summary>
    /// Extracts a firmware ZIP next to itself (folder named like the ZIP) and assigns the packages to the
    /// slots. Runs inside an operation that is already exclusive. Returns the folder.
    /// </summary>
    public async Task<string> ExtractAndAssignAsync(string zip, OperationProgress progress, CancellationToken ct)
    {
        var target = Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip));
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(zip);
            var entries = archive.Entries.Where(e => e.Name.Length > 0).ToList();
            progress.Start(Loc.F(Strings.ExtractingFormat, Path.GetFileName(zip)), entries.Sum(e => e.Length));
            Directory.CreateDirectory(target);
            var buffer = new byte[1 << 20];
            foreach (var entry in entries)
            {
                var dest = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Loc.F(Strings.InvalidArchivePathFormat, entry.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                _main.Log.Append(Loc.F(Strings.ExtractingEntryFormat, entry.FullName, Format.Bytes(entry.Length)));
                using var input = entry.Open();
                using var output = File.Create(dest);
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    progress.Increment(n);
                }
            }
        }, ct);
        AssignFromFolder(target);
        _suggestedArchive = null;
        ArchiveHint = Loc.F(Strings.ExtractedToFormat, target);
        return target;
    }

    private FlashOptions BuildOptions() => new()
    {
        Packages = Slots.Where(s => s.Enabled && s.HasFile).Select(s => s.Path!).ToList(),
        Partitions = Partitions.Where(p => !string.IsNullOrWhiteSpace(p.FilePath))
            .Select(p => new PartitionFile(string.IsNullOrWhiteSpace(p.Partition) ? null : p.Partition.Trim().ToUpperInvariant(),
                p.FilePath.Trim()))
            .ToList(),
        PitPath = string.IsNullOrWhiteSpace(PitPath) ? null : PitPath,
        RebootMode = RebootOption.Mode,
        Erase = Erase,
        SkipMd5 = SkipMd5,
        SkipSizeCheck = SkipSizeCheck,
        SalesCode = string.IsNullOrWhiteSpace(SalesCode) ? null : SalesCode.Trim().ToUpperInvariant(),
    };

    private bool CanStartFlash() => BackupConfirmed && !_main.IsBusy;

    /// <summary>
    /// The page itself is the summary (packages, from/to, data, afterwards) and the backup checkbox the
    /// confirmation. Anything that erases data or would be rejected asks once more in a dialog.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStartFlash))]
    private async Task StartFlash()
    {
        var options = BuildOptions();
        if (options.SalesCode != null && !OdinSession.IsValidSalesCode(options.SalesCode))
        {
            await _main.Ui.ShowMessageAsync(Strings.InvalidCscTitle, Strings.InvalidCscText);
            return;
        }
        if (options.Packages.Count == 0 && options.Partitions.Count == 0 && options.PitPath == null
            && options.SalesCode == null && !options.Erase && options.RebootMode != RebootMode.Download)
        {
            await _main.Ui.ShowMessageAsync(Strings.NothingToDoTitle, Strings.NothingToDoText);
            return;
        }

        if (WipesData || DowngradeWarning != null)
        {
            var summary = new List<string>();
            summary.AddRange(Slots.Where(s => s.Enabled && s.HasFile).Select(s => $"• {s.Name}: {s.FileName}"));
            summary.AddRange(options.Partitions.Select(p => $"• {(p.Partition ?? "auto")}: {Path.GetFileName(p.FilePath)}"));
            if (options.PitPath != null) summary.Add("• " + Loc.F(Strings.SummaryPitFormat, Path.GetFileName(options.PitPath)));
            if (options.SalesCode != null) summary.Add("• " + Loc.F(Strings.SummaryCscFormat, options.SalesCode));
            if (options.Erase) summary.Add("• " + Strings.SummaryErase);
            summary.Add("• " + Loc.F(Strings.SummaryAfterFormat, RebootOption.Name));
            var warnings = new[] { DowngradeWarning, WipesData ? Strings.FlashWipeWarning : null }.OfType<string>();
            if (!await _main.Ui.ConfirmAsync(Strings.FlashConfirmTitle,
                    $"{string.Join("\n", summary)}\n\n{string.Join("\n\n", warnings)}", Strings.FlashConfirmButton))
                return;
        }

        var conn = _main.Device.ConnectionOptions;
        var wait = WaitForDevice;
        var done = false;
        foreach (var slot in Slots)
        {
            slot.Status = slot.Enabled && slot.HasFile ? SlotStatus.Waiting : SlotStatus.None;
            slot.CurrentPartition = null;
        }
        await _main.RunExclusiveAsync(Strings.FlashOp, async ct =>
        {
            var progress = _main.CreateProgress();
            progress.FlashEvent += e => Avalonia.Threading.Dispatcher.UIThread.Post(() => OnFlashEvent(e));
            if (wait && conn.Backend != UsbBackend.Mock && !DeviceManager.Detect(conn.Backend))
            {
                progress.Start(Strings.WaitingForDevice, 0);
                if (!await DeviceManager.WaitForDeviceAsync(conn.Backend, progress, ct))
                    ct.ThrowIfCancellationRequested();
            }
            // Flashing itself is not cancellable to avoid leaving the device half-flashed.
            await Task.Run(() => OdinOperations.Flash(conn, options, progress), CancellationToken.None);
            _main.Log.Append(Strings.FlashDone);
            done = true;
        }, cancellable: wait, kind: OperationKind.Flash);
        // After the posted events: the final state of every package.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (done)
            {
                SetSlotStatus(SlotStatus.Flashing, SlotStatus.Done);
                SetSlotStatus(SlotStatus.Waiting, SlotStatus.Done);
            }
            else
            {
                // Not written: no mark; the failed package keeps its mark.
                SetSlotStatus(SlotStatus.Waiting, SlotStatus.None);
                SetSlotStatus(SlotStatus.Checking, SlotStatus.None);
                SetSlotStatus(SlotStatus.Flashing, SlotStatus.Failed);
            }
        });
        if (done)
            BackupConfirmed = false;
    }
}
