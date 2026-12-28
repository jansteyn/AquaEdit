using AquaEdit.Core.Plugins;
using ReactiveUI;

namespace AquaEdit.UI.Avalonia.ViewModels;

/// <summary>Shows which plugins were loaded at startup and what went wrong with the others.</summary>
public sealed class PluginManagerViewModel(PluginManager plugins, string folder) : ViewModelBase
{
    private IEditorPlugin? _selectedPlugin = plugins.LoadedPlugins.FirstOrDefault();

    public IReadOnlyList<IEditorPlugin> Plugins { get; } = plugins.LoadedPlugins;
    public bool HasNoPlugins => Plugins.Count == 0;
    public string FolderText => $"Plugins are loaded at startup from {folder}";
    public string Log { get; } = string.Join(Environment.NewLine, plugins.Log);

    public IEditorPlugin? SelectedPlugin
    {
        get => _selectedPlugin;
        set => this.RaiseAndSetIfChanged(ref _selectedPlugin, value);
    }
}
