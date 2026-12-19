using CommunityToolkit.Mvvm.Input;

namespace SamLoader.Gui.ViewModels;

/// <summary>Start page: the connected device and the tasks, most common first.</summary>
public sealed partial class StartViewModel(MainWindowViewModel main)
{
    public DeviceSummaryViewModel Summary => main.Summary;
    public MainWindowViewModel Main => main;

    /// <summary>Guided flow: matching firmware for the connected device, then download, then flash.</summary>
    [RelayCommand]
    private async Task UpdateFirmware()
    {
        main.Navigate(AppPage.Firmware);
        await main.Download.PrepareForConnectedDeviceAsync();
    }

    [RelayCommand]
    private void Open(AppPage page) => main.Navigate(page);
}
