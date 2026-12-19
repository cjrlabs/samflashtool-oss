using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SamLoader.Gui.ViewModels;
using SamLoader.Gui.Views;

namespace SamLoader.Gui;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var vm = new MainWindowViewModel(new Services.UiServices(window));
            SettingsViewModel.ApplyTheme(vm.Settings.Theme);
            window.DataContext = vm;
            window.Closing += (_, _) => vm.SaveSettings();
            desktop.Exit += (_, _) =>
            {
                vm.Adb.Shutdown();
                vm.Log.Close();
            };
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
