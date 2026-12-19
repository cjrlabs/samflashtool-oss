namespace SamLoader.Gui.Services;

/// <summary>
/// The official Samsung USB driver. Download mode needs its modem driver (ssudmdm.inf, the COM port Odin talks to).
/// It is never shipped with the app: the user installs it from Samsung's site.
/// </summary>
public static class SamsungDriver
{
    /// <summary>Samsung's official download page for the Windows USB driver.</summary>
    public static readonly Uri DownloadPage = new("https://developer.samsung.com/android-usb-driver");

    /// <summary>
    /// Whether the modem driver package is in the Windows driver store. This works without admin rights and also
    /// finds drivers that came through Windows Update (they have no entry under "Apps").
    /// </summary>
    public static bool IsInstalled()
    {
        try
        {
            var store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DriverStore", "FileRepository");
            return Directory.EnumerateDirectories(store, "ssudmdm.inf_*").Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Unknown: do not nag.
            return true;
        }
    }
}
