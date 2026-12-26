using System.IO.MemoryMappedFiles;

namespace AquaEdit.Core;

/// <summary>
/// Read-only access to a file through a few fixed-size memory-mapped windows.
/// Reads may cross windows and may come from any thread.
/// </summary>
internal sealed unsafe class MappedFile : ByteSource, IDisposable
{
    private readonly record struct Window(long Number, MemoryMappedViewAccessor View);

    private readonly Lock _lock = new();
    private readonly Dictionary<long, LinkedListNode<Window>> _windows = [];
    private readonly LinkedList<Window> _recent = [];
    private readonly long _windowSize;
    private readonly int _maxWindows;
    private readonly string _path;
    private MemoryMappedFile? _map;
    private bool _reopenOnRead;

    private MappedFile(string path, long length, NewlineIndex index, BufferOptions options) : base(index)
    {
        _path = path;
        Length = length;
        _windowSize = Math.Clamp(options.WindowSizeMegabytes, 1, 1024) * 1024L * 1024L;
        _maxWindows = Math.Max(1, options.MaxWindows);
    }

    public override long Length { get; }

    /// <summary>
    /// Opens a file that was just written, whose length and newlines are known. If it is locked, reads fail
    /// until it can be opened.
    /// </summary>
    public static MappedFile OpenSaved(string path, long length, NewlineIndex index, BufferOptions options)
    {
        var file = new MappedFile(path, length, index, options);
        for (var attempt = 1; !file.TryReopen() && attempt < 10; attempt++)
            Thread.Sleep(50); // virus scanners often hold a new file for a moment
        return file;
    }

    /// <summary>Opens a file, detects its encoding and scans it for newlines.</summary>
    public static MappedFile OpenAndIndex(
        string path, BufferOptions options, out DocumentEncoding encoding, IProgress<double>? progress, CancellationToken token)
    {
        var length = new FileInfo(path).Length;
        encoding = DetectEncoding(path, length);
        var index = new NewlineIndex(encoding);
        var file = new MappedFile(path, length, index, options);
        try
        {
            file.Reopen();
            var buffer = new byte[1024 * 1024];
            for (long offset = 0; offset < length;)
            {
                token.ThrowIfCancellationRequested();
                var chunk = buffer.AsSpan(0, (int)Math.Min(buffer.Length, length - offset));
                file.Read(offset, chunk);
                index.Append(chunk);
                offset += chunk.Length;
                progress?.Report(offset * 100.0 / length);
            }
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static DocumentEncoding DetectEncoding(string path, long length)
    {
        using var stream = OpenStream(path);
        var sample = new byte[(int)Math.Min(64 * 1024, length)];
        var read = stream.ReadAtLeast(sample, sample.Length, throwOnEndOfStream: false);
        return DocumentEncoding.Detect(sample.AsSpan(0, read), length);
    }

    // Sharing everything lets us open logs that another program is still writing.
    private static FileStream OpenStream(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

    public override void Read(long offset, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + destination.Length, Length);

        while (destination.Length > 0)
        {
            var number = offset / _windowSize;
            var within = offset % _windowSize;
            var take = (int)Math.Min(_windowSize - within, destination.Length);

            // The acquired pointer keeps the view mapped even if another thread evicts it meanwhile.
            var view = Acquire(number, out var pointer);
            try
            {
                new ReadOnlySpan<byte>(pointer + view.PointerOffset + within, take).CopyTo(destination);
            }
            finally
            {
                view.SafeMemoryMappedViewHandle.ReleasePointer();
            }

            offset += take;
            destination = destination[take..];
        }
    }

    private MemoryMappedViewAccessor Acquire(long number, out byte* pointer)
    {
        lock (_lock)
        {
            if (_reopenOnRead)
                Reopen();
            ObjectDisposedException.ThrowIf(_map is null, this);

            if (_windows.TryGetValue(number, out var node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
            }
            else
            {
                var start = number * _windowSize;
                var view = _map.CreateViewAccessor(start, Math.Min(_windowSize, Length - start), MemoryMappedFileAccess.Read);
                node = _recent.AddFirst(new Window(number, view));
                _windows.Add(number, node);
                if (_windows.Count > _maxWindows)
                {
                    var oldest = _recent.Last!.Value;
                    _recent.RemoveLast();
                    _windows.Remove(oldest.Number);
                    oldest.View.Dispose();
                }
            }

            pointer = null;
            node.Value.View.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            return node.Value.View;
        }
    }

    /// <summary>Unmaps the file so that it can be replaced on disk.</summary>
    public void Release()
    {
        lock (_lock)
        {
            foreach (var window in _recent)
                window.View.Dispose();
            _recent.Clear();
            _windows.Clear();
            _map?.Dispose();
            _map = null;
            _reopenOnRead = false;
        }
    }

    /// <summary>Maps the file again after <see cref="Release"/>.</summary>
    public void Reopen()
    {
        lock (_lock)
        {
            if (_map is not null || Length == 0) // an empty file cannot be mapped
                return;
            var stream = OpenStream(_path);
            try
            {
                if (stream.Length < Length)
                    throw new IOException("Another program has shortened the file.");
                _map = MemoryMappedFile.CreateFromFile(
                    stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
                _reopenOnRead = false;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
    }

    /// <summary>Like <see cref="Reopen"/>, but if the file is unavailable now, later reads try again.</summary>
    public bool TryReopen()
    {
        lock (_lock)
        {
            try
            {
                Reopen();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _reopenOnRead = true;
                return false;
            }
        }
    }

    public void Dispose() => Release();
}
