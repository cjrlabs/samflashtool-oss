using System.Runtime.InteropServices;

namespace SamLoader.Gui;

/// <summary>
/// Windows "Animation effects" setting (Settings → Accessibility → Visual effects). When it is off,
/// the app drops page transitions instead of animating them.
/// </summary>
internal static partial class SystemMotion
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    public static bool AnimationsEnabled
    {
        get
        {
            try
            {
                return !SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;
            }
            catch (EntryPointNotFoundException)
            {
                return true;
            }
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);
}
