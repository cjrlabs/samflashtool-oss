namespace SamLoader.Gui;

/// <summary>
/// Well-known folders. App data lives in %LocalAppData%\SamFlashTool and survives uninstalling;
/// the installed program itself lives in %LocalAppData%\SamFlashTool.App (Velopack).
/// </summary>
internal static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SamFlashTool");
}
