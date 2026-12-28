using AquaEdit.Core;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AquaEdit.UI.Avalonia.ViewModels;

/// <summary>Find and replace for whichever document is active.</summary>
public sealed class SearchViewModel : ViewModelBase
{
    /// <summary>How many matches are looked up at a time. Replace All is not limited.</summary>
    internal int MaxResults { get; set; } = 100_000;

    private const string TooFarMessage = "This match is too far into a long line to replace on its own; use Replace All";

    private static readonly TimeSpan TypingDelay = TimeSpan.FromMilliseconds(400);

    public MainViewModel Main { get; }
    private CancellationTokenSource? _running;
    private List<SearchMatch> _matches = [];

    // The part of the document that _matches covers completely. The rest is searched when it is needed.
    private long _from;
    private long _to;

    // The match last shown and the selection that made. In a line too long to show, the selection alone
    // cannot tell which match it was.
    private (int Index, TextPosition Anchor, TextPosition Caret)? _current;
    private (TextSnapshot Snapshot, SearchQuery Query)? _resultsFor;

    private string _searchText = "";
    private string _replaceText = "";
    private bool _caseSensitive;
    private bool _useRegex;
    private bool _isSearching;
    private string _status = "";

    public SearchViewModel(MainViewModel main)
    {
        Main = main;
        var canSearch = this.WhenAnyValue(x => x.SearchText, x => x.Main.ActiveEditor, x => x.Main.IsBusy,
            (text, editor, busy) => text.Length > 0 && editor is not null && !busy);

        FindNextCommand = ReactiveCommand.CreateFromTask(() => MoveAsync(forward: true), canSearch);
        FindPreviousCommand = ReactiveCommand.CreateFromTask(() => MoveAsync(forward: false), canSearch);
        ReplaceCommand = ReactiveCommand.CreateFromTask(ReplaceAsync, canSearch);
        ReplaceAllCommand = ReactiveCommand.CreateFromTask(ReplaceAllAsync, canSearch);
        CancelSearchCommand = ReactiveCommand.Create(Cancel);
    }

    public string SearchText
    {
        get => _searchText;
        set { this.RaiseAndSetIfChanged(ref _searchText, value ?? ""); SearchSoon(); }
    }

    public string ReplaceText
    {
        get => _replaceText;
        set => this.RaiseAndSetIfChanged(ref _replaceText, value ?? "");
    }

    public bool CaseSensitive
    {
        get => _caseSensitive;
        set { this.RaiseAndSetIfChanged(ref _caseSensitive, value); SearchSoon(); }
    }

    public bool UseRegex
    {
        get => _useRegex;
        set { this.RaiseAndSetIfChanged(ref _useRegex, value); SearchSoon(); }
    }

    public bool IsSearching
    {
        get => _isSearching;
        private set => this.RaiseAndSetIfChanged(ref _isSearching, value);
    }

    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> FindNextCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> FindPreviousCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReplaceCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReplaceAllCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CancelSearchCommand { get; }

    private SearchQuery Query => new(SearchText, CaseSensitive, UseRegex);

    /// <summary>Stops any search and removes the highlights, for example when the panel closes.</summary>
    public void Clear()
    {
        Cancel();
        _matches = [];
        _from = _to = 0;
        _current = null;
        _resultsFor = null;
        Status = "";
        foreach (var document in Main.Documents)
            document.SetHighlights(null, []);
    }

    public void Cancel()
    {
        _running?.Cancel();
        _running = null;
        IsSearching = false;
    }

    private async void SearchSoon()
    {
        Clear();
        if (SearchText.Length == 0 || Main.ActiveEditor is not { } editor)
            return;

        var pending = _running = new CancellationTokenSource();
        try
        {
            await Task.Delay(TypingDelay, pending.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (await SearchAsync(editor) && await NextAsync(editor, editor.Snapshot.GetOffset(editor.SelectionStart)) is { } index)
            GoTo(editor, index);
    }

    /// <summary>Makes the results match the current text and query. Returns false if there is nothing to show.</summary>
    private async Task<bool> SearchAsync(EditorViewModel editor)
    {
        var snapshot = editor.Snapshot;
        var query = Query;
        if (_resultsFor is { } known && known.Snapshot == snapshot && known.Query == query)
            return _matches.Count > 0 || _from > 0 || _to < snapshot.Length;

        Clear();
        if (await FindAsync(editor, query, from: 0) is not { } results)
            return false;

        _resultsFor = (snapshot, query);
        AddLater(editor, results);
        if (_matches.Count == 0)
            Status = "No matches";
        return _matches.Count > 0;
    }

    /// <summary>
    /// Index of the first match at or after an offset, wrapping to the start of the document. Searches
    /// further if needed. Returns null if there is none or the search did not finish.
    /// </summary>
    private async Task<int?> NextAsync(EditorViewModel editor, long offset)
    {
        for (var hasWrapped = false; ;)
        {
            if (offset < _from || offset > _to)
                StartAt(offset);
            var index = CountBefore(offset);
            if (index < _matches.Count)
                return index;

            if (_to < editor.Snapshot.Length)
            {
                if (await FindAsync(editor, Query, _to) is not { } results)
                    return SearchAgainNextTime();
                AddLater(editor, results);
            }
            else if (!hasWrapped)
            {
                hasWrapped = true;
                offset = 0;
            }
            else
            {
                Status = "No more matches";
                return null;
            }
        }
    }

    /// <summary>Index of the last match before an offset, wrapping to the end. See <see cref="NextAsync"/>.</summary>
    private async Task<int?> PreviousAsync(EditorViewModel editor, long offset)
    {
        for (var hasWrapped = false; ;)
        {
            if (offset < _from || offset > _to)
                StartAt(offset);
            var index = CountBefore(offset) - 1;
            if (index >= 0)
                return index;

            if (_from > 0)
            {
                if (await FindAsync(editor, Query, _from, backward: true) is not { } results)
                    return SearchAgainNextTime();
                // The offset may have been inside a match, so these can reach into the known part.
                var limit = _matches.Count > 0 ? _matches[0].Offset : long.MaxValue;
                _matches.InsertRange(0, results.Matches.Where(m => m.Offset + m.Length <= limit));
                _from = results.IsCapped ? results.Matches[0].Offset : 0;
                if (_matches.Count > 0)
                    _to = Math.Max(_to, _matches[^1].Offset + _matches[^1].Length);
                editor.SetHighlights(editor.Snapshot, _matches);
            }
            else if (!hasWrapped)
            {
                hasWrapped = true;
                offset = editor.Snapshot.Length;
            }
            else
            {
                Status = "No more matches";
                return null;
            }
        }
    }

    private void StartAt(long offset)
    {
        _matches.Clear();
        _from = _to = offset;
    }

    private void AddLater(EditorViewModel editor, SearchResults results)
    {
        _matches.AddRange(results.Matches);
        _to = results.IsCapped ? _matches[^1].Offset + _matches[^1].Length : editor.Snapshot.Length;
        editor.SetHighlights(editor.Snapshot, _matches);
    }

    private int? SearchAgainNextTime()
    {
        _resultsFor = null;
        return null;
    }

    /// <summary>Runs one search and shows its progress. Returns null if it was cancelled, failed or is out of date.</summary>
    private async Task<SearchResults?> FindAsync(EditorViewModel editor, SearchQuery query, long from, bool backward = false)
    {
        Cancel();
        var snapshot = editor.Snapshot;
        var running = _running = new CancellationTokenSource();
        IsSearching = true;
        Status = "Searching…";
        try
        {
            // Reports are queued, so the last ones can arrive after the search has finished.
            var progress = new PercentProgress(p => { if (_running == running && IsSearching) Status = $"Searching… {p}%"; });
            var results = backward
                ? await SearchEngine.FindLastAsync(snapshot, query, MaxResults, from, progress, running.Token)
                : await SearchEngine.FindAllAsync(snapshot, query, MaxResults, progress, running.Token, from);
            return _running == running && editor.Snapshot == snapshot ? results : null;
        }
        catch (OperationCanceledException)
        {
            if (_running is null || _running == running)
                Status = "Search cancelled";
            return null;
        }
        catch (Exception ex)
        {
            if (_running == running)
                Status = ex.Message; // most often an incomplete regular expression
            return null;
        }
        finally
        {
            if (_running == running)
                IsSearching = false;
        }
    }

    /// <summary>How many of the known matches start before the offset.</summary>
    private int CountBefore(long offset)
    {
        int low = 0, high = _matches.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_matches[middle].Offset < offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private void GoTo(EditorViewModel editor, int index)
    {
        editor.SelectRange(_matches[index].Offset, _matches[index].Length);
        _current = (index, editor.Anchor, editor.Caret);
        Status = _from > 0
            ? $"Match on line {editor.Snapshot.GetPosition(_matches[index].Offset).Line + 1:N0}" // its number is not known
            : $"{index + 1:N0} of {(_to < editor.Snapshot.Length ? "the first " : "")}{_matches.Count:N0}";
    }

    private int? CurrentIndex(EditorViewModel editor) =>
        _current is { } current && current.Anchor == editor.Anchor && current.Caret == editor.Caret ? current.Index : null;

    private async Task MoveAsync(bool forward)
    {
        if (Main.ActiveEditor is not { } editor || !await SearchAsync(editor))
            return;

        var current = CurrentIndex(editor) is { } known ? _matches[known] : (SearchMatch?)null;
        var index = forward
            ? await NextAsync(editor, current is { } from ? from.Offset + from.Length : editor.Snapshot.GetOffset(editor.SelectionEnd))
            : await PreviousAsync(editor, current?.Offset ?? editor.Snapshot.GetOffset(editor.SelectionStart));
        if (index is { } found)
            GoTo(editor, found);
    }

    /// <summary>Replaces the selected match and moves on, or just finds the next one if none is selected.</summary>
    private async Task ReplaceAsync()
    {
        if (Main.ActiveEditor is not { } editor || !await SearchAsync(editor))
            return;

        var (start, length) = editor.SelectedRange();
        var current = CurrentIndex(editor);
        if ((current ?? await NextAsync(editor, start)) is not { } index)
            return;
        var match = _matches[index];
        if (match.Offset != start || match.Length != length)
        {
            GoTo(editor, index);
            if (current is not null)
                Status = TooFarMessage;
            return;
        }

        var query = Query;
        var before = editor.Snapshot;
        if (SearchEngine.GetReplacement(before, query, match, ReplaceText) is not { } text)
        {
            Status = TooFarMessage;
            return;
        }

        editor.Replace(start, length, text);
        if (editor.Snapshot == before)
            return; // refused; the editor shows why

        // Shift the remaining results instead of searching a huge file again.
        var change = editor.Snapshot.Length - before.Length;
        _matches.RemoveAt(index);
        for (var i = index; i < _matches.Count; i++)
            _matches[i] = _matches[i] with { Offset = _matches[i].Offset + change };
        _to += change;
        _resultsFor = (editor.Snapshot, query);
        editor.SetHighlights(editor.Snapshot, _matches);

        if (await NextAsync(editor, start + length + change) is { } next)
            GoTo(editor, next);
    }

    private async Task ReplaceAllAsync()
    {
        if (Main.ActiveEditor is not { } editor)
            return;

        Clear();
        long count = 0;
        var done = await Main.RunBusyAsync("Replacing…", "Replace failed", editor, async (progress, token) =>
            count = await editor.Buffer.ReplaceAllAsync(Query, ReplaceText, progress, token));
        Status = done ? $"Replaced {count:N0} {(count == 1 ? "match" : "matches")}" : "Nothing was replaced";
    }
}

/// <summary>Forwards progress to the UI thread, but only when the whole percentage changes.</summary>
public sealed class PercentProgress(Action<int> report) : IProgress<double>
{
    private readonly IProgress<int> _target = new Progress<int>(report);
    private int _last = -1;

    public void Report(double value)
    {
        if ((int)value == _last)
            return;
        _last = (int)value;
        _target.Report(_last);
    }
}
