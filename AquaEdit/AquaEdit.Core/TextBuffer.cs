namespace AquaEdit.Core;

/// <summary>How much of a file is mapped at a time.</summary>
public sealed record BufferOptions(int MaxWindows = 10, int WindowSizeMegabytes = 16);

/// <summary>
/// An editable document over a memory-mapped file. The file is never changed until it is saved.
/// Edit from one thread only; use <see cref="Snapshot"/> to read from others.
/// </summary>
public sealed class TextBuffer : IDisposable
{
    /// <summary>Replaces <c>Inserted</c> with <c>Removed</c> at an offset, or the other way round.</summary>
    private sealed record Edit(long Offset, Piece? Removed, Piece? Inserted);

    /// <summary>How much deleted file content is copied to memory to keep undo working after a save.</summary>
    private const long MaxUndoBytesKeptOnSave = 64 * 1024 * 1024;

    private readonly BufferOptions _options;
    private readonly AppendBuffer _added;
    private readonly List<Edit> _undo = [];
    private readonly List<Edit> _redo = [];
    private MappedFile? _file;
    private Edit? _savedAt;
    private bool _savedStateLost;
    private bool _canExtendLastEdit;
    private bool _busy;
    private (long Length, DateTime Written) _diskState;

    /// <summary>The complete text, kept after a save that could only write part of the real file.</summary>
    private string? _recoveryFile;

    private TextBuffer(DocumentEncoding encoding, string newLine, BufferOptions options)
    {
        Encoding = encoding;
        NewLine = newLine;
        _options = options;
        _added = new AppendBuffer(encoding);
        Snapshot = new TextSnapshot(null, encoding);
    }

    public string? FilePath { get; private set; }
    public DocumentEncoding Encoding { get; }

    /// <summary>The line ending used for new lines, taken from the first one in the file.</summary>
    public string NewLine { get; }

    public TextSnapshot Snapshot { get; private set; }
    public long Length => Snapshot.Length;
    public long LineCount => Snapshot.LineCount;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty => _savedStateLost || !ReferenceEquals(_undo.LastOrDefault(), _savedAt);

    /// <summary>Raised after every change to the content or the saved state.</summary>
    public event EventHandler? Changed;

    public static TextBuffer CreateEmpty(DocumentEncoding? encoding = null, string? newLine = null, BufferOptions? options = null) =>
        new(encoding ?? DocumentEncoding.Utf8, newLine ?? Environment.NewLine, options ?? new BufferOptions());

    public static Task<TextBuffer> OpenAsync(
        string path, BufferOptions? options = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        options ??= new BufferOptions();
        path = Path.GetFullPath(path);

        return Task.Run(() =>
        {
            var target = ResolveLink(path);
            var diskState = ReadDiskState(target);
            var file = MappedFile.OpenAndIndex(target, options, out var encoding, progress, cancellationToken);
            try
            {
                var snapshot = SnapshotOf(file, encoding);
                return new TextBuffer(encoding, DetectNewLine(snapshot), options)
                {
                    _file = file,
                    _diskState = diskState,
                    FilePath = path,
                    Snapshot = snapshot,
                };
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }, cancellationToken);
    }

    /// <summary>The path a symbolic link leads to. File sizes and dates are otherwise those of the link itself.</summary>
    private static string ResolveLink(string path) =>
        new FileInfo(path).LinkTarget is null ? path : File.ResolveLinkTarget(path, returnFinalTarget: true)!.FullName;

    /// <summary>Does not read the file, which may be locked for a moment just after a save.</summary>
    internal static TextSnapshot SnapshotOf(MappedFile file, DocumentEncoding encoding)
    {
        long preamble = encoding.Preamble.Length;
        return new TextSnapshot(Piece.Create(file, preamble, file.Length - preamble, file.TotalNewlines), encoding);
    }

    private static string DetectNewLine(TextSnapshot snapshot)
    {
        if (snapshot.LineCount == 1)
            return Environment.NewLine;
        var ending = snapshot.GetLineStart(1) - snapshot.GetLineEnd(0);
        return ending == snapshot.Encoding.UnitSize ? "\n" : "\r\n";
    }

    /// <summary>
    /// Replaces a byte range with text and returns the offset after it. Line endings in the text are
    /// converted to the document's. Typing passes <paramref name="extendLastEdit"/> to undo as one step.
    /// </summary>
    public long Replace(long offset, long length, string text, bool extendLastEdit = false)
    {
        ThrowIfBusy();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + length, Length);

        var inserted = Store(text);
        if (length == 0 && inserted is null)
            return offset;

        var (before, rest) = Piece.Split(Snapshot.Root, offset);
        var (removed, after) = Piece.Split(rest, length);
        var root = Piece.Join(Piece.Join(before, inserted), after);

        var last = _undo.LastOrDefault();
        var isPlainInsert = removed is null;
        if (extendLastEdit && isPlainInsert && _canExtendLastEdit && last is not null
            && last.Offset + Piece.LengthOf(last.Inserted) == offset)
        {
            _undo[^1] = last with { Inserted = Piece.Join(last.Inserted, inserted) };
            _redo.Clear();
        }
        else
        {
            Record(new Edit(offset, removed, inserted));
        }

        _canExtendLastEdit = extendLastEdit;
        SetRoot(root);
        return offset + Piece.LengthOf(inserted);
    }

    /// <summary>Undoes the last edit and returns the offset to put the caret at.</summary>
    public long? Undo() => Step(_undo, _redo, undo: true);

    /// <summary>Repeats the last undone edit and returns the offset to put the caret at.</summary>
    public long? Redo() => Step(_redo, _undo, undo: false);

    private long? Step(List<Edit> from, List<Edit> to, bool undo)
    {
        ThrowIfBusy();
        if (from.Count == 0)
            return null;

        var edit = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(edit);
        _canExtendLastEdit = false;

        var (current, replacement) = undo ? (edit.Inserted, edit.Removed) : (edit.Removed, edit.Inserted);
        var (before, rest) = Piece.Split(Snapshot.Root, edit.Offset);
        var (_, after) = Piece.Split(rest, Piece.LengthOf(current));
        SetRoot(Piece.Join(Piece.Join(before, replacement), after));
        return edit.Offset + Piece.LengthOf(replacement);
    }

    /// <summary>Replaces every match as one undoable step and returns how many there were.</summary>
    public async Task<long> ReplaceAllAsync(
        SearchQuery query, string replacement, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ThrowIfBusy();
        _busy = true;
        try
        {
            var snapshot = Snapshot;
            var (root, count) = await Task.Run(() => BuildReplacement(snapshot, query, replacement, progress, cancellationToken), cancellationToken);
            if (count > 0)
            {
                Record(new Edit(0, snapshot.Root, root));
                _canExtendLastEdit = false;
                SetRoot(root);
            }
            return count;
        }
        finally
        {
            _busy = false;
        }
    }

    private (Piece? Root, long Count) BuildReplacement(
        TextSnapshot snapshot, SearchQuery query, string replacement, IProgress<double>? progress, CancellationToken token)
    {
        // Plain replacements are all the same text, so it is stored once and shared.
        var shared = query.UseRegex ? null : Store(replacement);
        Piece? result = null;
        var rest = snapshot.Root;
        long consumed = 0, count = 0;

        foreach (var match in SearchEngine.Find(snapshot, query, query.UseRegex ? replacement : null, progress, token))
        {
            var (gap, fromMatch) = Piece.Split(rest, match.Offset - consumed);
            rest = Piece.Split(fromMatch, match.Length).Right;
            consumed = match.Offset + match.Length;

            var piece = query.UseRegex
                ? Store(match.Replacement!)
                : shared is null ? null : Piece.Create(shared.Source, shared.Start, shared.Length);
            result = Piece.Merge(Piece.Merge(result, gap), piece);
            count++;
        }

        return (Piece.Merge(result, rest), count);
    }

    private Piece? Store(string text)
    {
        if (text.Length == 0)
            return null;
        if (!Encoding.CanEncode(text))
            throw new NotSupportedException($"This file is {Encoding.Name}, which cannot store some of these characters.");

        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (NewLine != "\n")
            text = text.Replace("\n", NewLine);
        var bytes = Encoding.Encoding.GetBytes(text);
        return Piece.Create(_added, _added.Append(bytes), bytes.Length);
    }

    private void Record(Edit edit)
    {
        // Once the saved state is only reachable through redo, a new edit makes it unreachable.
        if (_savedAt is not null && _redo.Exists(e => ReferenceEquals(e, _savedAt)))
            _savedStateLost = true;
        _undo.Add(edit);
        _redo.Clear();
    }

    private void SetRoot(Piece? root)
    {
        Snapshot = new TextSnapshot(root, Encoding);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ThrowIfBusy()
    {
        if (_busy)
            throw new InvalidOperationException("Wait for the current save or replace to finish.");
    }

    /// <summary>True if another program changed the file since it was opened or saved.</summary>
    public bool HasChangedOnDisk()
    {
        try
        {
            return FilePath is not null && File.Exists(FilePath) && ReadDiskState(ResolveLink(FilePath)) != _diskState;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // saving will report what is wrong
        }
    }

    private static (long, DateTime) ReadDiskState(string path)
    {
        var info = new FileInfo(path);
        return (info.Length, info.LastWriteTimeUtc);
    }

    /// <summary>
    /// Writes the document to a temporary file next to the target and then swaps it in, so a failed
    /// save leaves the old file as it was. Where swapping is not possible the finished file is copied over
    /// the target, and kept if that fails. Edits are refused until this finishes.
    /// </summary>
    public async Task SaveAsync(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ThrowIfBusy();
        path = Path.GetFullPath(path);
        var target = ResolveLink(path);
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");

        _busy = true;
        try
        {
            var snapshot = Snapshot;
            var (index, diskState, canSwap) = await Task.Run(() =>
            {
                var isReplacing = File.Exists(target);
                var keepsOwner = true;
                NewlineIndex written;
                try
                {
                    written = Write(snapshot, temporary, isReplacing, progress, cancellationToken);
                }
                catch (UnauthorizedAccessException) when (isReplacing)
                {
                    // The file may be writable although its folder is not. Check before writing it all again.
                    TryDelete(temporary);
                    OpenForOverwriting(target).Dispose();
                    temporary = Path.Combine(Path.GetTempPath(), Path.GetFileName(temporary));
                    written = Write(snapshot, temporary, isReplacing, progress, cancellationToken);
                    return (written, ReadDiskState(temporary), false);
                }

                if (!OperatingSystem.IsWindows() && isReplacing)
                {
                    keepsOwner = UnixOwner.TryCopy(target, temporary);
                    if (keepsOwner)
                        File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
                }
                return (written, ReadDiskState(temporary), keepsOwner);
            }, cancellationToken);

            var (undo, redo) = await Task.Run(CopyHistoryToMemory, cancellationToken);

            if (canSwap)
            {
                // Windows will not replace a file while it is mapped.
                _file?.Release();
                try
                {
                    MoveIntoPlace(temporary, target);
                }
                catch
                {
                    _file?.TryReopen();
                    throw;
                }
            }
            else
            {
                diskState = await OverwriteAsync(temporary, target, diskState, index, undo, redo);
            }

            // From here on the document is the new file, even if another program keeps it locked for now.
            var oldRecoveryFile = _recoveryFile;
            _recoveryFile = null;
            _savedStateLost = false;
            _diskState = diskState;
            FilePath = path;
            _savedAt = undo.LastOrDefault();
            SwitchTo(target, diskState.Item1, index, undo, redo);
            if (oldRecoveryFile is not null)
                TryDelete(oldRecoveryFile);
        }
        finally
        {
            _busy = false;
            if (temporary != _recoveryFile)
                TryDelete(temporary);
        }
    }

    /// <summary>
    /// Copies the finished temporary file over the target, for when swapping would change the owner or is
    /// not allowed. The document uses the temporary file meanwhile, so a failure half way loses nothing.
    /// </summary>
    private async Task<(long, DateTime)> OverwriteAsync(
        string temporary, string target, (long Length, DateTime) written, NewlineIndex index, List<Edit> undo, List<Edit> redo)
    {
        // Opened first: if this is refused, nothing has changed yet.
        await using (var output = OpenForOverwriting(target))
        {
            var oldRecoveryFile = _recoveryFile;
            _recoveryFile = temporary;
            _savedStateLost = true;
            SwitchTo(temporary, written.Length, index, undo, redo);
            if (oldRecoveryFile is not null)
                TryDelete(oldRecoveryFile);
            try
            {
                await Task.Run(() =>
                {
                    using var input = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                    input.CopyTo(output, 1024 * 1024);
                    output.SetLength(written.Length);
                    output.Flush(flushToDisk: true);
                });
            }
            catch (Exception ex)
            {
                throw new IOException($"{target} may be incomplete: {ex.Message} The complete text is in {temporary}.", ex);
            }
        }
        return ReadDiskState(target);
    }

    private static FileStream OpenForOverwriting(string path) =>
        new(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1);

    /// <summary>Makes a file that was just written the source of the document. The text stays the same.</summary>
    private void SwitchTo(string path, long length, NewlineIndex index, List<Edit> undo, List<Edit> redo)
    {
        var old = _file;
        _file = MappedFile.OpenSaved(path, length, index, _options);
        old?.Release();
        _undo.Clear();
        _undo.AddRange(undo);
        _redo.Clear();
        _redo.AddRange(redo);
        _canExtendLastEdit = false;
        SetRoot(SnapshotOf(_file, Encoding).Root);
    }

    private static NewlineIndex Write(
        TextSnapshot snapshot, string path, bool isPrivate, IProgress<double>? progress, CancellationToken token)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 1 };
        if (isPrivate && !OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; // the real mode is set once it is complete

        var index = new NewlineIndex(snapshot.Encoding);
        using var stream = new FileStream(path, options);
        stream.Write(snapshot.Encoding.Preamble);
        index.Append(snapshot.Encoding.Preamble);

        var buffer = new byte[1024 * 1024];
        for (long offset = 0; offset < snapshot.Length;)
        {
            token.ThrowIfCancellationRequested();
            var chunk = buffer.AsSpan(0, (int)Math.Min(buffer.Length, snapshot.Length - offset));
            snapshot.Read(offset, chunk);
            stream.Write(chunk);
            index.Append(chunk);
            offset += chunk.Length;
            progress?.Report(offset * 100.0 / snapshot.Length);
        }

        stream.Flush(flushToDisk: true);
        return index;
    }

    /// <summary>
    /// The history points into the file that is about to be replaced. Copies what it needs to memory,
    /// newest first, and drops older steps once the limit is reached.
    /// </summary>
    private (List<Edit> Undo, List<Edit> Redo) CopyHistoryToMemory()
    {
        var budget = MaxUndoBytesKeptOnSave;
        return (CopyStack(_undo), CopyStack(_redo));

        List<Edit> CopyStack(List<Edit> edits)
        {
            var kept = new List<Edit>();
            for (var i = edits.Count - 1; i >= 0; i--)
            {
                var needed = FileBytes(edits[i].Removed) + FileBytes(edits[i].Inserted);
                if (needed > budget)
                    break;
                budget -= needed;
                kept.Add(new Edit(edits[i].Offset, CopyTree(edits[i].Removed), CopyTree(edits[i].Inserted)));
            }
            kept.Reverse();
            return kept;
        }

        static long FileBytes(Piece? tree) => Piece.InOrder(tree).Where(p => p.Source is MappedFile).Sum(p => p.Length);

        Piece? CopyTree(Piece? tree)
        {
            if (FileBytes(tree) == 0)
                return tree;
            Piece? copy = null;
            foreach (var piece in Piece.InOrder(tree))
            {
                var source = piece.Source;
                var start = piece.Start;
                if (source is MappedFile)
                {
                    var bytes = new byte[piece.Length];
                    source.Read(start, bytes);
                    source = _added;
                    start = _added.Append(bytes);
                }
                copy = Piece.Join(copy, Piece.Create(source, start, piece.Length));
            }
            return copy;
        }
    }

    private static void MoveIntoPlace(string temporary, string target)
    {
        if (OperatingSystem.IsWindows() && File.Exists(target))
        {
            try
            {
                File.Replace(temporary, target, null); // keeps permissions and attributes
                return;
            }
            catch (IOException) when (File.Exists(temporary) && File.Exists(target))
            {
                // Some network and removable drives do not support Replace.
            }
        }
        File.Move(temporary, target, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a leftover temporary file; the save itself already succeeded or reported its error.
        }
    }

    public void Dispose() => _file?.Dispose();
}
