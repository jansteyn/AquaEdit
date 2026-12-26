using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AquaEdit.UI.Avalonia.Views.Dialogs;

public partial class GoToLineDialog : Window
{
    public GoToLineDialog()
    {
        InitializeComponent();
        Opened += (_, _) => LineBox.Focus();
    }

    private void OnGo(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GoToLineViewModel { IsValid: true, LineNumber: { } line })
            Close((long?)line);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
