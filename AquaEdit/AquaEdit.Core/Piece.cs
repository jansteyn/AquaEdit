namespace AquaEdit.Core;

/// <summary>
/// A node of an immutable piece tree (a treap). Each node is a run of bytes in a source; reading the
/// tree in order gives the document. Edits build new nodes and share the rest, so older versions stay
/// valid for undo and for background work.
/// </summary>
internal sealed class Piece
{
    private readonly int _priority;

    private Piece(ByteSource source, long start, long length, long newlines, int priority, Piece? left, Piece? right)
    {
        Source = source;
        Start = start;
        Length = length;
        Newlines = newlines;
        _priority = priority;
        Left = left;
        Right = right;
        TotalLength = length + LengthOf(left) + LengthOf(right);
        TotalNewlines = newlines + NewlinesOf(left) + NewlinesOf(right);
    }

    public ByteSource Source { get; }
    public long Start { get; }
    public long Length { get; }
    public long Newlines { get; }
    public Piece? Left { get; }
    public Piece? Right { get; }
    public long TotalLength { get; }
    public long TotalNewlines { get; }

    public static long LengthOf(Piece? tree) => tree?.TotalLength ?? 0;
    public static long NewlinesOf(Piece? tree) => tree?.TotalNewlines ?? 0;

    public static Piece? Create(ByteSource source, long start, long length) =>
        length == 0 ? null : Create(source, start, length, source.CountNewlines(start, length));

    // Split halves also get a fresh priority; reusing the old one would let the tree degrade into a list.
    public static Piece? Create(ByteSource source, long start, long length, long newlines) =>
        length == 0 ? null : new(source, start, length, newlines, Random.Shared.Next(), null, null);

    private Piece With(Piece? left, Piece? right) => new(Source, Start, Length, Newlines, _priority, left, right);

    public static Piece? Merge(Piece? a, Piece? b)
    {
        if (a is null)
            return b;
        if (b is null)
            return a;
        return a._priority > b._priority
            ? a.With(a.Left, Merge(a.Right, b))
            : b.With(Merge(a, b.Left), b.Right);
    }

    public static (Piece? Left, Piece? Right) Split(Piece? tree, long offset)
    {
        if (tree is null || offset <= 0)
            return (null, tree);
        if (offset >= tree.TotalLength)
            return (tree, null);

        var leftLength = LengthOf(tree.Left);
        if (offset <= leftLength)
        {
            var (a, b) = Split(tree.Left, offset);
            return (a, tree.With(b, tree.Right));
        }

        var within = offset - leftLength;
        if (within >= tree.Length)
        {
            var (a, b) = Split(tree.Right, within - tree.Length);
            return (tree.With(tree.Left, a), b);
        }

        var newlines = tree.Source.CountNewlines(tree.Start, within);
        var first = Create(tree.Source, tree.Start, within, newlines);
        var second = Create(tree.Source, tree.Start + within, tree.Length - within, tree.Newlines - newlines);
        return (Merge(tree.Left, first), Merge(second, tree.Right));
    }

    /// <summary>Merges, joining the two pieces at the seam when they are neighbours in the same source.</summary>
    public static Piece? Join(Piece? a, Piece? b)
    {
        if (a is null || b is null)
            return a ?? b;

        var last = a;
        while (last.Right is not null)
            last = last.Right;
        var first = b;
        while (first.Left is not null)
            first = first.Left;

        if (last.Source != first.Source || last.Start + last.Length != first.Start)
            return Merge(a, b);

        var joined = Create(last.Source, last.Start, last.Length + first.Length, last.Newlines + first.Newlines);
        return Merge(Merge(WithoutLast(a), joined), WithoutFirst(b));
    }

    private static Piece? WithoutLast(Piece tree) =>
        tree.Right is null ? tree.Left : tree.With(tree.Left, WithoutLast(tree.Right));

    private static Piece? WithoutFirst(Piece tree) =>
        tree.Left is null ? tree.Right : tree.With(WithoutFirst(tree.Left), tree.Right);

    public static IEnumerable<Piece> InOrder(Piece? tree)
    {
        var pending = new Stack<Piece>();
        while (tree is not null || pending.Count > 0)
        {
            for (; tree is not null; tree = tree.Left)
                pending.Push(tree);
            var next = pending.Pop();
            yield return next;
            tree = next.Right;
        }
    }

    public static void Read(Piece? tree, long offset, Span<byte> destination)
    {
        while (tree is not null && destination.Length > 0)
        {
            var leftLength = LengthOf(tree.Left);
            if (offset < leftLength)
            {
                var fromLeft = (int)Math.Min(leftLength - offset, destination.Length);
                Read(tree.Left, offset, destination[..fromLeft]);
                offset += fromLeft;
                destination = destination[fromLeft..];
            }

            var within = offset - leftLength;
            if (destination.Length > 0 && within < tree.Length)
            {
                var take = (int)Math.Min(tree.Length - within, destination.Length);
                tree.Source.Read(tree.Start + within, destination[..take]);
                within += take;
                destination = destination[take..];
            }

            offset = within - tree.Length;
            tree = tree.Right;
        }
    }

    public static long NewlinesBefore(Piece? tree, long offset)
    {
        long count = 0;
        while (tree is not null)
        {
            var leftLength = LengthOf(tree.Left);
            if (offset <= leftLength)
            {
                tree = tree.Left;
                continue;
            }

            count += NewlinesOf(tree.Left);
            offset -= leftLength;
            if (offset <= tree.Length)
                return count + tree.Source.CountNewlines(tree.Start, offset);

            count += tree.Newlines;
            offset -= tree.Length;
            tree = tree.Right;
        }
        return count;
    }

    /// <summary>Offset just after the n-th newline (1-based), which must exist.</summary>
    public static long OffsetAfterNewline(Piece tree, long n)
    {
        long offset = 0;
        while (true)
        {
            var inLeft = NewlinesOf(tree.Left);
            if (n <= inLeft)
            {
                tree = tree.Left!;
                continue;
            }

            n -= inLeft;
            offset += LengthOf(tree.Left);
            if (n <= tree.Newlines)
                return offset + tree.Source.OffsetAfterNewline(tree.Source.NewlinesBefore(tree.Start) + n) - tree.Start;

            n -= tree.Newlines;
            offset += tree.Length;
            tree = tree.Right!;
        }
    }
}
