using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Gui.Resources;
using SamLoader.Gui.Services;

namespace SamLoader.Gui.ViewModels;

/// <summary>A language in the settings; <see cref="Code"/> null means the Windows display language.</summary>
public sealed record LanguageOption(string? Code, string Name)
{
    public override string ToString() => Name;
}

public sealed record ThemeOption(AppTheme Theme, string Name)
{
    public override string ToString() => Name;
}

/// <summary>The settings page: language, theme, expert mode, updates, downloads, ADB/driver, support.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    /// <summary>The language the UI was started in; changing it needs a restart.</summary>
    private readonly string? _startLanguage;

    private readonly MainWindowViewModel _main;

    public SettingsViewModel(MainWindowViewModel main)
    {
        _main = main;
        _startLanguage = main.Settings.Language;
        Languages =
        [
            new(null, Loc.F(Strings.SettingsLanguageSystemFormat, Program.SystemUICulture.NativeName)),
            new("en", "English"),
            new("de", "Deutsch"),
        ];
        _selectedLanguage = Languages.First(l => l.Code == _startLanguage);
        _selectedTheme = Themes.First(t => t.Theme == main.Settings.Theme);
    }

    public MainWindowViewModel Main => _main;
    public UpdatesViewModel Updates => _main.Updates;
    public AdbViewModel Adb => _main.Adb;
    public DownloadViewModel Download => _main.Download;

    public string VersionText => _main.Title;

    public IReadOnlyList<LanguageOption> Languages { get; }

    public IReadOnlyList<ThemeOption> Themes { get; } =
    [
        new(AppTheme.System, Strings.ThemeSystem),
        new(AppTheme.Light, Strings.ThemeLight),
        new(AppTheme.Dark, Strings.ThemeDark),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanguageNeedsRestart))]
    private LanguageOption _selectedLanguage;

    [ObservableProperty]
    private ThemeOption _selectedTheme;

    public bool LanguageNeedsRestart => SelectedLanguage.Code != _startLanguage;

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        _main.Settings.Language = value.Code;
        _main.SaveSettings();
    }

    partial void OnSelectedThemeChanged(ThemeOption value)
    {
        _main.Settings.Theme = value.Theme;
        ApplyTheme(value.Theme);
        _main.SaveSettings();
    }

    public static void ApplyTheme(AppTheme theme)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = theme switch
            {
                AppTheme.Light => ThemeVariant.Light,
                AppTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    /// <summary>Starts a new instance and closes this one (language change).</summary>
    [RelayCommand]
    private void Restart()
    {
        if (_main.IsBusy || Environment.ProcessPath is not { } exe)
            return;
        _main.SaveSettings();
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _main.Log.Append(e.Message);
            return;
        }
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    [RelayCommand]
    private Task ExportLog() => _main.Log.SaveCommand.ExecuteAsync(null);

    /// <summary>THIRD-PARTY-NOTICES.txt ships next to the exe.</summary>
    [RelayCommand]
    private void OpenLicenses() => Open(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt"));

    /// <summary>The app's own license (GPL-3.0), shipped as LICENSE.txt next to the exe.</summary>
    [RelayCommand]
    private void OpenAppLicense() => Open(Path.Combine(AppContext.BaseDirectory, "LICENSE.txt"));

    [RelayCommand]
    private void OpenSourceCode() => Start(AppLinks.SourceRepository.AbsoluteUri);

    [RelayCommand]
    private void OpenLogFolder()
    {
        Directory.CreateDirectory(LogFile.Directory);
        Open(LogFile.Directory);
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        Open(AppPaths.DataDirectory);
    }

    private void Open(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            Start(path);
    }

    /// <summary>Opens a file, folder or web address with its Windows default.</summary>
    private void Start(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _main.Log.Append(Loc.F(Strings.OpenFolderFailedFormat, e.Message));
        }
    }
}
