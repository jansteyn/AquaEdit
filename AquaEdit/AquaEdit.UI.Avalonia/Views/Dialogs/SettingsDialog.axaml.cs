using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AquaEdit.UI.Avalonia.Views.Dialogs;

public partial class SettingsDialog : Window
{
    public SettingsDialog() => InitializeComponent();

    private SettingsViewModel? Settings => DataContext as SettingsViewModel;

    private void OnReset(object? sender, RoutedEventArgs e) => Settings?.Reset();
    private void OnApply(object? sender, RoutedEventArgs e) => Settings?.Apply();
    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        Settings?.Apply();
        Close();
    }
}
