using System.Runtime.InteropServices;
using System.Text;

namespace AquaEdit.Core;

/// <summary>
/// The encodings a document can be stored in, plus the byte/char arithmetic the editor needs.
/// Bytes that are not valid in the encoding are shown as U+FFFD but never rewritten.
/// </summary>
public sealed class DocumentEncoding
{
    public static readonly DocumentEncoding Utf8 = new("UTF-8", new UTF8Encoding(false), [], 1);
    public static readonly DocumentEncoding Utf8Bom = new("UTF-8 with BOM", new UTF8Encoding(false), [0xEF, 0xBB, 0xBF], 1);
    public static readonly DocumentEncoding Utf16Le = new("UTF-16 LE", new UnicodeEncoding(false, false), [0xFF, 0xFE], 2);
    public static readonly DocumentEncoding Utf16Be = new("UTF-16 BE", new UnicodeEncoding(true, false), [0xFE, 0xFF], 2);
    public static readonly DocumentEncoding Latin1 = new("ISO-8859-1", Encoding.Latin1, [], 1);

    public static IReadOnlyList<DocumentEncoding> All { get; } = [Utf8, Utf8Bom, Utf16Le, Utf16Be, Latin1];

    private readonly byte[] _preamble;

    private DocumentEncoding(string name, Encoding encoding, byte[] preamble, int unitSize)
    {
        Name = name;
        Encoding = encoding;
        _preamble = preamble;
        UnitSize = unitSize;
    }

    public string Name { get; }
    public Encoding Encoding { get; }
    public ReadOnlySpan<byte> Preamble => _preamble;

    /// <summary>Size in bytes of one code unit; offsets are always a multiple of this.</summary>
    internal int UnitSize { get; }

    private bool IsUtf8 => Encoding is UTF8Encoding;

    public static DocumentEncoding FromName(string? name) =>
        All.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Utf8;

    /// <summary>Picks an encoding from the first bytes of a file.</summary>
    public static DocumentEncoding Detect(ReadOnlySpan<byte> sample, long fileLength)
    {
        if (sample.StartsWith(Utf8Bom.Preamble))
            return Utf8Bom;

        // An odd length cannot be valid UTF-16; Latin-1 keeps every byte intact.
        if (sample.StartsWith(Utf16Le.Preamble))
            return fileLength % 2 == 0 ? Utf16Le : Latin1;
        if (sample.StartsWith(Utf16Be.Preamble))
            return fileLength % 2 == 0 ? Utf16Be : Latin1;

        var complete = sample.Length < fileLength ? sample[..Utf8.TrimToCharBoundary(sample)] : sample;
        return System.Text.Unicode.Utf8.IsValid(complete) ? Utf8 : Latin1;
    }

    /// <summary>True if every character of the text can be stored without loss.</summary>
    public bool CanEncode(string text) => this != Latin1 || !text.AsSpan().ContainsAnyExceptInRange('\0', '\u00FF');

    internal string GetString(ReadOnlySpan<byte> bytes) => Encoding.GetString(bytes);

    /// <summary>Number of bytes that decode to the first <paramref name="charCount"/> chars, never splitting a character.</summary>
    internal int GetByteLength(ReadOnlySpan<byte> bytes, int charCount)
    {
        if (!IsUtf8)
            return Math.Min(bytes.Length, charCount * UnitSize);

        var position = 0;
        while (charCount > 0 && position < bytes.Length)
        {
            if (bytes[position] < 0x80)
            {
                position++;
                charCount--;
                continue;
            }

            Rune.DecodeFromUtf8(bytes[position..], out var rune, out var consumed);
            if (rune.Utf16SequenceLength > charCount)
                break;
            position += consumed;
            charCount -= rune.Utf16SequenceLength;
        }

        return position;
    }

    /// <summary>
    /// The byte position of every char and of the end, or null if each char is one byte. Both halves of a
    /// surrogate pair get the position of the character.
    /// </summary>
    internal int[]? GetCharOffsets(ReadOnlySpan<byte> bytes)
    {
        var count = Encoding.GetCharCount(bytes);
        if (count == bytes.Length)
            return null;

        var offsets = new int[count + 1];
        var position = 0;
        for (var i = 0; i < count;)
        {
            var units = 1;
            var size = UnitSize;
            if (IsUtf8)
            {
                Rune.DecodeFromUtf8(bytes[position..], out var rune, out size);
                units = rune.Utf16SequenceLength;
            }
            for (var unit = 0; unit < units && i < count; unit++)
                offsets[i++] = position;
            position += size;
        }
        offsets[count] = bytes.Length;
        return offsets;
    }

    /// <summary>Length of the longest prefix that does not end in the middle of a character.</summary>
    internal int TrimToCharBoundary(ReadOnlySpan<byte> bytes)
    {
        if (UnitSize == 2)
        {
            var length = bytes.Length & ~1;
            if (length >= 2)
            {
                var high = this == Utf16Le ? bytes[length - 1] : bytes[length - 2];
                if (high is >= 0xD8 and <= 0xDB)
                    length -= 2;
            }
            return length;
        }

        if (!IsUtf8)
            return bytes.Length;

        for (var back = 1; back <= Math.Min(3, bytes.Length); back++)
        {
            var b = bytes[^back];
            if ((b & 0xC0) == 0x80)
                continue;
            var needed = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
            return needed > back ? bytes.Length - back : bytes.Length;
        }

        return bytes.Length;
    }

    internal long CountNewlines(ReadOnlySpan<byte> bytes) => UnitSize == 1
        ? bytes.Count((byte)'\n')
        : MemoryMarshal.Cast<byte, ushort>(bytes).Count(NewlineUnit);

    /// <summary>Position just after the n-th newline (1-based), or -1.</summary>
    internal int IndexAfterNewline(ReadOnlySpan<byte> bytes, long n)
    {
        var position = 0;
        while (true)
        {
            var next = UnitSize == 1
                ? bytes[position..].IndexOf((byte)'\n')
                : MemoryMarshal.Cast<byte, ushort>(bytes[position..]).IndexOf(NewlineUnit) * 2;
            if (next < 0)
                return -1;
            position += next + UnitSize;
            if (--n == 0)
                return position;
        }
    }

    /// <summary>Position just after the last newline, or 0 if there is none.</summary>
    internal int IndexAfterLastNewline(ReadOnlySpan<byte> bytes)
    {
        var index = UnitSize == 1
            ? bytes.LastIndexOf((byte)'\n')
            : MemoryMarshal.Cast<byte, ushort>(bytes).LastIndexOf(NewlineUnit) * 2;
        return index < 0 ? 0 : index + UnitSize;
    }

    internal bool EndsWithCarriageReturn(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= UnitSize && Encoding.GetString(bytes[^UnitSize..]) == "\r";

    private ushort NewlineUnit => (this == Utf16Le) == BitConverter.IsLittleEndian ? (ushort)0x000A : (ushort)0x0A00;

    public override string ToString() => Name;
}
