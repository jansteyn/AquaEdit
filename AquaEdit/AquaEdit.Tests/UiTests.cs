using AquaEdit.Core;
using AquaEdit.UI.Avalonia.Controls;
using AquaEdit.UI.Avalonia.Services;
using AquaEdit.UI.Avalonia.ViewModels;
using AquaEdit.UI.Avalonia.Views;
using AquaEdit.UI.Avalonia.Views.Dialogs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AquaEdit.Tests;

public sealed class UiTests : IDisposable
{
    private static readonly RawInputModifiers Command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
    private static readonly RawInputModifiers Word = OperatingSystem.IsMacOS() ? RawInputModifiers.Alt : RawInputModifiers.Control;

    private readonly string _folder = Directory.CreateTempSubdirectory("aquaedit-ui-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<(MainWindow Window, EditorViewModel Editor)> OpenAsync(string content)
    {
        var path = Path.Combine(_folder, "file.txt");
        File.WriteAllText(path, content);
        var window = new MainWindow(new SettingsStore(Path.Combine(_folder, "settings.json")));
        window.Show();
        await window.Main.OpenFileAsync(path);
        Draw(window);
        return (window, window.Main.ActiveEditor!);
    }

    private static void Draw(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Dispatcher.UIThread.RunJobs();
        if (Environment.GetEnvironmentVariable("AQUAEDIT_SCREENSHOTS") is { Length: > 0 } folder)
            frame?.Save(Path.Combine(folder, $"{TestContext.Current.TestMethod?.MethodName}-{window.GetType().Name}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static string Text(EditorViewModel editor) => editor.Snapshot.GetText(0, editor.Snapshot.Length);

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition());
    }

    private static async Task CloseAsync(MainWindow window)
    {
        while (window.Main.ActiveEditor is { IsDirty: true } editor)
            editor.Undo();
        window.Close();
        await WaitFor(() => !window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Typing_editing_and_saving_with_the_keyboard()
    {
        var (window, editor) = await OpenAsync("one\r\ntwo\r\n");
        Assert.True(window.GetVisualDescendants().OfType<TextView>().Single().IsFocused);

        window.KeyTextInput("a");
        window.KeyTextInput("b");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("ab\r\none\r\ntwo\r\n", Text(editor));
        Assert.Equal(new TextPosition(1, 0), editor.Caret);
        Assert.StartsWith("*", window.Title);

        window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.Shift);
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Assert.Equal("ab\r\ntwo\r\n", Text(editor));

        await window.Main.SaveAsync(editor);
        Assert.Equal("ab\r\ntwo\r\n", File.ReadAllText(editor.FilePath!));
        Assert.False(editor.IsDirty);
        Assert.Equal("file.txt - AquaEdit", window.Title);

        window.KeyPressQwerty(PhysicalKey.Z, Command);
        Assert.True(editor.IsDirty);
        await window.Main.SaveAsync(editor);
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Copy_cut_and_paste_use_the_clipboard()
    {
        var (window, editor) = await OpenAsync("hello world");
        window.KeyPressQwerty(PhysicalKey.ArrowRight, Word | RawInputModifiers.Shift);
        window.KeyPressQwerty(PhysicalKey.X, Command);
        await WaitFor(() => Text(editor) == "world");
        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.V, Command);
        await WaitFor(() => Text(editor) == "worldhello ");
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Scrolling_and_jumping_in_a_long_file()
    {
        var (window, editor) = await OpenAsync(string.Concat(Enumerable.Range(1, 300_000).Select(i => $"line {i}\twith a tab, é and 漢字 😀\n")));
        var view = window.GetVisualDescendants().OfType<TextView>().Single();

        editor.MoveTo(new TextPosition(249_999, 3));
        Draw(window);
        Assert.InRange(editor.Caret.Line, editor.TopLine, editor.TopLine + view.VisibleLineCount - 1);

        window.KeyPressQwerty(OperatingSystem.IsMacOS() ? PhysicalKey.ArrowDown : PhysicalKey.End, Command);
        Assert.Equal(300_000, editor.Caret.Line);
        Assert.Equal(view.MaxTopLine, editor.TopLine);
        window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
        Assert.True(editor.TopLine < view.MaxTopLine);
        window.KeyPressQwerty(OperatingSystem.IsMacOS() ? PhysicalKey.ArrowUp : PhysicalKey.Home, Command);
        Assert.Equal(0, editor.TopLine);

        var bar = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().First(b => b.Name == "VerticalBar");
        bar.Value = 1000;
        Assert.Equal(1000, editor.TopLine);
        Draw(window);
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Clicking_puts_the_caret_under_the_mouse()
    {
        var (window, editor) = await OpenAsync("\tabc\n漢字x\n");
        var view = window.GetVisualDescendants().OfType<TextView>().Single();
        foreach (var target in new[] { new TextPosition(0, 1), new TextPosition(0, 3), new TextPosition(1, 2), new TextPosition(1, 3) })
        {
            editor.MoveTo(target);
            var caret = view.CaretRectangle();
            editor.MoveTo(default);
            var point = view.TranslatePoint(caret.Center, window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(target, editor.Caret);
        }
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Search_and_replace_change_the_document()
    {
        var (window, editor) = await OpenAsync("foo bar\nFoo baz\nfoo\n");
        var main = window.Main;
        window.KeyPressQwerty(PhysicalKey.F, Command);
        await WaitFor(() => main.IsSearchVisible && window.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "SearchBox" && t.IsFocused));
        window.KeyTextInput("foo");
        await WaitFor(() => main.Search.Status == "1 of 3");
        Assert.Equal("foo", editor.GetSelectedText());
        Draw(window);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitFor(() => main.Search.Status == "2 of 3");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
        await WaitFor(() => main.Search.Status == "1 of 3");

        main.Search.ReplaceText = "quux";
        ((System.Windows.Input.ICommand)main.Search.ReplaceCommand).Execute(null);
        await WaitFor(() => Text(editor) == "quux bar\nFoo baz\nfoo\n");
        Assert.Equal("Foo", editor.GetSelectedText());
        ((System.Windows.Input.ICommand)main.Search.ReplaceAllCommand).Execute(null);
        await WaitFor(() => main.Search.Status == "Replaced 2 matches");
        Assert.Equal("quux bar\nquux baz\nquux\n", Text(editor));

        main.Search.UseRegex = true;
        main.Search.SearchText = "(";
        await WaitFor(() => main.Search.Status.Contains("Invalid pattern"));
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitFor(() => !main.IsSearchVisible);
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Matches_past_the_visible_part_of_a_long_line_can_be_visited()
    {
        var content = new string('.', 400_000) + "foo" + new string('.', 100_000) + "foo" + new string('.', 100_000);
        var (window, editor) = await OpenAsync(content);
        var search = window.Main.Search;
        search.SearchText = "foo";
        await WaitFor(() => search.Status == "1 of 2");
        ((System.Windows.Input.ICommand)search.FindNextCommand).Execute(null);
        await WaitFor(() => search.Status == "2 of 2");
        ((System.Windows.Input.ICommand)search.FindPreviousCommand).Execute(null);
        await WaitFor(() => search.Status == "1 of 2");
        ((System.Windows.Input.ICommand)search.ReplaceCommand).Execute(null);
        await WaitFor(() => search.Status.StartsWith("This match is too far"));
        Assert.Equal(content, Text(editor));
        await CloseAsync(window);
    }

    [AvaloniaTheory]
    [InlineData("foo", "foofoo", false)]
    [InlineData("^foo", "foofoo", true)]
    public async Task Find_next_and_replace_continue_past_the_result_limit(string query, string replacement, bool regex)
    {
        var (window, editor) = await OpenAsync(string.Concat(Enumerable.Repeat("foo\n", 5)));
        var search = window.Main.Search;
        search.MaxResults = 2;
        search.UseRegex = regex;
        search.SearchText = query;
        await WaitFor(() => search.Status == "1 of the first 2");

        var next = (System.Windows.Input.ICommand)search.FindNextCommand;
        next.Execute(null);
        await WaitFor(() => search.Status == "2 of the first 2");
        next.Execute(null);
        await WaitFor(() => search.Status == "3 of the first 4");
        Assert.Equal(new TextPosition(2, 0), editor.SelectionStart);

        // Start again with a fresh list, and replace through all of it.
        search.SearchText = "";
        editor.MoveTo(default);
        search.ReplaceText = replacement;
        search.SearchText = query;
        await WaitFor(() => search.Status == "1 of the first 2");
        for (var i = 1; i <= 5; i++)
        {
            ((System.Windows.Input.ICommand)search.ReplaceCommand).Execute(null);
            var expected = string.Concat(Enumerable.Repeat("foofoo\n", i)) + string.Concat(Enumerable.Repeat("foo\n", 5 - i));
            await WaitFor(() => Text(editor) == expected && !search.IsSearching);
        }
        Assert.Equal("No more matches", search.Status);
        await CloseAsync(window);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cut_removes_only_what_was_copied(bool edit)
    {
        var shell = new SlowClipboardShell();
        var main = new MainViewModel(shell, new SettingsStore(Path.Combine(_folder, "settings.json")));
        var path = Path.Combine(_folder, "file.txt");
        File.WriteAllText(path, "one two three");
        await main.OpenFileAsync(path);
        using var editor = main.ActiveEditor!;

        editor.SelectRange(0, 4);
        ((System.Windows.Input.ICommand)main.CutCommand).Execute(null);
        Assert.Equal("one ", shell.Copied);
        if (edit)
            editor.Replace(0, 0, "x");
        editor.SelectRange(8, 2);
        shell.Finish.SetResult();
        await WaitFor(() => edit ? editor.Message.Contains("nothing was cut") : Text(editor) == "two three");
        Assert.Equal(edit ? "xone two three" : "two three", Text(editor));
    }

    private sealed class SlowClipboardShell : IShell
    {
        public TaskCompletionSource Finish { get; } = new();
        public string? Copied { get; private set; }

        public Task SetClipboardTextAsync(string text)
        {
            Copied = text;
            return Finish.Task;
        }

        public Task<string?> GetClipboardTextAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickFileToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickFileToSaveAsync(string? currentPath) => Task.FromResult<string?>(null);
        public Task ShowErrorAsync(string title, string message) => throw new InvalidOperationException(message);
        public Task<bool> ConfirmAsync(string title, string message, string confirmText) => Task.FromResult(true);
        public Task<UnsavedChoice> AskToSaveAsync(string fileName) => Task.FromResult(UnsavedChoice.Cancel);
        public Task<long?> AskForLineAsync(GoToLineViewModel viewModel) => Task.FromResult<long?>(null);
        public Task ShowSettingsAsync(SettingsViewModel viewModel) => Task.CompletedTask;
        public Task ShowPluginsAsync(PluginManagerViewModel viewModel) => Task.CompletedTask;
        public Task ShowAboutAsync(AboutViewModel viewModel) => Task.CompletedTask;
        public void Close() { }
    }

    [AvaloniaFact]
    public async Task Select_all_includes_the_hidden_end_of_a_long_line()
    {
        var content = "first\n" + new string('x', 600_000) + "end";
        var (window, editor) = await OpenAsync(content);
        window.KeyPressQwerty(PhysicalKey.A, Command);
        Assert.Equal(content, editor.GetSelectedText());
        window.KeyTextInput("z");
        Assert.Equal("z", Text(editor));
        editor.Undo();
        Assert.Equal(content, Text(editor));
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Tabs_switch_and_close_only_their_own_document()
    {
        var (window, first) = await OpenAsync("first");
        var other = Path.Combine(_folder, "other.txt");
        File.WriteAllText(other, "second");
        await window.Main.OpenFileAsync(other);
        Draw(window);
        var second = window.Main.ActiveEditor!;
        Assert.NotSame(first, second);

        window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Tabs").SelectedIndex = 0;
        Assert.Same(first, window.Main.ActiveEditor);
        ((System.Windows.Input.ICommand)window.Main.CloseDocumentCommand).Execute(second);
        await WaitFor(() => window.Main.Documents.Count == 1);
        Assert.Same(first, window.Main.ActiveEditor);
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Closing_with_unsaved_changes_asks_first()
    {
        var (window, editor) = await OpenAsync("text");
        window.KeyTextInput("x");
        window.Close();
        await WaitFor(() => window.OwnedWindows.Count == 1);
        Draw(window.OwnedWindows[0]);
        window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitFor(() => window.OwnedWindows.Count == 0);
        Assert.True(window.IsVisible);
        Assert.Equal("xtext", Text(editor));

        window.Close();
        await WaitFor(() => window.OwnedWindows.Count == 1);
        window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitFor(() => !window.IsVisible);
        Assert.Equal("xtext", File.ReadAllText(Path.Combine(_folder, "file.txt")));
    }

    [AvaloniaFact]
    public async Task A_missing_file_shows_an_error_that_can_be_closed()
    {
        var (window, _) = await OpenAsync("text");
        var opening = window.Main.OpenFileAsync(Path.Combine(_folder, "missing.txt"));
        await WaitFor(() => window.OwnedWindows.Count == 1);
        window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await opening;
        Assert.Single(window.Main.Documents);
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public async Task Every_dialog_opens_and_closes()
    {
        var (window, editor) = await OpenAsync("a\nb\nc");
        foreach (var command in new System.Windows.Input.ICommand[]
                 { window.Main.SettingsCommand, window.Main.PluginManagerCommand, window.Main.AboutCommand, window.Main.GoToLineCommand })
        {
            command.Execute(null);
            await WaitFor(() => window.OwnedWindows.Count == 1);
            var dialog = window.OwnedWindows[0];
            Draw(dialog);
            if (dialog is GoToLineDialog)
            {
                ((GoToLineViewModel)dialog.DataContext!).LineNumber = 3;
                dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            }
            else
            {
                dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            }
            await WaitFor(() => window.OwnedWindows.Count == 0);
        }
        Assert.Equal(2, editor.Caret.Line);
        await CloseAsync(window);
    }

    [AvaloniaFact]
    public void Settings_and_recent_files_are_remembered()
    {
        var store = new SettingsStore(Path.Combine(_folder, "sub", "settings.json"));
        var settings = new AppSettings { FontSize = 20, Theme = "Dark", RecentFiles = ["a.txt"] };
        Assert.Null(store.Save(settings));
        var loaded = store.Load();
        Assert.Equal(["a.txt"], loaded.RecentFiles);
        Assert.Equal(settings, loaded with { RecentFiles = settings.RecentFiles });
    }
}
