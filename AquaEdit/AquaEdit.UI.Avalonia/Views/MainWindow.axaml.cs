using AquaEdit.UI.Avalonia.Services;
using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;

namespace AquaEdit.UI.Avalonia.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _autoSave = new();
    private readonly MainViewModel _main;
    private bool _isClosingConfirmed;
    private bool _isAskingToClose;

    public MainWindow() : this(SettingsStore.Default)
    {
    }

    public MainWindow(SettingsStore store)
    {
        InitializeComponent();

        _main = new MainViewModel(new WindowShell(this), store);
        DataContext = _main;
        SetShortcuts();
        _main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Settings))
                ApplySettings();
        };
        _autoSave.Tick += async (_, _) => await _main.AutoSaveAsync();
        ApplySettings();
    }

    public MainViewModel Main => _main;

    private void ApplySettings()
    {
        var settings = _main.Settings;
        if (global::Avalonia.Application.Current is { } app)
        {
            app.RequestedThemeVariant = settings.Theme switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }

        var interval = TimeSpan.FromMinutes(settings.AutoSaveMinutes);
        if (_autoSave.Interval != interval)
            _autoSave.Interval = interval;
        _autoSave.IsEnabled = settings.AutoSave;
    }

    private void SetShortcuts()
    {
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        Bind(NewItem, _main.NewFileCommand, Key.N, command);
        Bind(OpenItem, _main.OpenFileCommand, Key.O, command);
        Bind(SaveItem, _main.SaveCommand, Key.S, command);
        Bind(SaveAsItem, _main.SaveAsCommand, Key.S, command | KeyModifiers.Shift);
        Bind(CloseItem, _main.CloseFileCommand, Key.W, command);
        Bind(FindItem, _main.ShowSearchCommand, Key.F, command);
        Bind(FindNextItem, _main.Search.FindNextCommand, Key.F3, KeyModifiers.None);
        Bind(FindPreviousItem, _main.Search.FindPreviousCommand, Key.F3, KeyModifiers.Shift);
        Bind(GoToItem, _main.GoToLineCommand, Key.G, command);

        // Shown only. As window-wide shortcuts these would take over from the search boxes;
        // the text view handles them itself.
        UndoItem.InputGesture = new KeyGesture(Key.Z, command);
        RedoItem.InputGesture = new KeyGesture(Key.Y, command);
        CutItem.InputGesture = new KeyGesture(Key.X, command);
        CopyItem.InputGesture = new KeyGesture(Key.C, command);
        PasteItem.InputGesture = new KeyGesture(Key.V, command);
        SelectAllItem.InputGesture = new KeyGesture(Key.A, command);
    }

    // Bound to the window, because items of a closed menu do not receive their own hot keys.
    private void Bind(MenuItem item, System.Windows.Input.ICommand shortcut, Key key, KeyModifiers modifiers)
    {
        var gesture = new KeyGesture(key, modifiers);
        item.InputGesture = gesture;
        KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = shortcut });
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_isClosingConfirmed || e.Cancel)
            return;

        // The answer comes later, so stay open now and close again once it is yes.
        e.Cancel = true;
        if (_isAskingToClose)
            return;
        _isAskingToClose = true;
        try
        {
            _isClosingConfirmed = await _main.CloseAllAsync();
        }
        finally
        {
            _isAskingToClose = false;
        }
        if (_isClosingConfirmed)
            Dispatcher.UIThread.Post(Close);
    }

    protected override void OnClosed(EventArgs e)
    {
        _autoSave.Stop();
        base.OnClosed(e);
    }
}
