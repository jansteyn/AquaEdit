using AquaEdit.UI.Avalonia.Services;
using AquaEdit.UI.Avalonia.ViewModels;
using AquaEdit.UI.Avalonia.Views.Dialogs;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace AquaEdit.UI.Avalonia.Views;

/// <summary>Shows dialogs on top of the main window.</summary>
internal sealed class WindowShell(Window owner) : IShell
{
    public async Task<string?> PickFileToOpenAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            FileTypeFilter =
            [
                FilePickerFileTypes.All,
                new FilePickerFileType("Text and logs") { Patterns = ["*.txt", "*.log", "*.csv", "*.json", "*.xml", "*.sql"] },
            ],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    public async Task<string?> PickFileToSaveAsync(string? currentPath)
    {
        var folder = Path.GetDirectoryName(currentPath);
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save As",
            SuggestedFileName = Path.GetFileName(currentPath),
            SuggestedStartLocation = string.IsNullOrEmpty(folder) ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(folder),
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public Task ShowErrorAsync(string title, string message) =>
        new MessageDialog(title, message, "OK").ShowDialog<int?>(owner);

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        await new MessageDialog(title, message, confirmText, "Cancel").ShowDialog<int?>(owner) == 0;

    public async Task<UnsavedChoice> AskToSaveAsync(string fileName) =>
        await new MessageDialog("Unsaved changes", $"Save your changes to {fileName}?", "Save", "Don't Save", "Cancel")
            .ShowDialog<int?>(owner) switch
        {
            0 => UnsavedChoice.Save,
            1 => UnsavedChoice.Discard,
            _ => UnsavedChoice.Cancel,
        };

    public Task<long?> AskForLineAsync(GoToLineViewModel viewModel) =>
        new GoToLineDialog { DataContext = viewModel }.ShowDialog<long?>(owner);

    public Task ShowSettingsAsync(SettingsViewModel viewModel) => new SettingsDialog { DataContext = viewModel }.ShowDialog(owner);
    public Task ShowPluginsAsync(PluginManagerViewModel viewModel) => new PluginManagerDialog { DataContext = viewModel }.ShowDialog(owner);
    public Task ShowAboutAsync(AboutViewModel viewModel) => new AboutDialog { DataContext = viewModel }.ShowDialog(owner);

    public async Task<string?> GetClipboardTextAsync() =>
        owner.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;

    public async Task SetClipboardTextAsync(string text)
    {
        if (owner.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    public void Close() => owner.Close();
}
