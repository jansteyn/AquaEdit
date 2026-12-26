using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace AquaEdit.UI.Avalonia.Views;

public partial class MainView : UserControl
{
    private MainViewModel? _main;

    public MainView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as MainViewModel);
    }

    private void Attach(MainViewModel? main)
    {
        if (_main is not null)
        {
            _main.PropertyChanged -= OnMainChanged;
            _main.SearchFocusRequested -= OnSearchFocusRequested;
        }
        _main = main;
        if (main is not null)
        {
            main.PropertyChanged += OnMainChanged;
            main.SearchFocusRequested += OnSearchFocusRequested;
        }
    }

    // Posted, because a control that has only just become visible cannot take the focus yet.
    private void OnMainChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var isSearchClosing = e.PropertyName == nameof(MainViewModel.IsSearchVisible) && !_main!.IsSearchVisible;
        var isIdleAgain = e.PropertyName == nameof(MainViewModel.IsBusy) && !_main!.IsBusy;
        if (isIdleAgain && _main!.IsSearchVisible)
        {
            Dispatcher.UIThread.Post(SearchPanel.FocusSearchBox);
            return;
        }
        if (e.PropertyName == nameof(MainViewModel.ActiveEditor) || isSearchClosing || isIdleAgain)
            Dispatcher.UIThread.Post(Editor.FocusText);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && _main is { IsSearchVisible: true })
        {
            _main.IsSearchVisible = false;
            e.Handled = true;
        }
    }

    private void OnSearchFocusRequested(object? sender, EventArgs e) => Dispatcher.UIThread.Post(SearchPanel.FocusSearchBox);
}
