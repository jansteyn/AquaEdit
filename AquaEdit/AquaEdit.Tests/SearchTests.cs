using AquaEdit.Core;

namespace AquaEdit.Tests;

public class SearchTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static TextBuffer Create(string text, DocumentEncoding? encoding = null)
    {
        var buffer = TextBuffer.CreateEmpty(encoding, "\r\n");
        buffer.Replace(0, 0, text);
        return buffer;
    }

    private static string[] Found(TextBuffer buffer, SearchQuery query) =>
        [.. SearchEngine.Find(buffer.Snapshot, query, cancellationToken: Token)
            .Select(m => $"{buffer.Snapshot.GetPosition(m.Offset).Line}:{buffer.Snapshot.GetText(m.Offset, m.Length)}")];

    [Fact]
    public void Finds_literals_after_multibyte_text()
    {
        foreach (var encoding in new[] { DocumentEncoding.Utf8, DocumentEncoding.Utf16Le, DocumentEncoding.Utf16Be })
        {
            using var buffer = Create("é😀 Foo\nfoo x FOO", encoding);
            Assert.Equal(["0:Foo", "1:foo", "1:FOO"], Found(buffer, new SearchQuery("foo")));
            Assert.Equal(["1:foo"], Found(buffer, new SearchQuery("foo", CaseSensitive: true)));
        }
    }

    [Fact]
    public void Regex_anchors_work_per_line_with_crlf()
    {
        using var buffer = Create("abc1\nabc2\nxabc3");
        Assert.Equal(["0:abc1", "1:abc2"], Found(buffer, new SearchQuery(@"^abc\d$", UseRegex: true)));
    }

    [Fact]
    public void Matches_across_chunk_and_long_line_boundaries_are_found_once()
    {
        // One 40 MB line with a match straddling each 16 MB part.
        var chars = new char[40 * 1024 * 1024];
        Array.Fill(chars, '.');
        foreach (var at in new[] { 0, 16 * 1024 * 1024 - 3, 30_000_000, chars.Length - 6 })
            "needle".CopyTo(0, chars, at, 6);
        using var buffer = Create(new string(chars));
        Assert.Equal(4, SearchEngine.Find(buffer.Snapshot, new SearchQuery("needle"), cancellationToken: Token).Count());
    }

    [Fact]
    public async Task Regex_that_matches_half_an_emoji_treats_it_as_one_character()
    {
        foreach (var encoding in new[] { DocumentEncoding.Utf8, DocumentEncoding.Utf16Le })
        {
            using var buffer = Create("😀aé\nb😀é", encoding);
            var query = new SearchQuery(@"[^\x00-\x7F]", UseRegex: true);
            Assert.Equal(["0:😀", "0:é", "1:😀", "1:é"], Found(buffer, query));
            var first = SearchEngine.Find(buffer.Snapshot, query, cancellationToken: Token).First();
            Assert.Equal("?", SearchEngine.GetReplacement(buffer.Snapshot, query, first, "?"));

            // Matches only the second half.
            Assert.Equal(["0:😀", "1:😀"], Found(buffer, new SearchQuery(@"\uDE00", UseRegex: true)));
            Assert.Equal(4, await buffer.ReplaceAllAsync(query, "?", cancellationToken: Token));
            Assert.Equal("?a?\r\nb??", buffer.Snapshot.GetText(0, buffer.Length));
        }
    }

    [Fact]
    public async Task Last_matches_before_an_offset_are_found()
    {
        using var buffer = Create("a a a a a");
        var results = await SearchEngine.FindLastAsync(buffer.Snapshot, new SearchQuery("a"), 2, 6, cancellationToken: Token);
        Assert.Equal([2L, 4L], results.Matches.Select(m => m.Offset));
        Assert.True(results.IsCapped);
    }

    [Fact]
    public async Task Results_are_capped()
    {
        using var buffer = Create(new string('a', 100));
        var results = await SearchEngine.FindAllAsync(buffer.Snapshot, new SearchQuery("a"), 10, cancellationToken: Token);
        Assert.True(results.IsCapped);
        Assert.Equal(10, results.Matches.Count);
    }

    [Fact]
    public async Task Replace_all_is_one_undo_step()
    {
        var text = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"key{i}=é\r\n"));
        using var buffer = Create(text);

        Assert.Equal(20_000, await buffer.ReplaceAllAsync(new SearchQuery("é"), "value", cancellationToken: Token));
        Assert.Equal(text.Replace("é", "value"), buffer.Snapshot.GetText(0, buffer.Length));
        Assert.Equal("key777=value", buffer.Snapshot.GetLine(777).Text);

        Assert.Equal(20_000, await buffer.ReplaceAllAsync(new SearchQuery(@"^key(\d+)=(\w+)$", UseRegex: true), "$2:$1", cancellationToken: Token));
        Assert.Equal("value:777", buffer.Snapshot.GetLine(777).Text);

        buffer.Undo();
        buffer.Undo();
        Assert.Equal(text, buffer.Snapshot.GetText(0, buffer.Length));
    }
}
