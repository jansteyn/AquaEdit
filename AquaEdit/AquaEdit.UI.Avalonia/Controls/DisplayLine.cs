using System.Text;
using AquaEdit.Core;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace AquaEdit.UI.Avalonia.Controls;

/// <summary>Font and layout measurements shared by all lines.</summary>
internal sealed record TextMetrics(
    Typeface Typeface, double FontSize, double CellWidth, double LineHeight, double Baseline, int TabSize, bool ShowWhitespace, IBrush Foreground)
{
    public TextLayout CreateLayout(string text, IBrush? brush = null) => new(text, Typeface, FontSize, brush ?? Foreground);
}

/// <summary>
/// One line prepared for drawing. Ordinary text, and any very long line, is placed on a grid of
/// equal cells so only the visible part is laid out. Short lines with other scripts or emoji use a full layout.
/// </summary>
internal sealed class DisplayLine
{
    private const int MaxLaidOutLength = 4096;

    private readonly TextMetrics _metrics;
    private readonly string _display;
    private readonly int[]? _cells; // display index of each column, when tabs make them differ
    private readonly TextLayout? _layout;
    private double[]? _positions; // x of each display index of a laid-out line; empty if not known
    private TextLayout? _slice;
    private (int Start, int Length) _sliceRange;

    public DisplayLine(LineText line, TextMetrics metrics)
    {
        _metrics = metrics;
        Text = line.Text;
        IsTruncated = line.IsTruncated;
        (_display, _cells) = Expand(line.Text, metrics);

        var onGrid = _display.Length > MaxLaidOutLength || !Text.AsSpan().ContainsAnyExcept(GridCharacters);
        if (!onGrid)
            _layout = metrics.CreateLayout(_display);
        Width = _layout?.WidthIncludingTrailingWhitespace ?? _display.Length * metrics.CellWidth;
    }

    private static readonly System.Buffers.SearchValues<char> GridCharacters = System.Buffers.SearchValues.Create(
        [.. Enumerable.Range(0x20, 0x5F).Concat(Enumerable.Range(0xA0, 0x1B0)).Where(c => c != 0xAD).Select(c => (char)c), '\t']);

    public string Text { get; }
    public bool IsTruncated { get; }
    public double Width { get; }

    private static (string, int[]?) Expand(string text, TextMetrics metrics)
    {
        var hasTab = text.Contains('\t');
        if (!hasTab && !metrics.ShowWhitespace && !text.AsSpan().ContainsAnyInRange('\0', '\u001F') && !text.AsSpan().ContainsAnyInRange('\u007F', '\u009F')
            && !text.AsSpan().ContainsAny('\u2028', '\u2029'))
            return (text, null);

        var display = new StringBuilder(text.Length + 16);
        var cells = hasTab ? new int[text.Length + 1] : null;
        for (var i = 0; i < text.Length; i++)
        {
            if (cells is not null)
                cells[i] = display.Length;
            var c = text[i];
            switch (c)
            {
                case '\t':
                    var width = metrics.TabSize - display.Length % metrics.TabSize;
                    display.Append(metrics.ShowWhitespace ? '→' : ' ').Append(' ', width - 1);
                    break;
                case ' ':
                    display.Append(metrics.ShowWhitespace ? '·' : ' ');
                    break;
                case < ' ':
                    display.Append((char)('\u2400' + c)); // visible symbol for a control character
                    break;
                case '\u007F':
                    display.Append('\u2421');
                    break;
                case '\u0085' or '\u2028' or '\u2029':
                    display.Append('\u2424'); // these would break the line in two when drawn
                    break;
                case > '\u007F' and < '\u00A0':
                    display.Append('\u2426'); // control characters without a symbol of their own
                    break;
                default:
                    display.Append(c);
                    break;
            }
        }
        if (cells is not null)
            cells[text.Length] = display.Length;
        return (display.ToString(), cells);
    }

    public double XOf(int column)
    {
        column = Math.Clamp(column, 0, Text.Length);
        var cell = _cells?[column] ?? column;
        if (_layout is null)
            return cell * _metrics.CellWidth;
        return Positions is { Length: > 0 } known ? known[cell] : _layout.HitTestTextPosition(cell).X;
    }

    private double[] Positions => _positions ??= MeasurePositions(_layout!, _display.Length) ?? [];

    /// <summary>
    /// Reads every position in one pass, because asking the layout for one scans the line again. Returns
    /// null for right-to-left text, where positions do not simply add up.
    /// </summary>
    private static double[]? MeasurePositions(TextLayout layout, int length)
    {
        if (layout.TextLines.Count != 1)
            return null;

        var positions = new double[length + 1];
        Array.Fill(positions, double.NaN);
        double x = 0;
        var start = 0;
        foreach (var run in layout.TextLines[0].TextRuns)
        {
            if (run is ShapedTextRun shaped)
            {
                if (shaped.BidiLevel % 2 != 0)
                    return null;
                var glyphs = shaped.ShapedBuffer;
                for (var i = 0; i < glyphs.Length; i++)
                {
                    var index = start + glyphs[i].GlyphCluster - glyphs[0].GlyphCluster;
                    if (index < 0 || index > length)
                        return null;
                    if (double.IsNaN(positions[index]))
                        positions[index] = x;
                    x += glyphs[i].GlyphAdvance;
                }
            }
            else if (run is not TextEndOfLine)
            {
                return null;
            }
            start += run.Length;
        }

        if (Math.Abs(x - layout.TextLines[0].WidthIncludingTrailingWhitespace) > 0.5)
            return null;
        positions[length] = x;
        for (var i = 1; i < length; i++)
        {
            if (double.IsNaN(positions[i]))
                positions[i] = positions[i - 1]; // inside a character made of several chars
        }
        return positions;
    }

    /// <summary>The columns between two x positions, or all of them if their order on screen may differ.</summary>
    public (int First, int Last) ColumnsBetween(double from, double to) => IsLeftToRight
        ? (Math.Max(0, ColumnAt(from) - 1), Math.Min(Text.Length, ColumnAt(to) + 1))
        : (0, Text.Length);

    /// <summary>False if finding a position is slow and the order on screen may differ.</summary>
    public bool IsLeftToRight => _layout is null || Positions.Length > 0;

    public int ColumnAt(double x)
    {
        int cell;
        if (_layout is null)
        {
            cell = (int)Math.Clamp(Math.Round(x / _metrics.CellWidth), 0, _display.Length);
        }
        else
        {
            var hit = _layout.HitTestPoint(new Point(Math.Max(0, x), _metrics.LineHeight / 2));
            cell = x >= Width ? _display.Length : hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength;
        }

        var column = cell;
        if (_cells is not null)
        {
            column = Array.BinarySearch(_cells, cell);
            if (column < 0)
            {
                column = ~column;
                if (column > 0 && cell - _cells[column - 1] < _cells[column] - cell)
                    column--;
            }
        }
        column = Math.Clamp(column, 0, Text.Length);
        return column > 0 && column < Text.Length && char.IsLowSurrogate(Text[column]) ? column - 1 : column;
    }

    /// <summary>Draws the part between two x positions of the line, with x = 0 at the origin.</summary>
    public void Draw(DrawingContext context, Point origin, double fromX, double toX)
    {
        if (_layout is not null)
        {
            // Emoji and other scripts come from taller fonts; keep them on the same baseline.
            _layout.Draw(context, new Point(origin.X, origin.Y + _metrics.Baseline - _layout.Baseline));
            return;
        }

        var start = Math.Clamp((int)(fromX / _metrics.CellWidth), 0, _display.Length);
        var end = Math.Clamp((int)(toX / _metrics.CellWidth) + 2, start, _display.Length);
        if (start > 0 && start < _display.Length && char.IsLowSurrogate(_display[start]))
            start--;
        if (start == end)
            return;

        if (_slice is null || _sliceRange != (start, end - start))
        {
            _slice?.Dispose();
            _sliceRange = (start, end - start);
            _slice = _metrics.CreateLayout(_display.Substring(start, end - start));
        }
        _slice.Draw(context, new Point(origin.X + start * _metrics.CellWidth, origin.Y));
    }
}
