using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AquaEdit.UI.Avalonia.Views.Dialogs;

public partial class PluginManagerDialog : Window
{
    public PluginManagerDialog() => InitializeComponent();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
