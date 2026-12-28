using AquaEdit.UI.Avalonia.ViewModels;

namespace AquaEdit.UI.Avalonia.Services;

public enum UnsavedChoice { Save, Discard, Cancel }

/// <summary>What the view models need from the window: dialogs, file pickers and the clipboard.</summary>
public interface IShell
{
    Task<string?> PickFileToOpenAsync();
    Task<string?> PickFileToSaveAsync(string? currentPath);
    Task ShowErrorAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string confirmText);
    Task<UnsavedChoice> AskToSaveAsync(string fileName);
    Task<long?> AskForLineAsync(GoToLineViewModel viewModel);
    Task ShowSettingsAsync(SettingsViewModel viewModel);
    Task ShowPluginsAsync(PluginManagerViewModel viewModel);
    Task ShowAboutAsync(AboutViewModel viewModel);
    Task<string?> GetClipboardTextAsync();
    Task SetClipboardTextAsync(string text);
    void Close();
}
