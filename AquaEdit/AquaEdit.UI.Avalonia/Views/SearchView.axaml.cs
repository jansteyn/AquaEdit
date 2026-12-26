using System.Windows.Input;
using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AquaEdit.UI.Avalonia.Views;

public partial class SearchView : UserControl
{
    public SearchView() => InitializeComponent();

    public void FocusSearchBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not MainViewModel main)
            return;

        ICommand? command = e.Key switch
        {
            Key.Enter when ReplaceBox.IsFocused => main.Search.ReplaceCommand,
            Key.Enter when SearchBox.IsFocused && e.KeyModifiers == KeyModifiers.Shift => main.Search.FindPreviousCommand,
            Key.Enter when SearchBox.IsFocused => main.Search.FindNextCommand,
            _ => null,
        };
        if (command is null)
            return;
        e.Handled = true;
        if (command.CanExecute(null))
            command.Execute(null);
    }
}
