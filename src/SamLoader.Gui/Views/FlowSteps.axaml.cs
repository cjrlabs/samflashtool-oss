using System.Globalization;
using Avalonia;
using Avalonia.Controls;

namespace SamLoader.Gui.Views;

/// <summary>Step indicator of the guided flow: device, choose firmware, download and extract, flash.</summary>
public sealed partial class FlowSteps : UserControl
{
    public static readonly StyledProperty<int> CurrentProperty =
        AvaloniaProperty.Register<FlowSteps, int>(nameof(Current), 1);

    public FlowSteps()
    {
        InitializeComponent();
        Update();
    }

    /// <summary>1-based number of the current step.</summary>
    public int Current
    {
        get => GetValue(CurrentProperty);
        set => SetValue(CurrentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CurrentProperty)
            Update();
    }

    private void Update()
    {
        Border[] steps = [Step1, Step2, Step3, Step4];
        TextBlock[] numbers = [Num1, Num2, Num3, Num4];
        TextBlock[] labels = [Label1, Label2, Label3, Label4];
        for (var i = 0; i < steps.Length; i++)
        {
            var n = i + 1;
            var done = n < Current;
            var current = n == Current;
            steps[i].Classes.Set("done", done);
            steps[i].Classes.Set("current", current);
            labels[i].Classes.Set("done", done);
            labels[i].Classes.Set("current", current);
            numbers[i].Text = done ? "✓" : n.ToString(CultureInfo.CurrentCulture);
        }
    }
}
