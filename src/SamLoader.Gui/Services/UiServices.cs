using SamLoader.Gui.Resources;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace SamLoader.Gui.Services;

/// <summary>File type filter for file pickers.</summary>
public sealed record FileFilter(string Name, params string[] Patterns);

/// <summary>UI services (dialogs, clipboard) abstracted away from the view models.</summary>
public interface IUiServices
{
    Task<string?> PickFileAsync(string title, params FileFilter[] filters);
    Task<IReadOnlyList<string>> PickFilesAsync(string title, params FileFilter[] filters);
    Task<string?> PickFolderAsync(string title);
    Task<string?> SaveFileAsync(string title, string suggestedName, params FileFilter[] filters);
    Task<bool> ConfirmAsync(string title, string message, string? confirmText = null);
    Task ShowMessageAsync(string title, string message);
    Task SetClipboardTextAsync(string text);
}

public sealed class UiServices(Window owner) : IUiServices
{
    private static List<FilePickerFileType>? ToTypes(FileFilter[] filters) =>
        filters.Length == 0
            ? null
            : filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns })
                .Append(FilePickerFileTypes.All).ToList();

    public async Task<string?> PickFileAsync(string title, params FileFilter[] filters) =>
        (await PickFilesInternal(title, false, filters)).FirstOrDefault();

    public Task<IReadOnlyList<string>> PickFilesAsync(string title, params FileFilter[] filters) =>
        PickFilesInternal(title, true, filters);

    private async Task<IReadOnlyList<string>> PickFilesInternal(string title, bool multiple, FileFilter[] filters)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = multiple,
            FileTypeFilter = ToTypes(filters),
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p != null);
    }

    public async Task<string?> SaveFileAsync(string title, string suggestedName, params FileFilter[] filters)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = ToTypes(filters),
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null) =>
        ShowDialog(title, message, confirmText ?? Strings.CommonContinue, Strings.CommonCancel);

    public Task ShowMessageAsync(string title, string message) => ShowDialog(title, message, "OK", null);

    public async Task SetClipboardTextAsync(string text)
    {
        if (owner.Clipboard != null)
            await owner.Clipboard.SetTextAsync(text);
    }

    private async Task<bool> ShowDialog(string title, string message, string okText, string? cancelText)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };

        var ok = new Button { Content = okText, IsDefault = true, MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        ok.Click += (_, _) => dialog.Close(true);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        if (cancelText != null)
        {
            var cancel = new Button { Content = cancelText, IsCancel = true, MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
            cancel.Click += (_, _) => dialog.Close(false);
            buttons.Children.Add(cancel);
        }
        buttons.Children.Add(ok);

        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                buttons,
            },
        };

        return await dialog.ShowDialog<bool>(owner);
    }
}
