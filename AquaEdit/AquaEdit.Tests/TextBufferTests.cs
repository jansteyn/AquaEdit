using System.Text;
using AquaEdit.Core;

namespace AquaEdit.Tests;

public sealed class TextBufferTests : IDisposable
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private static readonly BufferOptions Tiny = new(MaxWindows: 2, WindowSizeMegabytes: 1);

    private readonly string _folder = Directory.CreateTempSubdirectory("aquaedit-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(byte[] content, string name = "file.txt")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string Write(string content) => Write(Encoding.UTF8.GetBytes(content));

    private static string All(TextBuffer buffer) => buffer.Snapshot.GetText(0, buffer.Length);

    [Fact]
    public async Task Every_line_reads_back_across_evicted_windows()
    {
        const int count = 200_000;
        var path = Write(string.Concat(Enumerable.Range(0, count).Select(i => $"line {i:D8} abcdé\n")));
        using var buffer = await TextBuffer.OpenAsync(path, Tiny, cancellationToken: Token);

        Assert.Equal(count + 1, buffer.LineCount);
        for (var i = 0; i < count; i++)
            Assert.Equal($"line {i:D8} abcdé", buffer.Snapshot.GetLine(i).Text);
        Assert.Equal("", buffer.Snapshot.GetLine(count).Text);
    }

    [Fact]
    public async Task Parallel_reads_are_consistent_while_windows_are_evicted()
    {
        const int count = 200_000;
        var path = Write(string.Concat(Enumerable.Range(0, count).Select(i => $"line {i:D8} abcdefgh\n")));
        using var buffer = await TextBuffer.OpenAsync(path, new BufferOptions(1, 1), cancellationToken: Token);
        var snapshot = buffer.Snapshot;

        Parallel.For(0, 20_000, i =>
        {
            var line = i * 7919L % count;
            Assert.Equal($"line {line:D8} abcdefgh", snapshot.GetLine(line).Text);
        });
    }

    [Fact]
    public async Task Empty_file_opens_edits_and_saves()
    {
        var path = Write([]);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        Assert.Equal(1, buffer.LineCount);
        buffer.Replace(0, 0, "hi");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal("hi"u8.ToArray(), File.ReadAllBytes(path));
        buffer.Replace(0, 2, "");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Empty(File.ReadAllBytes(path));
        Assert.Equal(1, buffer.LineCount);
    }

    public static TheoryData<byte[], string> Files => new()
    {
        { "a\nb\n"u8.ToArray(), "UTF-8" },
        { "a\r\nb\r\n\r\nno newline at end"u8.ToArray(), "UTF-8" },
        { [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n', 0xC3, 0xA9], "UTF-8 with BOM" },
        { [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("a\r\nĊ\n😀b")], "UTF-16 LE" },
        { [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("a\r\nĊ\n😀b")], "UTF-16 BE" },
        { [(byte)'c', 0xE9, (byte)'\n', 0xFF, 0x80], "ISO-8859-1" },
        { [0xFF, 0xFE, (byte)'a'], "ISO-8859-1" },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Saving_keeps_encoding_and_line_endings_byte_for_byte(byte[] content, string encoding)
    {
        var path = Write(content);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        Assert.Equal(encoding, buffer.Encoding.Name);

        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal(content, File.ReadAllBytes(path));

        buffer.Replace(0, 0, "x");
        buffer.Undo();
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Invalid_bytes_past_the_detection_sample_survive_an_edit()
    {
        byte[] content = [.. Encoding.ASCII.GetBytes(new string('a', 70_000) + "\n"), 0xFF, (byte)'b', (byte)'c'];
        var path = Write(content);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        Assert.Equal("UTF-8", buffer.Encoding.Name);
        var offset = buffer.Snapshot.GetOffset(new TextPosition(1, 2));
        buffer.Replace(offset, 0, "é");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal([.. content[..^1], 0xC3, 0xA9, (byte)'c'], File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Line_numbers_follow_edits_and_new_lines_match_the_file()
    {
        var path = Write("one\r\ntwo\r\nthree");
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        var end = buffer.Replace(buffer.Snapshot.GetOffset(new TextPosition(1, 1)), 1, "X\nY\r\nZ");

        Assert.Equal("one\r\ntX\r\nY\r\nZo\r\nthree", All(buffer));
        Assert.Equal(5, buffer.LineCount);
        Assert.Equal(new TextPosition(3, 1), buffer.Snapshot.GetPosition(end));
        Assert.Equal("Zo", buffer.Snapshot.GetLine(3).Text);
    }

    [Fact]
    public async Task Random_edits_match_a_plain_string_through_undo_redo_and_saves()
    {
        var random = new Random(1234);
        var model = string.Concat(Enumerable.Range(0, 5_000).Select(i => $"row {i}\n"));
        var path = Write(model);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        var history = new List<string> { model };

        for (var i = 0; i < 600; i++)
        {
            var offset = random.Next(model.Length + 1);
            var length = Math.Min(random.Next(20), model.Length - offset);
            var text = random.Next(3) == 0 ? "" : $"<{i}\n>";
            if (length == 0 && text == "")
                continue;
            model = model.Remove(offset, length).Insert(offset, text);
            buffer.Replace(offset, length, text);
            history.Add(model);
            if (i % 200 == 199)
                await buffer.SaveAsync(path, cancellationToken: Token);
        }

        Assert.Equal(model, All(buffer));
        var lines = model.Split('\n');
        Assert.Equal(lines.Length, buffer.LineCount);
        for (var i = 0; i < lines.Length; i++)
            Assert.Equal(lines[i], buffer.Snapshot.GetLine(i).Text);

        for (var i = history.Count - 2; i >= 0; i--)
        {
            Assert.NotNull(buffer.Undo());
            Assert.Equal(history[i], All(buffer));
        }
        Assert.False(buffer.CanUndo);
        while (buffer.CanRedo)
            buffer.Redo();
        Assert.Equal(model, All(buffer));
    }

    [Fact]
    public void Typing_undoes_as_one_step_and_tracks_unsaved_changes()
    {
        using var buffer = TextBuffer.CreateEmpty(newLine: "\n");
        long at = 0;
        foreach (var c in "hello")
            at = buffer.Replace(at, 0, c.ToString(), extendLastEdit: true);
        Assert.True(buffer.IsDirty);
        Assert.Equal(0, buffer.Undo());
        Assert.False(buffer.IsDirty);
        Assert.Equal(5, buffer.Redo());
        Assert.Equal("hello", All(buffer));
    }

    [Fact]
    public async Task Undoing_past_a_save_and_editing_stays_dirty()
    {
        var path = Write("abc");
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        buffer.Replace(0, 1, "x");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.False(buffer.IsDirty);
        buffer.Undo();
        Assert.Equal("abc", All(buffer));
        Assert.True(buffer.IsDirty);
        buffer.Replace(0, 0, "y");
        Assert.True(buffer.IsDirty);
        buffer.Undo();
        Assert.True(buffer.IsDirty);
    }

    [Fact]
    public async Task Failed_save_leaves_file_and_document_usable()
    {
        var path = Write("abc\n");
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        buffer.Replace(0, 0, "x");
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "taken")).FullName;

        await Assert.ThrowsAnyAsync<Exception>(() => buffer.SaveAsync(folder, cancellationToken: Token));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => buffer.SaveAsync(path, cancellationToken: cancelled.Token));

        Assert.Equal("abc\n", File.ReadAllText(path));
        Assert.Equal("xabc\n", All(buffer));
        Assert.True(buffer.IsDirty);
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Failed_save_after_a_successful_one_leaves_the_document_usable()
    {
        var path = Write("one\ntwo\n");
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "folder")).FullName;
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        buffer.Replace(0, 0, "a");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.False(buffer.HasChangedOnDisk());

        // A folder cannot be replaced by a file, so this fails at the swap.
        await Assert.ThrowsAnyAsync<Exception>(() => buffer.SaveAsync(folder, cancellationToken: Token));
        Assert.Equal("aone\ntwo\n", All(buffer));
        Assert.Equal(path, buffer.FilePath);
        Assert.Single(Directory.GetFiles(_folder));

        buffer.Replace(0, 1, "b");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal("bone\ntwo\n", File.ReadAllText(path));
        buffer.Undo();
        buffer.Undo();
        Assert.Equal("one\ntwo\n", All(buffer));
    }

    [Fact]
    public async Task Saving_replaces_the_file_in_place_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has File.Replace semantics");
        var path = Write("one\n");
        var created = new DateTime(2001, 2, 3, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(path, created);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        buffer.Replace(0, 0, "a");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal(created, File.GetCreationTimeUtc(path)); // a plain move would lose this and the permissions
    }

    [Fact]
    public void Mapping_recovers_when_the_file_becomes_available_again()
    {
        var path = Write("hello");
        using var file = MappedFile.OpenAndIndex(path, Tiny, out _, null, Token);
        file.Release();
        File.Move(path, path + ".away");
        Assert.False(file.TryReopen());
        Assert.ThrowsAny<IOException>(() => file.Read(0, new byte[5]));

        File.Move(path + ".away", path);
        var bytes = new byte[5];
        file.Read(0, bytes);
        Assert.Equal("hello", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Saved_file_that_is_briefly_unavailable_can_be_read_later()
    {
        var path = Path.Combine(_folder, "file.txt");
        var index = new NewlineIndex(DocumentEncoding.Utf8);
        index.Append("one\ntwo\n"u8);

        using var missing = MappedFile.OpenSaved(path + ".later", 8, index, Tiny);
        Assert.ThrowsAny<IOException>(() => missing.Read(0, new byte[8]));
        File.WriteAllText(path + ".later", "short");
        Assert.ThrowsAny<IOException>(() => missing.Read(0, new byte[8]));
        File.WriteAllText(path + ".later", "one\ntwo\n");
        var bytes = new byte[8];
        missing.Read(0, bytes);
        Assert.Equal("one\ntwo\n", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Opening_and_saving_through_a_link_uses_the_real_file()
    {
        var path = Write(string.Concat(Enumerable.Repeat("some text\n", 500)));
        var link = Path.Combine(_folder, "link.txt");
        try
        {
            File.CreateSymbolicLink(link, path);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Creating links needs a Windows privilege");
        }

        using var buffer = await TextBuffer.OpenAsync(link, cancellationToken: Token);
        Assert.Equal(5000, buffer.Length);
        Assert.False(buffer.HasChangedOnDisk());
        buffer.Replace(0, 0, "x");
        await buffer.SaveAsync(link, cancellationToken: Token);
        Assert.False(buffer.HasChangedOnDisk());
        Assert.Equal(5001, new FileInfo(path).Length);
        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Equal(link, buffer.FilePath);
    }

    [Fact]
    public async Task Save_to_a_link_that_loops_leaves_the_document_editable()
    {
        var link = Path.Combine(_folder, "a");
        try
        {
            File.CreateSymbolicLink(link, Path.Combine(_folder, "b"));
            File.CreateSymbolicLink(Path.Combine(_folder, "b"), link);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Creating links needs a Windows privilege");
        }

        using var buffer = TextBuffer.CreateEmpty();
        await Assert.ThrowsAnyAsync<IOException>(() => buffer.SaveAsync(link, cancellationToken: Token));
        buffer.Replace(0, 0, "still editable");
        await buffer.SaveAsync(Path.Combine(_folder, "c"), cancellationToken: Token);
        Assert.False(buffer.IsDirty);
    }

    [Fact]
    public void Switching_to_a_locked_file_with_a_byte_order_mark_does_not_read_it()
    {
        var index = new NewlineIndex(DocumentEncoding.Utf8Bom);
        index.Append([0xEF, 0xBB, 0xBF, .. "a\nb\n"u8]);
        using var missing = MappedFile.OpenSaved(Path.Combine(_folder, "missing"), 7, index, Tiny);
        var snapshot = TextBuffer.SnapshotOf(missing, DocumentEncoding.Utf8Bom);
        Assert.Equal(3, snapshot.LineCount);
        Assert.Equal(4, snapshot.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_succeeds_when_the_new_file_cannot_be_read_yet(bool byteOrderMark)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs Unix permissions");
        if (OperatingSystem.IsWindows())
            return;

        // A file one may only write cannot be opened again after the swap.
        var path = Write([.. byteOrderMark ? new byte[] { 0xEF, 0xBB, 0xBF } : [], .. "one\ntwo"u8]);
        var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        using var editor = new AquaEdit.UI.Avalonia.ViewModels.EditorViewModel(buffer);
        editor.MoveTo(new TextPosition(1, 3));
        editor.Insert("!");
        File.SetUnixFileMode(path, UnixFileMode.UserWrite);
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.False(editor.IsDirty);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => All(buffer));

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.Equal("one\ntwo!", All(buffer));
        Assert.Equal(new TextPosition(1, 4), editor.Caret);
    }

    [Fact]
    public async Task Temporary_file_of_a_private_file_is_private()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs Unix permissions");
        if (OperatingSystem.IsWindows())
            return;

        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var path = Write("secret");
        File.SetUnixFileMode(path, Private);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        buffer.Replace(0, 0, "x");
        var modes = new List<UnixFileMode>();
#pragma warning disable CA1416 // the test has returned on Windows
        var progress = new Immediate(() => modes.AddRange(Directory.GetFiles(_folder, ".*.tmp").Select(File.GetUnixFileMode)));
#pragma warning restore CA1416
        await buffer.SaveAsync(path, progress, Token);
        Assert.Equal([Private], modes);
        Assert.Equal(Private, File.GetUnixFileMode(path));
    }

    private sealed class Immediate(Action action) : IProgress<double>
    {
        public void Report(double value) => action();
    }

    [Fact]
    public async Task File_in_a_folder_that_is_not_writable_can_be_saved()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs Unix permissions");
        if (OperatingSystem.IsWindows())
            return;

        var folder = Directory.CreateDirectory(Path.Combine(_folder, "fixed")).FullName;
        var path = Path.Combine(folder, "file.txt");
        File.WriteAllText(path, "one\ntwo\nthree\n");
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
            buffer.Replace(4, 10, ""); // shorter than before
            await buffer.SaveAsync(path, cancellationToken: Token);
            Assert.Equal("one\n", File.ReadAllText(path));
            Assert.False(buffer.IsDirty);
            Assert.False(buffer.HasChangedOnDisk());
            Assert.Equal("one\n", All(buffer));
            buffer.Undo();
            Assert.Equal("one\ntwo\nthree\n", All(buffer));
            Assert.Empty(Directory.GetFiles(Path.GetTempPath(), ".file.txt.*.tmp"));

            // Not writable either: nothing changes and the document stays usable.
            File.SetUnixFileMode(path, UnixFileMode.UserRead);
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => buffer.SaveAsync(path, cancellationToken: Token));
            Assert.Equal("one\n", File.ReadAllText(path));
            Assert.Equal("one\ntwo\nthree\n", All(buffer));
            Assert.True(buffer.IsDirty);
            Assert.Empty(Directory.GetFiles(Path.GetTempPath(), ".file.txt.*.tmp"));
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task File_in_a_folder_that_refuses_new_files_can_be_saved_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows permissions");
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "fixed")).FullName;
        var path = Path.Combine(folder, "file.txt");
        File.WriteAllText(path, "one\ntwo\nthree\n");
        Run("/deny", "*S-1-1-0:(WD)"); // nobody may create files
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(folder, "new"), ""));
            using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
            buffer.Replace(4, 10, "");
            await buffer.SaveAsync(path, cancellationToken: Token);
            Assert.Equal("one\n", File.ReadAllText(path));
            Assert.False(buffer.IsDirty);
            Assert.False(buffer.HasChangedOnDisk());
            buffer.Undo();
            Assert.Equal("one\ntwo\nthree\n", All(buffer));
            Assert.Empty(Directory.GetFiles(Path.GetTempPath(), ".file.txt.*.tmp"));
        }
        finally
        {
            Run("/remove:d", "*S-1-1-0");
        }

        void Run(params string[] arguments)
        {
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("icacls", [folder, .. arguments]) { RedirectStandardOutput = true })!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
    }

    [Fact]
    public async Task Saving_as_root_keeps_the_owner()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "Needs root");
        var path = Write("text");
        Run("chown", "1234:2345", path);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        buffer.Replace(0, 0, "x");
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal("xtext", File.ReadAllText(path));
        Assert.StartsWith("1234 2345", Run("stat", OperatingSystem.IsMacOS() ? "-f%u %g" : "-c%u %g", path));

        static string Run(string program, params string[] arguments)
        {
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
            return output;
        }
    }

    [Fact]
    public async Task Save_as_moves_the_document_to_the_new_file()
    {
        var path = Write("abc");
        var other = Path.Combine(_folder, "other.txt");
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        buffer.Replace(3, 0, "d");
        await buffer.SaveAsync(other, cancellationToken: Token);
        Assert.Equal(other, buffer.FilePath);
        Assert.Equal("abc", File.ReadAllText(path));
        Assert.Equal("abcd", File.ReadAllText(other));
        Assert.False(buffer.HasChangedOnDisk());
        File.Delete(path); // no longer mapped
    }

    [Fact]
    public async Task Text_the_encoding_cannot_store_is_refused()
    {
        var path = Write([0xE9, (byte)'\n']);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        Assert.Throws<NotSupportedException>(() => buffer.Replace(0, 0, "€"));
        Assert.False(buffer.IsDirty);
    }

    [Fact]
    public async Task Very_long_line_is_cut_for_display_but_kept_on_save()
    {
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("é", 400_000)) + "\nend");
        var path = Write(content);
        using var buffer = await TextBuffer.OpenAsync(path, cancellationToken: Token);
        var line = buffer.Snapshot.GetLine(0);
        Assert.True(line.IsTruncated);
        Assert.Equal(TextSnapshot.MaxLineBytes / 2, line.Text.Length);
        Assert.Equal("end", buffer.Snapshot.GetLine(1).Text);
        await buffer.SaveAsync(path, cancellationToken: Token);
        Assert.Equal(content, File.ReadAllBytes(path));
    }
}
