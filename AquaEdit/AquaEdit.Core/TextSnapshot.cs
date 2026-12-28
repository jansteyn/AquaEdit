namespace AquaEdit.Core;

/// <summary>A zero-based line and a zero-based UTF-16 column within it.</summary>
public readonly record struct TextPosition(long Line, int Column) : IComparable<TextPosition>
{
    public int CompareTo(TextPosition other) =>
        Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);

    public static bool operator <(TextPosition a, TextPosition b) => a.CompareTo(b) < 0;
    public static bool operator >(TextPosition a, TextPosition b) => a.CompareTo(b) > 0;
}

/// <summary>Decoded text of one line, without its line ending.</summary>
public readonly record struct LineText(string Text, bool IsTruncated);

/// <summary>
/// One immutable version of a document. Safe to read from any thread while the document is edited.
/// Offsets are in bytes and do not count a byte order mark.
/// </summary>
public sealed class TextSnapshot
{
    /// <summary>Lines longer than this are decoded only up to here. The rest is kept, but not shown.</summary>
    public const int MaxLineBytes = 256 * 1024;

    internal TextSnapshot(Piece? root, DocumentEncoding encoding)
    {
        Root = root;
        Encoding = encoding;
    }

    internal Piece? Root { get; }
    public DocumentEncoding Encoding { get; }
    public long Length => Piece.LengthOf(Root);
    public long LineCount => Piece.NewlinesOf(Root) + 1;

    public void Read(long offset, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + destination.Length, Length);
        Piece.Read(Root, offset, destination);
    }

    public long GetLineStart(long line)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(line, LineCount);
        return line == 0 ? 0 : Piece.OffsetAfterNewline(Root!, line);
    }

    /// <summary>Offset of the end of the line's text, before its line ending.</summary>
    public long GetLineEnd(long line)
    {
        if (line == LineCount - 1)
            return Length;

        var unit = Encoding.UnitSize;
        var end = GetLineStart(line + 1) - unit;
        Span<byte> last = stackalloc byte[2];
        last = last[..unit];
        if (end - unit >= GetLineStart(line))
        {
            Read(end - unit, last);
            if (Encoding.EndsWithCarriageReturn(last))
                end -= unit;
        }
        return end;
    }

    public LineText GetLine(long line)
    {
        var bytes = ReadLineBytes(line, out var truncated);
        return new LineText(Encoding.GetString(bytes), truncated);
    }

    public long GetOffset(TextPosition position) =>
        GetLineStart(position.Line) + Encoding.GetByteLength(ReadLineBytes(position.Line, out _), position.Column);

    public TextPosition GetPosition(long offset)
    {
        offset = Math.Clamp(offset, 0, Length);
        var line = Piece.NewlinesBefore(Root, offset);
        var bytes = ReadLineBytes(line, out _);
        var within = (int)Math.Min(offset - GetLineStart(line), bytes.Length);
        return new TextPosition(line, Encoding.Encoding.GetCharCount(bytes, 0, within));
    }

    /// <summary>
    /// For each column of the line and for its end, the byte offset from the start of the line. Null if
    /// every column is one byte.
    /// </summary>
    public int[]? GetColumnOffsets(long line) => Encoding.GetCharOffsets(ReadLineBytes(line, out _));

    public string GetText(long offset, long length)
    {
        var bytes = new byte[checked((int)length)];
        Read(offset, bytes);
        return Encoding.GetString(bytes);
    }

    private byte[] ReadLineBytes(long line, out bool truncated)
    {
        var start = GetLineStart(line);
        var length = GetLineEnd(line) - start;
        truncated = length > MaxLineBytes;
        var bytes = new byte[(int)Math.Min(length, MaxLineBytes)];
        Read(start, bytes);
        return truncated ? bytes[..Encoding.TrimToCharBoundary(bytes)] : bytes;
    }
}
