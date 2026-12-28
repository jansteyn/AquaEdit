using System.Text.RegularExpressions;

namespace AquaEdit.Core;

public sealed record SearchQuery(string Text, bool CaseSensitive = false, bool UseRegex = false);

/// <summary>A match, in byte offsets. <c>Replacement</c> is set only when one was asked for.</summary>
public readonly record struct SearchMatch(long Offset, int Length, string? Replacement = null);

public sealed record SearchResults(IReadOnlyList<SearchMatch> Matches, bool IsCapped);

/// <summary>Streams through a document looking for text. Matches never span lines.</summary>
public static class SearchEngine
{
    private const int ChunkBytes = 1024 * 1024;

    /// <summary>A line longer than this is searched in parts; a regex cannot match across the parts.</summary>
    private const int MaxChunkBytes = 16 * 1024 * 1024;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Finds up to <paramref name="limit"/> matches at or after <paramref name="from"/> in the background.</summary>
    public static Task<SearchResults> FindAllAsync(
        TextSnapshot snapshot, SearchQuery query, int limit, IProgress<double>? progress = null, CancellationToken cancellationToken = default,
        long from = 0) =>
        Task.Run(() =>
        {
            var matches = new List<SearchMatch>();
            // A regex must see the whole line, or anchors such as ^ would match in the middle of it.
            var start = query.UseRegex && from > 0 ? snapshot.GetLineStart(snapshot.GetPosition(from).Line) : from;
            foreach (var match in Find(snapshot, query, null, progress, cancellationToken, start))
            {
                if (match.Offset < from)
                    continue;
                if (matches.Count == limit)
                    return new SearchResults(matches, true);
                matches.Add(match);
            }
            return new SearchResults(matches, false);
        }, cancellationToken);

    /// <summary>Finds the last <paramref name="limit"/> matches that start before an offset.</summary>
    public static Task<SearchResults> FindLastAsync(
        TextSnapshot snapshot, SearchQuery query, int limit, long before,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var matches = new Queue<SearchMatch>();
            var isCapped = false;
            foreach (var match in Find(snapshot, query, null, progress, cancellationToken))
            {
                if (match.Offset >= before)
                    break;
                if (matches.Count == limit)
                {
                    matches.Dequeue();
                    isCapped = true;
                }
                matches.Enqueue(match);
            }
            return new SearchResults([.. matches], isCapped);
        }, cancellationToken);

    /// <summary>
    /// Finds matches in document order. With a regex, <paramref name="replacement"/> may use groups such as
    /// <c>$1</c> and each match carries its expanded text.
    /// </summary>
    public static IEnumerable<SearchMatch> Find(
        TextSnapshot snapshot, SearchQuery query, string? replacement = null,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default, long start = 0)
    {
        if (query.Text.Length == 0)
            yield break;

        var regex = query.UseRegex
            ? new Regex(query.Text, query.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase, RegexTimeout)
            : null;
        var encoding = snapshot.Encoding;
        var buffer = new byte[(int)Math.Min(ChunkBytes, snapshot.Length)];
        var found = new List<SearchMatch>();

        for (var position = start; position < snapshot.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var available = (int)Math.Min(buffer.Length, snapshot.Length - position);
            snapshot.Read(position, buffer.AsSpan(0, available));
            var end = available;
            var cutInsideLine = false;

            if (position + available < snapshot.Length)
            {
                end = encoding.IndexAfterLastNewline(buffer.AsSpan(0, available));
                if (end == 0 && buffer.Length < MaxChunkBytes)
                {
                    buffer = new byte[(int)Math.Min(buffer.Length * 4L, MaxChunkBytes)];
                    continue;
                }
                if (end == 0)
                {
                    end = encoding.TrimToCharBoundary(buffer.AsSpan(0, available));
                    cutInsideLine = true;
                }
            }

            found.Clear();
            var text = encoding.GetString(buffer.AsSpan(0, end));
            var offsets = new OffsetMap(encoding, buffer, end, text.Length);
            if (regex is null)
                FindLiteral(text, query, position, ref offsets, found);
            else
                FindRegex(text, regex, replacement, position, ref offsets, found);

            var next = position + end;
            if (cutInsideLine && regex is null && query.Text.Length > 1)
            {
                // Look again at the tail, where a match may continue into the next part.
                offsets = new OffsetMap(encoding, buffer, end, text.Length);
                var tail = Math.Max(1, text.Length - (query.Text.Length - 1));
                if (tail > 1 && SplitsPair(text, tail))
                    tail--;
                next = position + offsets.ToByte(tail);
                if (found.Count > 0)
                    next = Math.Max(next, found[^1].Offset + found[^1].Length);
            }

            foreach (var match in found)
                yield return match;

            position = next;
            progress?.Report(position * 100.0 / snapshot.Length);
        }
    }

    /// <summary>The text one match should become, or null if it no longer matches.</summary>
    public static string? GetReplacement(TextSnapshot snapshot, SearchQuery query, SearchMatch match, string replacement)
    {
        if (!query.UseRegex)
            return replacement;

        var position = snapshot.GetPosition(match.Offset);
        var line = snapshot.GetLine(position.Line).Text;
        var regex = new Regex(query.Text, query.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase, RegexTimeout);
        for (var found = regex.Match(line); found.Success && found.Index <= position.Column + 1; found = found.NextMatch())
        {
            var start = SplitsPair(line, found.Index) ? found.Index - 1 : found.Index;
            if (start == position.Column && found.Length > 0)
                return found.Result(replacement);
        }
        return null;
    }

    private static void FindLiteral(string text, SearchQuery query, long origin, ref OffsetMap offsets, List<SearchMatch> found)
    {
        var comparison = query.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var at = 0; ;)
        {
            var next = text.AsSpan(at).IndexOf(query.Text, comparison);
            if (next < 0)
                return;
            at += next;
            Add(text, at, query.Text.Length, null, origin, ref offsets, found);
            at += query.Text.Length;
        }
    }

    private static void FindRegex(
        string text, Regex regex, string? replacement, long origin, ref OffsetMap offsets, List<SearchMatch> found)
    {
        for (var lineStart = 0; lineStart < text.Length;)
        {
            var newline = text.IndexOf('\n', lineStart);
            var next = newline < 0 ? text.Length : newline + 1;
            var lineEnd = newline < 0 ? text.Length : newline;
            if (lineEnd > lineStart && text[lineEnd - 1] == '\r')
                lineEnd--;

            if (replacement is null)
            {
                foreach (var match in regex.EnumerateMatches(text.AsSpan(lineStart, lineEnd - lineStart)))
                {
                    if (match.Length > 0)
                        Add(text, lineStart + match.Index, match.Length, null, origin, ref offsets, found);
                }
            }
            else
            {
                for (var match = regex.Match(text[lineStart..lineEnd]); match.Success; match = match.NextMatch())
                {
                    if (match.Length > 0)
                        Add(text, lineStart + match.Index, match.Length, match.Result(replacement), origin, ref offsets, found);
                }
            }

            lineStart = next;
        }
    }

    /// <summary>
    /// Adds a match. A regex can match half of a surrogate pair, such as an emoji; that counts as the whole
    /// character, and the other half is not a second match.
    /// </summary>
    private static void Add(
        string text, int index, int length, string? replacement, long origin, ref OffsetMap offsets, List<SearchMatch> found)
    {
        var last = index + length;
        if (SplitsPair(text, index))
            index--;
        if (SplitsPair(text, last))
            last++;
        if (index < offsets.Position)
            return;

        var start = offsets.ToByte(index);
        var end = offsets.ToByte(last);
        if (end > start)
            found.Add(new SearchMatch(origin + start, end - start, replacement));
    }

    private static bool SplitsPair(string text, int index) =>
        index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]);

    /// <summary>Turns ascending char positions of a decoded chunk into byte positions.</summary>
    private struct OffsetMap(DocumentEncoding encoding, byte[] bytes, int byteCount, int charCount)
    {
        private readonly bool _isOneToOne = byteCount == charCount;
        private int _byte;

        /// <summary>The char position asked for last.</summary>
        public int Position { get; private set; }

        public int ToByte(int index)
        {
            var previous = Position;
            Position = index;
            if (_isOneToOne)
                return index;
            _byte += encoding.GetByteLength(bytes.AsSpan(_byte, byteCount - _byte), index - previous);
            return _byte;
        }
    }
}
