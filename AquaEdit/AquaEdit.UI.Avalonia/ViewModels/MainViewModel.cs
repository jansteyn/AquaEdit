using System.Collections.ObjectModel;
using AquaEdit.Core;
using AquaEdit.Core.Plugins;
using AquaEdit.UI.Avalonia.Services;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AquaEdit.UI.Avalonia.ViewModels;

/// <summary>The open documents and everything the menus can do.</summary>
public sealed class MainViewModel : ViewModelBase
{
    private const int MaxRecentFiles = 10;

    private readonly IShell _shell;
    private readonly SettingsStore _store;
    private readonly PluginManager _plugins = new();
    private CancellationTokenSource? _busyCancellation;
    private AppSettings _settings;
    private EditorViewModel? _activeEditor;
    private bool _isSearchVisible;
    private bool _isBusy;
    private string _busyText = "";
    private int _busyProgress;
    private string _message = "Ready";
    private int _untitledCount;
    private int _autoSaveHolds;

    public MainViewModel(IShell shell, SettingsStore store)
    {
        _shell = shell;
        _store = store;
        _settings = store.Load();
        RecentFiles = new ObservableCollection<string>(_settings.RecentFiles);

        var isIdle = this.WhenAnyValue(x => x.IsBusy, busy => !busy);
        var hasEditor = this.WhenAnyValue(x => x.ActiveEditor, x => x.IsBusy, (editor, busy) => editor is not null && !busy);

        NewFileCommand = ReactiveCommand.Create(NewFile, isIdle);
        OpenFileCommand = ReactiveCommand.CreateFromTask(PickAndOpenAsync, isIdle);
        OpenRecentCommand = ReactiveCommand.CreateFromTask<string>(OpenFileAsync, isIdle);
        SaveCommand = ReactiveCommand.CreateFromTask(async () => { await SaveAsync(ActiveEditor!); }, hasEditor);
        SaveAsCommand = ReactiveCommand.CreateFromTask(async () => { await SaveAsAsync(ActiveEditor!); }, hasEditor);
        SaveAllCommand = ReactiveCommand.CreateFromTask(SaveAllAsync, hasEditor);
        CloseFileCommand = ReactiveCommand.CreateFromTask(async () => { await CloseAsync(ActiveEditor!); }, hasEditor);
        CloseDocumentCommand = ReactiveCommand.CreateFromTask<EditorViewModel>(async document => { await CloseAsync(document); }, isIdle);
        ExitCommand = ReactiveCommand.Create(_shell.Close, isIdle);

        UndoCommand = ReactiveCommand.Create(() => ActiveEditor!.Undo(), hasEditor);
        RedoCommand = ReactiveCommand.Create(() => ActiveEditor!.Redo(), hasEditor);
        CutCommand = ReactiveCommand.CreateFromTask(() => CopyAsync(cut: true), hasEditor);
        CopyCommand = ReactiveCommand.CreateFromTask(() => CopyAsync(cut: false), hasEditor);
        PasteCommand = ReactiveCommand.CreateFromTask(PasteAsync, hasEditor);
        SelectAllCommand = ReactiveCommand.Create(() => ActiveEditor!.SelectAll(), hasEditor);

        ShowSearchCommand = ReactiveCommand.Create(ShowSearch, hasEditor);
        HideSearchCommand = ReactiveCommand.Create(() => { IsSearchVisible = false; });
        GoToLineCommand = ReactiveCommand.CreateFromTask(GoToLineAsync, hasEditor);
        CancelBusyCommand = ReactiveCommand.Create(() => _busyCancellation?.Cancel());

        SettingsCommand = ReactiveCommand.CreateFromTask(
            () => _shell.ShowSettingsAsync(new SettingsViewModel(Settings, ApplySettings)), isIdle);
        PluginManagerCommand = ReactiveCommand.CreateFromTask(
            () => _shell.ShowPluginsAsync(new PluginManagerViewModel(_plugins, PluginFolder)), isIdle);
        AboutCommand = ReactiveCommand.CreateFromTask(() => _shell.ShowAboutAsync(new AboutViewModel()), isIdle);

        Search = new SearchViewModel(this);

        _plugins.Notification += text => Message = text;
        _plugins.DiscoverPlugins(PluginFolder);
    }

    private static string PluginFolder => Path.Combine(AppContext.BaseDirectory, "Plugins");

    public ObservableCollection<EditorViewModel> Documents { get; } = [];
    public ObservableCollection<string> RecentFiles { get; }
    public SearchViewModel Search { get; }

    public AppSettings Settings
    {
        get => _settings;
        private set => this.RaiseAndSetIfChanged(ref _settings, value);
    }

    public EditorViewModel? ActiveEditor
    {
        get => _activeEditor;
        set
        {
            if (_activeEditor == value)
                return;
            Search?.Clear();
            if (_activeEditor is not null)
                _activeEditor.PropertyChanged -= OnActiveEditorChanged;
            this.RaiseAndSetIfChanged(ref _activeEditor, value);
            if (value is not null)
                value.PropertyChanged += OnActiveEditorChanged;
            else
                IsSearchVisible = false;
            _plugins.ActiveBuffer = value?.Buffer;
            this.RaisePropertyChanged(nameof(Title));
        }
    }

    private void OnActiveEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditorViewModel.IsDirty) or nameof(EditorViewModel.FileName))
            this.RaisePropertyChanged(nameof(Title));
        else if (e.PropertyName == nameof(EditorViewModel.Message))
            Message = ((EditorViewModel)sender!).Message;
    }

    public string Title => ActiveEditor is { } editor ? $"{(editor.IsDirty ? "*" : "")}{editor.FileName} - AquaEdit" : "AquaEdit";

    public string Message
    {
        get => _message;
        set => this.RaiseAndSetIfChanged(ref _message, value);
    }

    public bool IsSearchVisible
    {
        get => _isSearchVisible;
        set
        {
            if (_isSearchVisible && !value)
                Search.Clear();
            this.RaiseAndSetIfChanged(ref _isSearchVisible, value);
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    public string BusyText
    {
        get => _busyText;
        private set => this.RaiseAndSetIfChanged(ref _busyText, value);
    }

    public int BusyProgress
    {
        get => _busyProgress;
        private set => this.RaiseAndSetIfChanged(ref _busyProgress, value);
    }

    /// <summary>Raised when the search box should take the focus.</summary>
    public event EventHandler? SearchFocusRequested;

    public ReactiveCommand<RxVoid, RxVoid> NewFileCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> OpenFileCommand { get; }
    public ReactiveCommand<string, RxVoid> OpenRecentCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveAsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveAllCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseFileCommand { get; }
    public ReactiveCommand<EditorViewModel, RxVoid> CloseDocumentCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ExitCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> UndoCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> RedoCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CutCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CopyCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> PasteCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SelectAllCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ShowSearchCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> HideSearchCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> GoToLineCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CancelBusyCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SettingsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> PluginManagerCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> AboutCommand { get; }

    /// <summary>
    /// Runs long work behind the progress overlay, with the document locked. Shows errors and returns
    /// whether the work completed.
    /// </summary>
    public async Task<bool> RunBusyAsync(
        string text, string errorTitle, EditorViewModel? editor, Func<IProgress<double>, CancellationToken, Task> work)
    {
        if (IsBusy)
            return false;

        using var cancellation = _busyCancellation = new CancellationTokenSource();
        BusyText = text;
        BusyProgress = 0;
        IsBusy = true;
        if (editor is not null)
            editor.IsReadOnly = true;

        string? error = null;
        try
        {
            await work(new PercentProgress(p => BusyProgress = p), cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            Message = "Cancelled";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Message = errorTitle;
        }
        finally
        {
            if (editor is not null)
                editor.IsReadOnly = false;
            IsBusy = false;
            _busyCancellation = null;
        }

        await _shell.ShowErrorAsync(errorTitle, error);
        return false;
    }

    public Task ShowErrorAsync(string title, string message) => _shell.ShowErrorAsync(title, message);

    // Files

    private void NewFile()
    {
        var buffer = TextBuffer.CreateEmpty(DocumentEncoding.FromName(Settings.DefaultEncoding), options: Settings.BufferOptions);
        AddDocument(new EditorViewModel(buffer, $"Untitled {++_untitledCount}"));
    }

    private void AddDocument(EditorViewModel editor)
    {
        Documents.Add(editor);
        ActiveEditor = editor;
        _plugins.NotifyDocumentOpened(editor.Buffer);
    }

    private async Task PickAndOpenAsync()
    {
        if (await _shell.PickFileToOpenAsync() is { } path)
            await OpenFileAsync(path);
    }

    public async Task OpenFileAsync(string path)
    {
        path = Path.GetFullPath(path);
        if (FindOpen(path) is { } open)
        {
            ActiveEditor = open;
            return;
        }

        TextBuffer? buffer = null;
        var opened = await RunBusyAsync($"Opening {Path.GetFileName(path)}", "The file could not be opened", null,
            async (progress, token) => buffer = await TextBuffer.OpenAsync(path, Settings.BufferOptions, progress, token));
        if (!opened)
            return;

        AddDocument(new EditorViewModel(buffer!));
        AddRecentFile(path);
        Message = $"Opened {Path.GetFileName(path)}";
    }

    private EditorViewModel? FindOpen(string path)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, comparison));
    }

    public async Task<bool> SaveAsync(EditorViewModel editor)
    {
        using var hold = HoldAutoSave();
        if (editor.FilePath is not { } path)
            return await SaveAsAsync(editor);

        if (editor.Buffer.HasChangedOnDisk() && !await _shell.ConfirmAsync(
                "File changed on disk",
                $"Another program has changed {editor.FileName} since you opened it. Saving will replace those changes.",
                "Save anyway"))
            return false;

        return await WriteAsync(editor, path);
    }

    private async Task<bool> SaveAsAsync(EditorViewModel editor)
    {
        using var hold = HoldAutoSave();
        if (await _shell.PickFileToSaveAsync(editor.FilePath ?? editor.FileName + ".txt") is not { } path)
            return false;
        path = Path.GetFullPath(path);
        if (FindOpen(path) is { } other && other != editor)
        {
            await _shell.ShowErrorAsync("The file is already open", $"Close {other.FileName} before saving over it.");
            return false;
        }

        if (!await WriteAsync(editor, path))
            return false;
        AddRecentFile(path);
        return true;
    }

    private async Task<bool> WriteAsync(EditorViewModel editor, string path)
    {
        if (editor == ActiveEditor)
            Search.Clear(); // a running search still reads the file that is about to be replaced
        var saved = await RunBusyAsync($"Saving {Path.GetFileName(path)}", "The file could not be saved", editor,
            (progress, token) => editor.Buffer.SaveAsync(path, progress, token));
        if (saved)
            Message = $"Saved {editor.FileName}";
        return saved;
    }

    private async Task SaveAllAsync()
    {
        foreach (var document in Documents.Where(d => d.IsDirty).ToList())
        {
            if (!await SaveAsync(document))
                return;
        }
        Message = "All files saved";
    }

    /// <summary>Keeps auto-save from writing while the user is being asked what to do with a document.</summary>
    private AutoSaveHold HoldAutoSave()
    {
        _autoSaveHolds++;
        return new AutoSaveHold(this);
    }

    private readonly struct AutoSaveHold(MainViewModel main) : IDisposable
    {
        public void Dispose() => main._autoSaveHolds--;
    }

    /// <summary>Saves changed files that already have a path. Called by the auto-save timer.</summary>
    public async Task AutoSaveAsync()
    {
        if (IsBusy || _autoSaveHolds > 0)
            return;
        foreach (var document in Documents.Where(d => d.IsDirty && d.FilePath is not null).ToList())
        {
            if (document.Buffer.HasChangedOnDisk())
                Message = $"{document.FileName} was not auto-saved, because another program changed it";
            else if (!await WriteAsync(document, document.FilePath!))
                return;
        }
    }

    /// <summary>Closes a document, asking about unsaved changes. Returns false if it stays open.</summary>
    private Task<bool> CloseAsync(EditorViewModel editor) => CloseAsync([editor]);

    /// <summary>
    /// Asks about all of them before saving or closing any, so that cancelling the last question leaves
    /// everything as it was.
    /// </summary>
    private async Task<bool> CloseAsync(IReadOnlyList<EditorViewModel> editors)
    {
        using var hold = HoldAutoSave();
        var toSave = new List<EditorViewModel>();
        foreach (var editor in editors.Where(e => e.IsDirty))
        {
            ActiveEditor = editor;
            var choice = await _shell.AskToSaveAsync(editor.FileName);
            if (choice == UnsavedChoice.Cancel)
                return false;
            if (choice == UnsavedChoice.Save)
                toSave.Add(editor);
        }

        foreach (var editor in toSave)
        {
            if (!await SaveAsync(editor))
                return false;
        }

        foreach (var editor in editors)
            Remove(editor);
        return true;
    }

    private void Remove(EditorViewModel editor)
    {
        var index = Documents.IndexOf(editor);
        if (index < 0)
            return;
        if (ActiveEditor == editor)
            ActiveEditor = Documents.Count == 1 ? null : Documents[index == 0 ? 1 : index - 1];
        Documents.Remove(editor);
        _plugins.NotifyDocumentClosed();
        _plugins.ActiveBuffer = ActiveEditor?.Buffer;
        editor.Dispose();
    }

    /// <summary>Asks about every unsaved document. Returns false if the user wants to stay.</summary>
    public async Task<bool> CloseAllAsync() => !IsBusy && await CloseAsync([.. Documents]);

    private void AddRecentFile(string path)
    {
        RecentFiles.Remove(path);
        RecentFiles.Insert(0, path);
        while (RecentFiles.Count > MaxRecentFiles)
            RecentFiles.RemoveAt(MaxRecentFiles);
        ApplySettings(Settings with { RecentFiles = [.. RecentFiles] });
    }

    private void ApplySettings(AppSettings settings)
    {
        Settings = (settings with { RecentFiles = [.. RecentFiles] }).Normalized();
        if (_store.Save(Settings) is { } error)
            Message = error;
    }

    // Editing

    private async Task CopyAsync(bool cut)
    {
        if (ActiveEditor is not { } editor || editor.GetSelectedText() is not { } text)
            return;
        var snapshot = editor.Snapshot;
        var (offset, length) = editor.SelectedRange();
        await _shell.SetClipboardTextAsync(text);
        if (!cut)
            return;

        // The user can keep working while the clipboard is slow, so remove exactly what was copied.
        if (editor.Snapshot == snapshot)
            editor.Replace(offset, length, "");
        else
            editor.Message = "The text changed while it was being copied, so nothing was cut";
    }

    private async Task PasteAsync()
    {
        var editor = ActiveEditor;
        if (await _shell.GetClipboardTextAsync() is { Length: > 0 } text)
            editor?.Insert(text);
    }

    private void ShowSearch()
    {
        IsSearchVisible = true;
        if (ActiveEditor is { HasSelection: true } editor && editor.SelectionStart.Line == editor.SelectionEnd.Line
            && editor.GetSelectedText() is { Length: > 0 and <= 200 } selected && !Search.UseRegex)
            Search.SearchText = selected;
        SearchFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task GoToLineAsync()
    {
        var editor = ActiveEditor!;
        if (await _shell.AskForLineAsync(new GoToLineViewModel(editor.Caret.Line + 1, editor.Snapshot.LineCount)) is { } line)
            editor.MoveTo(new TextPosition(line - 1, 0));
    }
}
