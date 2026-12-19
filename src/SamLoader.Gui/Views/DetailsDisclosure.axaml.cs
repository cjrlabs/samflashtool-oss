using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace SamLoader.Gui.Views;

/// <summary>The app's one "Show details" pattern: collapsed technical text under a quiet toggle.</summary>
public sealed partial class DetailsDisclosure : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<DetailsDisclosure, string?>(nameof(Text));

    /// <summary>Points right when closed, down when open.</summary>
    public static readonly IValueConverter ChevronAngle =
        new FuncValueConverter<bool?, double>(open => open == true ? 90 : 0);

    public DetailsDisclosure()
    {
        InitializeComponent();
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
