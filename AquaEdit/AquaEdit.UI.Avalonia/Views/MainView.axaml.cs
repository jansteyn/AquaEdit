using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AquaEdit.UI.Avalonia.Views;

public partial class MainView : UserControl
{
    private MainViewModel? _main;
    private Control? _lastFocused;

    public MainView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as MainViewModel);

        // Remembered here, because the focus is already gone when the progress overlay covers everything.
        Editor.AddHandler(GotFocusEvent, (_, e) => _lastFocused = e.Source as Control, handledEventsToo: true);
        SearchPanel.AddHandler(GotFocusEvent, (_, e) => _lastFocused = e.Source as Control, handledEventsToo: true);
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
        if (isIdleAgain && _main!.IsSearchVisible && _lastFocused is { } last && SearchPanel.IsVisualAncestorOf(last))
        {
            Dispatcher.UIThread.Post(() => last.Focus());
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
