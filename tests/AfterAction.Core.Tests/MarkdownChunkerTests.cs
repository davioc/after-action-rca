using AfterAction.Core.Ingest;

namespace AfterAction.Core.Tests;

/// <summary>
/// Chunk-boundary tests for the markdown chunker (Phase 1 deliverable).
/// Pure string fixtures only: no file system, no env (hermetic-tests rule).
/// </summary>
public class MarkdownChunkerTests
{
    [Fact]
    public void Splits_sections_by_headings_with_sequential_ordinals()
    {
        var markdown = """
            # Postmortem: sample incident

            ## Summary

            Something broke.

            ## Impact

            Customers noticed.

            ## Resolution

            We fixed it.
            """;

        var chunks = MarkdownChunker.ChunkFile("sample.md", markdown);

        // The H1 title section has no body of its own (just the metadata that
        // feeds Title/Date), so whitespace-only sections are dropped: 3 chunks.
        Assert.Equal(3, chunks.Count);
        Assert.Equal(new[] { 0, 1, 2 }, chunks.Select(c => c.Ordinal));
        Assert.Equal("Summary", chunks[0].Heading);
        Assert.Equal("Impact", chunks[1].Heading);
        Assert.Equal("Resolution", chunks[2].Heading);
        Assert.Equal("We fixed it.", chunks[2].Content);
        Assert.All(chunks, chunk => Assert.Equal("Postmortem: sample incident", chunk.Title));
    }

    [Fact]
    public void Title_comes_from_the_first_h1()
    {
        var markdown = """
            # Real Title Here

            ## Summary

            Body text.
            """;

        var chunks = MarkdownChunker.ChunkFile("whatever.md", markdown);

        Assert.All(chunks, chunk => Assert.Equal("Real Title Here", chunk.Title));
    }

    [Fact]
    public void Title_falls_back_to_file_name_when_there_is_no_h1()
    {
        var chunks = MarkdownChunker.ChunkFile("2026-04-17-checkout-db-pool-exhaustion.md", """
            ## Summary

            Body text.
            """);

        Assert.All(chunks, chunk => Assert.Equal("2026-04-17-checkout-db-pool-exhaustion", chunk.Title));
    }

    [Fact]
    public void Date_comes_from_the_metadata_line()
    {
        var chunks = MarkdownChunker.ChunkFile("notes.md", """
            # Incident

            **Date:** 2026-04-17
            **Severity:** SEV-1

            ## Summary

            Body text.
            """);

        Assert.All(chunks, chunk => Assert.Equal("2026-04-17", chunk.Date));
    }

    [Fact]
    public void Date_falls_back_to_the_file_name_prefix()
    {
        var chunks = MarkdownChunker.ChunkFile("2026-06-02-payments.md", """
            ## Summary

            Body text.
            """);

        Assert.All(chunks, chunk => Assert.Equal("2026-06-02", chunk.Date));
    }

    [Fact]
    public void Date_is_null_when_neither_metadata_nor_file_name_provides_it()
    {
        var chunks = MarkdownChunker.ChunkFile("untitled-notes.md", """
            ## Summary

            Body text.
            """);

        Assert.All(chunks, chunk => Assert.Null(chunk.Date));
    }

    [Fact]
    public void Preamble_before_the_first_heading_is_dropped()
    {
        var chunks = MarkdownChunker.ChunkFile("sample.md", """
            Draft preamble that should not become a chunk.
            Another preamble line.

            # Title

            Body text.
            """);

        var chunk = Assert.Single(chunks);
        Assert.Equal("Title", chunk.Heading);
        Assert.Equal("Body text.", chunk.Content);
    }

    [Fact]
    public void Empty_sections_are_skipped()
    {
        var chunks = MarkdownChunker.ChunkFile("sample.md", """
            # Title

            ## Empty One

            ## Empty Two

            ## Has Content

            Body text.
            """);

        var chunk = Assert.Single(chunks);
        Assert.Equal("Has Content", chunk.Heading);
        Assert.Equal(0, chunk.Ordinal);
    }

    [Fact]
    public void Headings_inside_code_fences_are_not_section_boundaries()
    {
        var markdown = """
            ## Query examples

            Run this:

            ```sql
            -- ## Not a heading, inside a fence
            SELECT 1;
            ```

            ## Next section

            More body.
            """;

        var chunks = MarkdownChunker.ChunkFile("sample.md", markdown);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("Query examples", chunks[0].Heading);
        Assert.Contains("```sql", chunks[0].Content);
        Assert.Equal("Next section", chunks[1].Heading);
    }

    [Fact]
    public void Crlf_line_endings_produce_the_same_chunks_as_lf()
    {
        const string lf = "# Title\n\n## Summary\n\nBody text.\n";
        var crlf = lf.Replace("\n", "\r\n");

        var lfChunks = MarkdownChunker.ChunkFile("sample.md", lf);
        var crlfChunks = MarkdownChunker.ChunkFile("sample.md", crlf);

        Assert.Equal(lfChunks, crlfChunks);
    }
}