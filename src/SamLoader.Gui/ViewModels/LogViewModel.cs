using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Gui.Resources;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

/// <summary>Thread-safe application log, shown under "Show details" in the operation panel.</summary>
public sealed partial class LogViewModel : ObservableObject
{
    private const int MaxLines = 5000;
    private readonly ConcurrentQueue<string> _pending = new();
    private readonly IUiServices _ui;
    private readonly LogFile _file = new();
    private readonly List<string> _batch = [];

    public ObservableCollection<string> Lines { get; } = [];

    [ObservableProperty]
    private bool _verbose;

    [ObservableProperty]
    private string? _lastLine;

    /// <summary>Raised on the UI thread after new lines were appended.</summary>
    public event Action? LinesAppended;

    public LogViewModel(IUiServices ui)
    {
        _ui = ui;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => Flush());
        timer.Start();
    }

    /// <summary>Appends a message (callable from any thread).</summary>
    public void Append(string message)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        foreach (var line in message.Replace("\r", "").Split('\n'))
        {
            if (line.Length > 0)
                _pending.Enqueue($"[{stamp}] {line}");
        }
    }

    private void Flush()
    {
        var any = false;
        _batch.Clear();
        while (_pending.TryDequeue(out var line))
        {
            Lines.Add(line);
            _batch.Add(line);
            LastLine = line;
            any = true;
        }
        _file.Write(_batch);
        while (Lines.Count > MaxLines)
            Lines.RemoveAt(0);
        if (any)
            LinesAppended?.Invoke();
    }

    /// <summary>Writes what is still pending and closes the log file (on exit).</summary>
    public void Close()
    {
        Flush();
        _file.Dispose();
    }

    [RelayCommand]
    private void Clear() => Lines.Clear();

    [RelayCommand]
    private Task Copy() => _ui.SetClipboardTextAsync(string.Join(Environment.NewLine, Lines));

    /// <summary>Saves the log as a text file, e.g. to send it to support.</summary>
    [RelayCommand]
    private async Task Save()
    {
        var name = $"SamFlashTool-{DateTime.Now:yyyyMMdd-HHmmss}.log";
        var path = await _ui.SaveFileAsync(Strings.LogSaveTitle, name, new FileFilter(Strings.FilterLog, "*.log", "*.txt"));
        if (path == null)
            return;
        try
        {
            await File.WriteAllLinesAsync(path, Lines);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _ui.ShowMessageAsync(Strings.LogSaveTitle, e.Message);
        }
    }
}
