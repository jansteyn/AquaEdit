using System.Buffers;

namespace AquaEdit.Core;

/// <summary>
/// Counts of newlines at fixed block boundaries. A line is found by binary search over the
/// counts and one short scan, so memory depends on file size (about 0.05%), not on line count.
/// </summary>
internal sealed class NewlineIndex(DocumentEncoding encoding)
{
    public const int BlockSize = 16 * 1024;

    private readonly List<long> _before = [0]; // _before[i] = newlines in blocks 0..i-1
    private int _filled;

    public DocumentEncoding Encoding { get; } = encoding;
    public long Total { get; private set; }

    /// <summary>Feeds the next bytes of the source. Lengths must be a multiple of the code unit size.</summary>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            var take = Math.Min(BlockSize - _filled, bytes.Length);
            Total += Encoding.CountNewlines(bytes[..take]);
            _filled += take;
            bytes = bytes[take..];
            if (_filled == BlockSize)
            {
                _before.Add(Total);
                _filled = 0;
            }
        }
    }

    public long BeforeBlock(long block) => _before[(int)block];

    /// <summary>The block holding the n-th newline (1-based).</summary>
    public int BlockOfNewline(long n)
    {
        int low = 0, high = _before.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_before[middle] < n)
                low = middle;
            else
                high = middle - 1;
        }
        return low;
    }
}

/// <summary>Immutable-once-written bytes that pieces of a document point into.</summary>
internal abstract class ByteSource
{
    protected ByteSource(NewlineIndex index) => Index = index;

    protected NewlineIndex Index { get; }
    public abstract long Length { get; }
    public long TotalNewlines => Index.Total;

    /// <summary>Fills the whole destination, or throws.</summary>
    public abstract void Read(long offset, Span<byte> destination);

    public long CountNewlines(long start, long length) =>
        length == 0 ? 0 : NewlinesBefore(start + length) - NewlinesBefore(start);

    public virtual long NewlinesBefore(long offset)
    {
        if (offset == Length)
            return Index.Total;

        var block = offset / NewlineIndex.BlockSize;
        var inBlock = (int)(offset % NewlineIndex.BlockSize);
        var count = Index.BeforeBlock(block);
        if (inBlock == 0)
            return count;

        var buffer = ArrayPool<byte>.Shared.Rent(NewlineIndex.BlockSize);
        try
        {
            var bytes = buffer.AsSpan(0, inBlock);
            Read(offset - inBlock, bytes);
            return count + Index.Encoding.CountNewlines(bytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Offset just after the n-th newline of the source (1-based).</summary>
    public virtual long OffsetAfterNewline(long n)
    {
        var block = Index.BlockOfNewline(n);
        var start = (long)block * NewlineIndex.BlockSize;
        var buffer = ArrayPool<byte>.Shared.Rent(NewlineIndex.BlockSize);
        try
        {
            var bytes = buffer.AsSpan(0, (int)Math.Min(NewlineIndex.BlockSize, Length - start));
            Read(start, bytes);
            var position = Index.Encoding.IndexAfterNewline(bytes, n - Index.BeforeBlock(block));
            if (position < 0)
                throw new IOException("The file was changed by another program while it was open.");
            return start + position;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

/// <summary>Append-only memory holding all text typed or pasted into a document.</summary>
internal sealed class AppendBuffer(DocumentEncoding encoding) : ByteSource(new NewlineIndex(encoding))
{
    private const int ChunkSize = 64 * 1024;

    private readonly Lock _lock = new();
    private readonly List<byte[]> _chunks = [];
    private long _length;

    public override long Length
    {
        get { lock (_lock) return _length; }
    }

    /// <summary>Stores the bytes and returns where they start.</summary>
    public long Append(ReadOnlySpan<byte> bytes)
    {
        lock (_lock)
        {
            var start = _length;
            Index.Append(bytes);
            while (bytes.Length > 0)
            {
                var used = (int)(_length % ChunkSize);
                if (used == 0)
                    _chunks.Add(new byte[ChunkSize]);
                var take = Math.Min(ChunkSize - used, bytes.Length);
                bytes[..take].CopyTo(_chunks[^1].AsSpan(used));
                _length += take;
                bytes = bytes[take..];
            }
            return start;
        }
    }

    public override void Read(long offset, Span<byte> destination)
    {
        lock (_lock)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + destination.Length, _length);
            while (destination.Length > 0)
            {
                var within = (int)(offset % ChunkSize);
                var take = Math.Min(ChunkSize - within, destination.Length);
                _chunks[(int)(offset / ChunkSize)].AsSpan(within, take).CopyTo(destination);
                offset += take;
                destination = destination[take..];
            }
        }
    }

    public override long NewlinesBefore(long offset)
    {
        lock (_lock) return base.NewlinesBefore(offset);
    }

    public override long OffsetAfterNewline(long n)
    {
        lock (_lock) return base.OffsetAfterNewline(n);
    }
}
