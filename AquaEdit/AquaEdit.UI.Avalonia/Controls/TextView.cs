using System.Globalization;
using AquaEdit.Core;
using AquaEdit.UI.Avalonia.Services;
using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;

namespace AquaEdit.UI.Avalonia.Controls;

/// <summary>
/// Draws the visible lines of a document with line numbers, caret and selection, and turns keyboard and
/// mouse input into calls on <see cref="EditorViewModel"/>. Only visible lines are ever read.
/// </summary>
public sealed class TextView : Control
{
    private const double TextPadding = 8;
    private const int WheelLines = 3;

    public static readonly StyledProperty<EditorViewModel?> EditorProperty =
        AvaloniaProperty.Register<TextView, EditorViewModel?>(nameof(Editor));
    public static readonly StyledProperty<AppSettings?> SettingsProperty =
        AvaloniaProperty.Register<TextView, AppSettings?>(nameof(Settings));
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<TextView, IBrush?>(nameof(Background));
    public static readonly StyledProperty<IBrush> ForegroundProperty =
        AvaloniaProperty.Register<TextView, IBrush>(nameof(Foreground), Brushes.Black);
    public static readonly StyledProperty<IBrush> GutterForegroundProperty =
        AvaloniaProperty.Register<TextView, IBrush>(nameof(GutterForeground), Brushes.Gray);
    public static readonly StyledProperty<IBrush> SelectionBrushProperty =
        AvaloniaProperty.Register<TextView, IBrush>(nameof(SelectionBrush), Brushes.LightBlue);
    public static readonly StyledProperty<IBrush> HighlightBrushProperty =
        AvaloniaProperty.Register<TextView, IBrush>(nameof(HighlightBrush), new SolidColorBrush(Colors.Orange, 0.35));

    /// <summary>Highlights drawn on one line of right-to-left text, where each takes a slow lookup.</summary>
    private const int MaxSlowHighlights = 20;

    private readonly Dictionary<long, DisplayLine> _lines = [];
    private readonly DispatcherTimer _caretTimer;
    private readonly ImeClient _ime;
    private readonly Dictionary<long, int[]?> _columnOffsets = [];
    private TextSnapshot? _linesFrom;
    private TextMetrics? _metrics;
    private bool _caretVisible = true;
    private bool _isSelecting;
    private double _widestLine;

    static TextView()
    {
        FocusableProperty.OverrideDefaultValue<TextView>(true);
        ClipToBoundsProperty.OverrideDefaultValue<TextView>(true);
        CursorProperty.OverrideDefaultValue<TextView>(new Cursor(StandardCursorType.Ibeam));
        AffectsRender<TextView>(BackgroundProperty, GutterForegroundProperty, SelectionBrushProperty, HighlightBrushProperty);
    }

    public TextView()
    {
        _ime = new ImeClient(this);
        _caretTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(530), DispatcherPriority.Background, (_, _) =>
        {
            _caretVisible = !_caretVisible;
            InvalidateVisual();
        });
        _caretTimer.Stop();
        TextInputMethodClientRequested += (_, e) => e.Client = _ime;
    }

    public EditorViewModel? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }
    public AppSettings? Settings { get => GetValue(SettingsProperty); set => SetValue(SettingsProperty, value); }
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public IBrush Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush GutterForeground { get => GetValue(GutterForegroundProperty); set => SetValue(GutterForegroundProperty, value); }
    public IBrush SelectionBrush { get => GetValue(SelectionBrushProperty); set => SetValue(SelectionBrushProperty, value); }
    public IBrush HighlightBrush { get => GetValue(HighlightBrushProperty); set => SetValue(HighlightBrushProperty, value); }

    /// <summary>Raised when the scroll position, or how far one can scroll, changes.</summary>
    public event EventHandler? ScrollChanged;

    /// <summary>Raised for clipboard shortcuts, which need the window.</summary>
    public event EventHandler<ClipboardAction>? ClipboardRequested;

    public enum ClipboardAction { Cut, Copy, Paste }

    private AppSettings CurrentSettings => Settings ?? new AppSettings();

    // Scrolling

    public int VisibleLineCount => Math.Max(1, (int)(Bounds.Height / Metrics.LineHeight));
    public double TextAreaWidth => Math.Max(0, Bounds.Width - GutterWidth - TextPadding);
    public long MaxTopLine => Editor is null ? 0 : Math.Max(0, Editor.Snapshot.LineCount - VisibleLineCount);
    public double MaxHorizontalOffset => Math.Max(0, _widestLine + 4 * Metrics.CellWidth - TextAreaWidth);

    public void ScrollTo(long topLine, double horizontalOffset)
    {
        if (Editor is not { } editor)
            return;
        topLine = Math.Clamp(topLine, 0, MaxTopLine);
        horizontalOffset = Math.Clamp(horizontalOffset, 0, MaxHorizontalOffset);
        if (topLine == editor.TopLine && horizontalOffset == editor.HorizontalOffset)
            return;
        editor.TopLine = topLine;
        editor.HorizontalOffset = horizontalOffset;
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ScrollToCaret()
    {
        if (Editor is not { } editor || Bounds.Height <= 0)
            return;

        var top = editor.TopLine;
        var line = editor.Caret.Line;
        if (line < top || line >= top + VisibleLineCount)
        {
            // Nearby lines just scroll into view; distant jumps are centred.
            var isNear = line >= top - 2 && line <= top + VisibleLineCount + 1;
            top = !isNear ? line - VisibleLineCount / 2 : line < top ? line : line - VisibleLineCount + 1;
        }

        var display = GetLine(line);
        _widestLine = Math.Max(_widestLine, display.Width);
        var x = display.XOf(editor.Caret.Column);
        var left = editor.HorizontalOffset;
        var margin = 4 * Metrics.CellWidth;
        if (x < left)
            left = x - margin;
        else if (x > left + TextAreaWidth - margin)
            left = x - TextAreaWidth + margin;
        ScrollTo(top, left);
    }

    // Lines and measurements

    private TextMetrics Metrics
    {
        get
        {
            if (_metrics is not null)
                return _metrics;
            var settings = CurrentSettings;
            var typeface = new Typeface(new FontFamily($"{settings.FontFamily}, Cascadia Mono, Menlo, DejaVu Sans Mono, Liberation Mono, Courier New, monospace"));
            using var sample = new TextLayout(new string('0', 100), typeface, settings.FontSize, Foreground);
            return _metrics = new TextMetrics(typeface, settings.FontSize, sample.WidthIncludingTrailingWhitespace / 100,
                Math.Ceiling(sample.Height * 1.1), sample.Baseline, settings.TabSize, settings.ShowWhitespace, Foreground);
        }
    }

    private double GutterWidth
    {
        get
        {
            if (Editor is null || !CurrentSettings.ShowLineNumbers)
                return 0;
            var digits = Editor.Snapshot.LineCount.ToString(CultureInfo.InvariantCulture).Length;
            return (Math.Max(3, digits) + 2) * Metrics.CellWidth;
        }
    }

    private DisplayLine GetLine(long line)
    {
        var snapshot = Editor!.Snapshot;
        if (_linesFrom != snapshot || _lines.Count > 1000)
        {
            _lines.Clear();
            _columnOffsets.Clear();
            _linesFrom = snapshot;
        }
        if (!_lines.TryGetValue(line, out var display))
            _lines[line] = display = new DisplayLine(snapshot.GetLine(line), Metrics);
        return display;
    }

    private TextPosition PositionAt(Point point)
    {
        var editor = Editor!;
        var line = Math.Clamp(editor.TopLine + (long)Math.Floor(point.Y / Metrics.LineHeight), 0, editor.Snapshot.LineCount - 1);
        return new TextPosition(line, GetLine(line).ColumnAt(point.X - GutterWidth - TextPadding + editor.HorizontalOffset));
    }

    internal Rect CaretRectangle()
    {
        if (Editor is not { } editor)
            return default;
        var x = GutterWidth + TextPadding + GetLine(editor.Caret.Line).XOf(editor.Caret.Column) - editor.HorizontalOffset;
        return new Rect(Math.Round(x), (editor.Caret.Line - editor.TopLine) * Metrics.LineHeight, 1.5, Metrics.LineHeight);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EditorProperty)
        {
            if (change.OldValue is EditorViewModel old)
            {
                old.Invalidated -= OnInvalidated;
                old.CaretMoved -= OnCaretMoved;
            }
            if (change.NewValue is EditorViewModel editor)
            {
                editor.Invalidated += OnInvalidated;
                editor.CaretMoved += OnCaretMoved;
            }
            _lines.Clear();
            _columnOffsets.Clear();
            _linesFrom = null;
            _widestLine = 0;
            InvalidateVisual();
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (change.Property == SettingsProperty || change.Property == ForegroundProperty)
        {
            _metrics = null;
            _lines.Clear();
            _widestLine = 0;
            InvalidateVisual();
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (change.Property == BoundsProperty)
        {
            if (Editor is { } current)
                current.TopLine = Math.Min(current.TopLine, MaxTopLine);
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnInvalidated(object? sender, EventArgs e)
    {
        if (Editor!.TopLine > MaxTopLine)
            Editor.TopLine = MaxTopLine;
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnCaretMoved(object? sender, EventArgs e)
    {
        ShowCaret();
        ScrollToCaret();
        _ime.CaretMoved();
    }

    // Drawing

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background ?? Brushes.Transparent, bounds);
        if (Editor is not { } editor)
            return;

        try
        {
            DrawText(context, editor, bounds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // For example another program has the file locked. Show why, and try again shortly.
            using var message = Metrics.CreateLayout(ex.Message, GutterForeground);
            message.Draw(context, new Point(GutterWidth + TextPadding, bounds.Height / 2));
            DispatcherTimer.RunOnce(InvalidateVisual, TimeSpan.FromSeconds(1));
        }
    }

    private void DrawText(DrawingContext context, EditorViewModel editor, Rect bounds)
    {
        var metrics = Metrics;
        var gutter = GutterWidth;
        var textLeft = gutter + TextPadding;
        var snapshot = editor.Snapshot;
        var last = Math.Min(snapshot.LineCount - 1, editor.TopLine + (long)(Bounds.Height / metrics.LineHeight) + 1);
        var widest = _widestLine;

        using (context.PushClip(new Rect(gutter, 0, Math.Max(0, bounds.Width - gutter), bounds.Height)))
        {
            DrawHighlights(context, editor, last, textLeft);
            for (var line = editor.TopLine; line <= last; line++)
            {
                var display = GetLine(line);
                widest = Math.Max(widest, display.Width);
                var y = (line - editor.TopLine) * metrics.LineHeight;
                DrawSelection(context, editor, line, display, y, textLeft);

                var origin = new Point(textLeft - editor.HorizontalOffset, y);
                display.Draw(context, origin, editor.HorizontalOffset, editor.HorizontalOffset + TextAreaWidth);
                if (display.IsTruncated)
                {
                    using var note = metrics.CreateLayout(" … the rest of this line is too long to show", GutterForeground);
                    note.Draw(context, origin + new Point(display.Width, 0));
                }
            }

            if (_caretVisible && IsFocused)
                context.FillRectangle(Foreground, CaretRectangle());
        }

        if (gutter > 0)
        {
            for (var line = editor.TopLine; line <= last; line++)
            {
                using var number = metrics.CreateLayout((line + 1).ToString(CultureInfo.InvariantCulture),
                    line == editor.Caret.Line ? Foreground : GutterForeground);
                number.Draw(context, new Point(gutter - metrics.CellWidth - number.Width, (line - editor.TopLine) * metrics.LineHeight));
            }
            context.FillRectangle(GutterForeground, new Rect(gutter - 1, 0, 0.5, bounds.Height));
        }

        if (widest > _widestLine)
        {
            _widestLine = widest;
            Dispatcher.UIThread.Post(() => ScrollChanged?.Invoke(this, EventArgs.Empty));
        }
    }

    private void DrawSelection(DrawingContext context, EditorViewModel editor, long line, DisplayLine display, double y, double textLeft)
    {
        var start = editor.SelectionStart;
        var end = editor.SelectionEnd;
        if (!editor.HasSelection || line < start.Line || line > end.Line)
            return;
        var from = line == start.Line ? display.XOf(start.Column) : 0;
        var to = line == end.Line ? display.XOf(end.Column) : display.Width + Metrics.CellWidth; // include the line ending
        FillSpan(context, SelectionBrush, from, to, y, textLeft);
    }

    private void DrawHighlights(DrawingContext context, EditorViewModel editor, long lastLine, double textLeft)
    {
        var snapshot = editor.Snapshot;
        if (editor.HighlightedSnapshot != snapshot || editor.Highlights.Count == 0)
            return;

        for (var line = editor.TopLine; line <= lastLine; line++)
        {
            // Only what is on screen: a single long line can hold any number of matches.
            var display = GetLine(line);
            var (firstColumn, lastColumn) = display.ColumnsBetween(editor.HorizontalOffset, editor.HorizontalOffset + TextAreaWidth);
            if (!_columnOffsets.TryGetValue(line, out var offsets))
                _columnOffsets[line] = offsets = snapshot.GetColumnOffsets(line);
            var lineStart = snapshot.GetLineStart(line);
            var from = lineStart + (offsets?[firstColumn] ?? firstColumn);
            var to = lineStart + (offsets?[lastColumn] ?? lastColumn);

            var first = FirstEndingAfter(editor.Highlights, from);
            var limit = display.IsLeftToRight ? editor.Highlights.Count : Math.Min(editor.Highlights.Count, first + MaxSlowHighlights);
            for (var i = first; i < limit && editor.Highlights[i].Offset < to; i++)
            {
                var match = editor.Highlights[i];
                FillSpan(context, HighlightBrush, display.XOf(ColumnOf(match.Offset - lineStart)),
                    display.XOf(ColumnOf(match.Offset + match.Length - lineStart)), (line - editor.TopLine) * Metrics.LineHeight, textLeft);
            }

            int ColumnOf(long offset)
            {
                var within = (int)Math.Clamp(offset, 0, offsets?[^1] ?? display.Text.Length);
                if (offsets is null)
                    return within;
                var column = Array.BinarySearch(offsets, within);
                if (column < 0)
                    return ~column;
                return column > 0 && offsets[column - 1] == within ? column - 1 : column; // the start of a surrogate pair
            }
        }
    }

    private static int FirstEndingAfter(IReadOnlyList<SearchMatch> matches, long offset)
    {
        int low = 0, high = matches.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (matches[middle].Offset + matches[middle].Length <= offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private void FillSpan(DrawingContext context, IBrush brush, double from, double to, double y, double textLeft)
    {
        var offset = Editor!.HorizontalOffset;
        from = Math.Max(from - offset, -TextPadding);
        to = Math.Min(to - offset, Bounds.Width);
        if (to > from)
            context.FillRectangle(brush, new Rect(textLeft + from, y, to - from, Metrics.LineHeight));
    }

    // Focus and caret

    private void ShowCaret()
    {
        _caretVisible = true;
        if (IsFocused)
        {
            _caretTimer.Stop();
            _caretTimer.Start();
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        ShowCaret();
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _caretTimer.Stop();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _caretTimer.Stop();
    }

    // Mouse

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Editor is not { } editor || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        Focus();
        var point = e.GetPosition(this);
        var position = PositionAt(point);
        if (e.ClickCount == 3 || point.X < GutterWidth)
        {
            editor.SelectLine(position.Line);
        }
        else if (e.ClickCount == 2)
        {
            editor.SelectWordAt(position);
        }
        else
        {
            editor.MoveTo(position, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            _isSelecting = true;
            e.Pointer.Capture(this);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_isSelecting && Editor is { } editor)
            editor.MoveTo(PositionAt(e.GetPosition(this)), select: true);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _isSelecting = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _isSelecting = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Editor is not { } editor)
            return;
        var sideways = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0;
        var lines = sideways ? 0 : e.Delta.Y * WheelLines;
        var cells = (sideways ? e.Delta.Y : e.Delta.X) * WheelLines * 2;
        // Touchpads send small steps; always move at least one line for them.
        var step = lines == 0 ? 0 : (long)(Math.Sign(lines) * Math.Max(1, Math.Round(Math.Abs(lines))));
        ScrollTo(editor.TopLine - step, editor.HorizontalOffset - cells * Metrics.CellWidth);
        e.Handled = true;
    }

    // Keyboard

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (Editor is not { } editor || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
            return;
        editor.Insert(e.Text, isTyping: true);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && Editor is { } editor)
            e.Handled = HandleKey(editor, e);
    }

    private bool HandleKey(EditorViewModel editor, KeyEventArgs e)
    {
        // Command is Ctrl, or Cmd on a Mac. Word movement is Ctrl, or Option on a Mac.
        var isMac = OperatingSystem.IsMacOS();
        var command = e.KeyModifiers.HasFlag(isMac ? KeyModifiers.Meta : KeyModifiers.Control);
        var byWord = e.KeyModifiers.HasFlag(isMac ? KeyModifiers.Alt : KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        switch (e.Key)
        {
            case Key.Left when isMac && command: editor.MoveToLineStart(shift); return true;
            case Key.Right when isMac && command: editor.MoveToLineEnd(shift); return true;
            case Key.Up when isMac && command: editor.MoveToStart(shift); return true;
            case Key.Down when isMac && command: editor.MoveToEnd(shift); return true;
            case Key.Left: editor.MoveLeft(shift, byWord); return true;
            case Key.Right: editor.MoveRight(shift, byWord); return true;
            case Key.Up when command: ScrollTo(editor.TopLine - 1, editor.HorizontalOffset); return true;
            case Key.Down when command: ScrollTo(editor.TopLine + 1, editor.HorizontalOffset); return true;
            case Key.Up: editor.MoveVertically(-1, shift); return true;
            case Key.Down: editor.MoveVertically(1, shift); return true;
            case Key.PageUp:
            case Key.PageDown:
                var page = Math.Max(1, VisibleLineCount - 1) * (e.Key == Key.PageUp ? -1L : 1L);
                ScrollTo(editor.TopLine + page, editor.HorizontalOffset);
                editor.MoveVertically(page, shift);
                return true;
            case Key.Home when command: editor.MoveToStart(shift); return true;
            case Key.End when command: editor.MoveToEnd(shift); return true;
            case Key.Home: editor.MoveToLineStart(shift); return true;
            case Key.End: editor.MoveToLineEnd(shift); return true;
            case Key.Enter: editor.Insert("\n"); return true;
            case Key.Tab when !command && !shift:
                editor.InsertTab(CurrentSettings.TabSize, CurrentSettings.InsertSpaces);
                return true;
            case Key.Delete when shift && !command: return RequestClipboard(ClipboardAction.Cut);
            case Key.Insert when shift: return RequestClipboard(ClipboardAction.Paste);
            case Key.Insert when command: return RequestClipboard(ClipboardAction.Copy);
            case Key.Back: editor.Backspace(byWord); return true;
            case Key.Delete: editor.Delete(byWord); return true;
        }

        // AltGr arrives as Ctrl+Alt and must keep typing characters.
        if (!command || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            return false;

        switch (e.Key)
        {
            case Key.A: editor.SelectAll(); return true;
            case Key.Z when shift: editor.Redo(); return true;
            case Key.Z: editor.Undo(); return true;
            case Key.Y: editor.Redo(); return true;
            case Key.X: return RequestClipboard(ClipboardAction.Cut);
            case Key.C: return RequestClipboard(ClipboardAction.Copy);
            case Key.V: return RequestClipboard(ClipboardAction.Paste);
            default: return false;
        }
    }

    private bool RequestClipboard(ClipboardAction action)
    {
        ClipboardRequested?.Invoke(this, action);
        return true;
    }

    /// <summary>Tells input methods, such as those for Chinese or Japanese, where the caret is.</summary>
    private sealed class ImeClient(TextView view) : TextInputMethodClient
    {
        public override Visual TextViewVisual => view;
        public override bool SupportsPreedit => false;
        public override bool SupportsSurroundingText => false;
        public override string SurroundingText => "";
        public override Rect CursorRectangle => view.CaretRectangle();
        public override TextSelection Selection { get; set; }
        public void CaretMoved() => RaiseCursorRectangleChanged();
    }
}
