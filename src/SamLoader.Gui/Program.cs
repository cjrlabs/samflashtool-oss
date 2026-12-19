using System.Globalization;
using Avalonia;
using SamLoader.Gui.Services;
using Velopack;

namespace SamLoader.Gui;

internal static class Program
{
    /// <summary>The Windows display language, before a language from the settings replaces it.</summary>
    public static CultureInfo SystemUICulture { get; private set; } = CultureInfo.CurrentUICulture;

    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack's install/update/uninstall hooks run (and exit) here, before anything else.
        VelopackApp.Build().SetArgs(args).Run();

        SystemUICulture = CultureInfo.CurrentUICulture;
        ApplyLanguage(AppSettings.Load().Language);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// Only the UI language changes; dates and numbers keep following the Windows region settings.
    /// Runs before any string is read, so cached formats are in the right language.
    /// </summary>
    private static void ApplyLanguage(string? language)
    {
        if (language is null)
            return;
        var culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
