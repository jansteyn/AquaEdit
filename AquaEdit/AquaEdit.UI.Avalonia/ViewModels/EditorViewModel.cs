using System.Globalization;
using AquaEdit.Core;
using ReactiveUI;

namespace AquaEdit.UI.Avalonia.ViewModels;

/// <summary>
/// One open document: its text, caret, selection and scroll position. All editing goes through here;
/// the text view only draws it and forwards input.
/// </summary>
public sealed class EditorViewModel : ViewModelBase, IDisposable
{
    private const int MaxClipboardBytes = 64 * 1024 * 1024;
    private const string TooLongMessage = "This line is too long to edit past this point";

    private readonly string _untitledName;
    private int _desiredColumn;
    private bool _isAllSelected;
    private bool _isDirty;
    private bool _isReadOnly;
    private string _message = "Ready";

    public EditorViewModel(TextBuffer buffer, string untitledName = "Untitled")
    {
        Buffer = buffer;
        _untitledName = untitledName;
        buffer.Changed += OnBufferChanged;
    }

    public TextBuffer Buffer { get; }
    public TextSnapshot Snapshot => Buffer.Snapshot;
    public string? FilePath => Buffer.FilePath;
    public string FileName => FilePath is null ? _untitledName : Path.GetFileName(FilePath);
    public string EncodingName => Buffer.Encoding.Name;
    public string LineEnding => Buffer.NewLine == "\n" ? "LF" : "CRLF";
    public string SizeText => $"{Snapshot.LineCount:N0} lines, {FormatSize(Snapshot.Length)}";
    public string PositionText => $"Ln {Caret.Line + 1:N0}, Col {Caret.Column + 1:N0}";

    public TextPosition Caret { get; private set; }

    /// <summary>The other end of the selection; equal to <see cref="Caret"/> when nothing is selected.</summary>
    public TextPosition Anchor { get; private set; }

    public bool HasSelection => Caret != Anchor;
    public TextPosition SelectionStart => Caret < Anchor ? Caret : Anchor;
    public TextPosition SelectionEnd => Caret < Anchor ? Anchor : Caret;

    /// <summary>First visible line and horizontal scroll, kept per document so tabs remember them.</summary>
    public long TopLine { get; set; }
    public double HorizontalOffset { get; set; }

    /// <summary>Matches to highlight. Only valid for <see cref="HighlightedSnapshot"/>.</summary>
    public IReadOnlyList<SearchMatch> Highlights { get; private set; } = [];
    public TextSnapshot? HighlightedSnapshot { get; private set; }

    public bool IsDirty
    {
        get => _isDirty;
        private set => this.RaiseAndSetIfChanged(ref _isDirty, value);
    }

    /// <summary>Set while the document is being saved or replaced in the background.</summary>
    public bool IsReadOnly
    {
        get => _isReadOnly;
        set => this.RaiseAndSetIfChanged(ref _isReadOnly, value);
    }

    public string Message
    {
        get => _message;
        set => this.RaiseAndSetIfChanged(ref _message, value);
    }

    /// <summary>The view should redraw.</summary>
    public event EventHandler? Invalidated;

    /// <summary>The caret moved and should be scrolled into view.</summary>
    public event EventHandler? CaretMoved;

    private void OnBufferChanged(object? sender, EventArgs e)
    {
        IsDirty = Buffer.IsDirty;
        _isAllSelected = false;
        try
        {
            Caret = Clamp(Caret);
            Anchor = Clamp(Anchor);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is locked, most likely just after a save that left the text as it was.
            if (SelectionEnd.Line >= Snapshot.LineCount)
                Caret = Anchor = new TextPosition(Snapshot.LineCount - 1, 0);
        }
        this.RaisePropertyChanged(nameof(FilePath));
        this.RaisePropertyChanged(nameof(FileName));
        this.RaisePropertyChanged(nameof(SizeText));
        this.RaisePropertyChanged(nameof(PositionText));
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void SetHighlights(TextSnapshot? snapshot, IReadOnlyList<SearchMatch> matches)
    {
        HighlightedSnapshot = snapshot;
        Highlights = matches;
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    // Caret and selection

    private TextPosition Clamp(TextPosition position)
    {
        var line = Math.Clamp(position.Line, 0, Snapshot.LineCount - 1);
        return new TextPosition(line, Math.Clamp(position.Column, 0, LineLength(line)));
    }

    private string Line(long line) => Snapshot.GetLine(line).Text;
    private int LineLength(long line) => Line(line).Length;

    public void MoveTo(TextPosition position, bool select = false) => MoveTo(position, select, keepColumn: false);

    private void MoveTo(TextPosition position, bool select, bool keepColumn)
    {
        _isAllSelected = false;
        Caret = Clamp(position);
        if (!select)
            Anchor = Caret;
        if (!keepColumn)
            _desiredColumn = Caret.Column;
        this.RaisePropertyChanged(nameof(PositionText));
        Invalidated?.Invoke(this, EventArgs.Empty);
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void Select(TextPosition anchor, TextPosition caret)
    {
        Anchor = Clamp(anchor);
        MoveTo(caret, select: true);
    }

    public void SelectRange(long offset, long length) =>
        Select(Snapshot.GetPosition(offset), Snapshot.GetPosition(offset + length));

    public void SelectAll()
    {
        // The caret jumps to the end, but the view should stay where it is.
        // The flag covers a last line too long to show, whose real end has no position.
        _isAllSelected = true;
        Anchor = default;
        Caret = Clamp(new TextPosition(Snapshot.LineCount - 1, int.MaxValue));
        this.RaisePropertyChanged(nameof(PositionText));
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void SelectWordAt(TextPosition position)
    {
        position = Clamp(position);
        var text = Line(position.Line);
        if (text.Length == 0)
        {
            MoveTo(position);
            return;
        }

        var kind = KindOf(text[Math.Min(position.Column, text.Length - 1)]);
        var start = Math.Min(position.Column, text.Length - 1);
        var end = start;
        while (start > 0 && KindOf(text[start - 1]) == kind)
            start--;
        while (end < text.Length && KindOf(text[end]) == kind)
            end++;
        Select(position with { Column = start }, position with { Column = end });
    }

    public void SelectLine(long line) => Select(
        new TextPosition(line, 0),
        line < Snapshot.LineCount - 1 ? new TextPosition(line + 1, 0) : new TextPosition(line, int.MaxValue));

    public void MoveLeft(bool select, bool byWord)
    {
        if (HasSelection && !select)
            MoveTo(SelectionStart);
        else
            MoveTo(Before(Caret, byWord), select);
    }

    public void MoveRight(bool select, bool byWord)
    {
        if (HasSelection && !select)
            MoveTo(SelectionEnd);
        else
            MoveTo(After(Caret, byWord), select);
    }

    public void MoveVertically(long lines, bool select)
    {
        var line = Math.Clamp(Caret.Line + lines, 0, Snapshot.LineCount - 1);
        MoveTo(SnapToCharacter(new TextPosition(line, _desiredColumn)), select, keepColumn: true);
    }

    public void MoveToLineStart(bool select)
    {
        var text = Line(Caret.Line);
        var indent = text.Length - text.AsSpan().TrimStart().Length;
        MoveTo(Caret with { Column = Caret.Column == indent ? 0 : indent }, select);
    }

    public void MoveToLineEnd(bool select) => MoveTo(Caret with { Column = int.MaxValue }, select);
    public void MoveToStart(bool select) => MoveTo(default, select);
    public void MoveToEnd(bool select) => MoveTo(new TextPosition(Snapshot.LineCount - 1, int.MaxValue), select);

    private TextPosition SnapToCharacter(TextPosition position)
    {
        position = Clamp(position);
        var text = Line(position.Line);
        return position.Column < text.Length && position.Column > 0 && char.IsLowSurrogate(text[position.Column])
            ? position with { Column = position.Column - 1 }
            : position;
    }

    private TextPosition Before(TextPosition position, bool byWord)
    {
        if (position.Column == 0)
            return position.Line == 0 ? position : new TextPosition(position.Line - 1, LineLength(position.Line - 1));

        var text = Line(position.Line);
        var column = position.Column;
        if (byWord)
        {
            while (column > 0 && KindOf(text[column - 1]) == CharKind.Space)
                column--;
            if (column > 0)
            {
                var kind = KindOf(text[column - 1]);
                while (column > 0 && KindOf(text[column - 1]) == kind)
                    column--;
            }
            return position with { Column = column };
        }

        // Step over a whole visible character, such as an emoji or a letter with accents.
        var from = Math.Max(0, column - 64);
        if (from > 0 && char.IsLowSurrogate(text[from]))
            from--;
        while (true)
        {
            var next = from + StringInfo.GetNextTextElementLength(text.AsSpan(from));
            if (next >= column)
                return position with { Column = from };
            from = next;
        }
    }

    private TextPosition After(TextPosition position, bool byWord)
    {
        var text = Line(position.Line);
        var column = position.Column;
        if (column >= text.Length)
            return position.Line == Snapshot.LineCount - 1 ? position : new TextPosition(position.Line + 1, 0);

        if (byWord)
        {
            var kind = KindOf(text[column]);
            while (column < text.Length && KindOf(text[column]) == kind)
                column++;
            while (column < text.Length && KindOf(text[column]) == CharKind.Space)
                column++;
            return position with { Column = column };
        }

        return position with { Column = column + StringInfo.GetNextTextElementLength(text.AsSpan(column)) };
    }

    private enum CharKind { Space, Word, Symbol }

    private static CharKind KindOf(char c) =>
        char.IsWhiteSpace(c) ? CharKind.Space
        : char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark ? CharKind.Word
        : CharKind.Symbol;

    // Editing

    public (long Offset, long Length) SelectedRange()
    {
        if (_isAllSelected)
            return (0, Snapshot.Length);
        var start = Snapshot.GetOffset(SelectionStart);
        return (start, HasSelection ? Snapshot.GetOffset(SelectionEnd) - start : 0);
    }

    /// <summary>Replaces the selection, or inserts at the caret.</summary>
    public void Insert(string text, bool isTyping = false)
    {
        if (!HasSelection && Snapshot.GetLine(Caret.Line) is { IsTruncated: true } line && Caret.Column == line.Text.Length)
        {
            Message = TooLongMessage; // the text would go into the hidden part, out of sight
            return;
        }

        var (offset, length) = SelectedRange();
        Replace(offset, length, text, isTyping && length == 0);
    }

    public void InsertTab(int tabSize, bool useSpaces) =>
        Insert(useSpaces ? new string(' ', tabSize - Caret.Column % tabSize) : "\t", isTyping: true);

    public void Replace(long offset, long length, string text, bool isTyping = false)
    {
        if (IsReadOnly)
            return;
        try
        {
            var end = Buffer.Replace(offset, length, text, isTyping); // changes Snapshot
            MoveTo(Snapshot.GetPosition(end));
        }
        catch (NotSupportedException ex)
        {
            Message = ex.Message;
        }
    }

    public void Backspace(bool byWord)
    {
        if (HasSelection)
            Insert("");
        else if (Caret.Column == 0 && Caret.Line > 0)
            DeleteLineEnding(Caret.Line - 1);
        else
            DeleteBetween(Before(Caret, byWord), Caret);
    }

    public void Delete(bool byWord)
    {
        if (HasSelection)
        {
            Insert("");
            return;
        }

        var line = Snapshot.GetLine(Caret.Line);
        if (Caret.Column < line.Text.Length)
            DeleteBetween(Caret, After(Caret, byWord));
        else if (line.IsTruncated)
            Message = TooLongMessage;
        else if (Caret.Line < Snapshot.LineCount - 1)
            DeleteLineEnding(Caret.Line);
    }

    // Uses offsets, because the end of a very long line has no visible position.
    private void DeleteLineEnding(long line)
    {
        var end = Snapshot.GetLineEnd(line);
        Replace(end, Snapshot.GetLineStart(line + 1) - end, "");
    }

    private void DeleteBetween(TextPosition start, TextPosition end)
    {
        var offset = Snapshot.GetOffset(start);
        Replace(offset, Snapshot.GetOffset(end) - offset, "");
    }

    public void Undo() => GoToEdit(IsReadOnly ? null : Buffer.Undo());
    public void Redo() => GoToEdit(IsReadOnly ? null : Buffer.Redo());

    private void GoToEdit(long? offset)
    {
        if (offset is { } at)
            MoveTo(Snapshot.GetPosition(at));
    }

    /// <summary>The selected text, or null if there is none or it is too big for the clipboard.</summary>
    public string? GetSelectedText()
    {
        if (!HasSelection)
            return null;
        var (offset, length) = SelectedRange();
        if (length <= MaxClipboardBytes)
            return Snapshot.GetText(offset, length);
        Message = $"The selection is too large to copy ({FormatSize(length)}; the limit is {FormatSize(MaxClipboardBytes)})";
        return null;
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        for (; size >= 1024 && unit < units.Length - 1; unit++)
            size /= 1024;
        return $"{size:0.##} {units[unit]}";
    }

    public void Dispose()
    {
        Buffer.Changed -= OnBufferChanged;
        Buffer.Dispose();
    }
}
