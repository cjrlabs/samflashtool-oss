using SamLoader.Gui.Resources;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Core.Pit;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

public sealed record PitEntryRow(int Index, PitEntry Entry)
{
    public string Name => Entry.PartitionName;
    public uint Id => Entry.PartitionId;
    public string Binary => Entry.BinaryTypeName;
    public string Device => Entry.DeviceTypeName;
    public uint StartBlock => Entry.StartBlock;
    public uint BlockCount => Entry.BlockCount;
    public string Size => Entry.PartitionSize > 0 ? Format.Bytes(Entry.PartitionSize) : "–";
    public string FlashFilename => Entry.FlashFilename;
    public string FotaFilename => Entry.FotaFilename;

    public string Attributes =>
        Entry.AttributesDescription + (Entry.UpdateAttributesDescription is { Length: > 0 } u ? $", {u}" : "");
}

public sealed partial class PitViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private byte[]? _raw;
    private PitData? _pit;
    private List<PitEntryRow> _all = [];

    public ObservableCollection<PitEntryRow> Entries { get; } = [];

    [ObservableProperty]
    private string _header = Strings.PitNoneLoaded;

    [ObservableProperty]
    private string _filter = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveRawCommand), nameof(ExportTextCommand), nameof(UseForFlashCommand))]
    private bool _hasPit;

    private string? _sourcePath;

    public PitViewModel(MainWindowViewModel main)
    {
        _main = main;
    }

    partial void OnFilterChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        Entries.Clear();
        var f = Filter.Trim();
        foreach (var row in _all.Where(r => f.Length == 0
                                            || r.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
                                            || r.FlashFilename.Contains(f, StringComparison.OrdinalIgnoreCase)
                                            || r.Id.ToString() == f))
            Entries.Add(row);
    }

    public void Load(byte[] data, string source)
    {
        var pit = PitData.Parse(data);
        _raw = data;
        _pit = pit;
        _sourcePath = File.Exists(source) ? source : null;
        _all = pit.Entries.Select((e, i) => new PitEntryRow(i, e)).ToList();
        Header = Loc.F(Strings.PitHeaderFormat, source, pit.ProjectName, pit.CpuBootloaderId, pit.LuCount, pit.Entries.Count);
        HasPit = true;
        ApplyFilter();
        _main.Log.Append(Loc.F(Strings.PitLoadedFormat, source, pit.Entries.Count, pit.ProjectName));
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        var file = await _main.Ui.PickFileAsync(Strings.PitOpenTitle, new FileFilter(Strings.FilterPit, "*.pit"));
        if (file == null)
            return;
        try
        {
            Load(await File.ReadAllBytesAsync(file), file);
        }
        catch (Exception e) when (e is PitParseException or IOException)
        {
            await _main.Ui.ShowMessageAsync(Strings.PitReadFailed, e.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(HasPit))]
    private async Task SaveRaw()
    {
        var path = await _main.Ui.SaveFileAsync(Strings.PitSaveTitle, "device.pit", new FileFilter(Strings.FilterPit, "*.pit"));
        if (path != null && _raw != null)
        {
            await File.WriteAllBytesAsync(path, _raw);
            _main.Log.Append(Loc.F(Strings.PitSavedFormat, path));
        }
    }

    [RelayCommand(CanExecute = nameof(HasPit))]
    private async Task ExportText()
    {
        var path = await _main.Ui.SaveFileAsync(Strings.PitExportTitle, "pit.txt", new FileFilter(Strings.FilterText, "*.txt"));
        if (path != null && _pit != null)
        {
            await File.WriteAllTextAsync(path, _pit.ToString());
            _main.Log.Append(Loc.F(Strings.PitExportedFormat, path));
        }
    }

    [RelayCommand(CanExecute = nameof(HasPit))]
    private async Task UseForFlash()
    {
        var path = _sourcePath;
        if (path == null)
        {
            path = await _main.Ui.SaveFileAsync(Strings.PitSaveForFlashTitle, "device.pit", new FileFilter(Strings.FilterPit, "*.pit"));
            if (path == null || _raw == null)
                return;
            await File.WriteAllBytesAsync(path, _raw);
            _sourcePath = path;
        }
        _main.Flash.PitPath = path;
        _main.Navigate(AppPage.Flash);
    }
}
