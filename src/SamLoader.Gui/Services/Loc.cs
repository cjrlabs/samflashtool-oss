using System.Globalization;

namespace SamLoader.Gui.Services;

/// <summary>Formats a localized string from <c>Strings</c> with the user's number and date format.</summary>
public static class Loc
{
    public static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
