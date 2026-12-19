using System.Text.Json;
using System.Text.Json.Serialization;
using SamLoader.Core.Usb;

namespace SamLoader.Gui.Services;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>Persisted user settings (%LocalAppData%\SamFlashTool\settings.json).</summary>
public sealed class AppSettings
{
    public string Model { get; set; } = "";
    public string Region { get; set; } = "";
    public string OutputDirectory { get; set; } = "";
    public int Threads { get; set; } = 8;
    public UsbBackend Backend { get; set; } = DeviceManager.DefaultBackend;
    public string? SerialPort { get; set; }
    public bool Verbose { get; set; }
    public bool AutoExtract { get; set; } = true;
    public bool DeleteZipAfterExtract { get; set; }

    /// <summary>Follows Windows unless the user picks light or dark.</summary>
    public AppTheme Theme { get; set; }

    /// <summary>Shows the risky options (PIT, NAND erase, CSC change, skipping checks, single images).</summary>
    public bool ExpertMode { get; set; }

    /// <summary>"Keep data" (HOME_CSC) instead of a clean install (CSC) when packages are assigned.</summary>
    public bool KeepData { get; set; } = true;

    /// <summary>"en", "de" or null for the Windows display language.</summary>
    public string? Language { get; set; }

    /// <summary>Languages with a translation. The first one is the fallback.</summary>
    public static readonly IReadOnlyList<string> SupportedLanguages = ["en", "de"];

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppSettingsJson.Default.AppSettings) ?? new AppSettings();
                if (settings.Language is { } language && !SupportedLanguages.Contains(language))
                    settings.Language = null;
                return settings;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // fall back to defaults
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, AppSettingsJson.Default.AppSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // settings are best effort
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJson : JsonSerializerContext;
