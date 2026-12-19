using SamLoader.Gui.Resources;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Core.Odin;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

public sealed partial class Md5Row(string path) : ObservableObject
{
    public string Path { get; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOk), nameof(IsFailed))]
    private string _status = Strings.Md5Pending;

    public bool IsOk => Status.StartsWith('✔');
    public bool IsFailed => Status.StartsWith('✘');
}

public sealed partial class ToolsViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public ObservableCollection<Md5Row> Md5Files { get; } = [];

    public bool HasFiles => Md5Files.Count > 0;

    public ToolsViewModel(MainWindowViewModel main)
    {
        _main = main;
        Md5Files.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasFiles));
    }

    [RelayCommand]
    private async Task AddMd5Files()
    {
        var files = await _main.Ui.PickFilesAsync(Strings.PickMd5Files, new FileFilter(Strings.FilterFirmwarePackage, "*.tar.md5", "*.md5"));
        foreach (var f in files.Where(f => Md5Files.All(r => r.Path != f)))
            Md5Files.Add(new Md5Row(f));
    }

    [RelayCommand]
    private void ClearMd5Files() => Md5Files.Clear();

    [RelayCommand]
    private Task VerifyMd5() => _main.RunExclusiveAsync(Strings.Md5Op, async ct =>
    {
        var progress = _main.CreateProgress();
        var failures = 0;
        foreach (var row in Md5Files.ToList())
        {
            row.Status = Strings.Md5Checking;
            try
            {
                await Task.Run(() => Md5Verifier.VerifyFooter(row.Path, progress, ct), ct);
                row.Status = "✔ OK";
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                row.Status = "✘ " + e.Message;
                failures++;
            }
        }
        if (failures > 0)
            throw new InvalidDataException(Loc.F(Strings.Md5FailuresFormat, failures));
    }, cancellable: true);
}
