using AfterAction.Core.Ingest;

namespace AfterAction.Core.Tests;

/// <summary>
/// SQLite store behavior: persistence, idempotent re-ingest, and ordering.
/// Every test uses a temp database file (hermetic-tests rule).
/// </summary>
public class SqliteSectionStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    [Fact]
    public void ReplaceFileSections_persists_chunks_and_reads_them_back()
    {
        using var store = new SqliteSectionStore(_temp.Combine("sections.db"));
        var chunks = new[]
        {
            new SectionChunk("a.md", "Title A", "Summary", 0, "2026-04-17", "Body A."),
            new SectionChunk("a.md", "Title A", "Impact", 1, "2026-04-17", "Body B."),
        };

        store.ReplaceFileSections("a.md", chunks);

        var stored = store.All();
        Assert.Equal(2, stored.Count);
        Assert.Equal("Summary", stored[0].Heading);
        Assert.Equal("Impact", stored[1].Heading);
        Assert.Equal("2026-04-17", stored[0].Date);
    }

    [Fact]
    public void Reingesting_a_file_replaces_its_sections_without_duplicating()
    {
        using var store = new SqliteSectionStore(_temp.Combine("sections.db"));
        store.ReplaceFileSections("a.md", new[]
        {
            new SectionChunk("a.md", "Title A", "Old Section", 0, null, "Old body."),
        });

        store.ReplaceFileSections("a.md", new[]
        {
            new SectionChunk("a.md", "Title A", "New Section", 0, null, "New body."),
        });

        var stored = store.All();
        var chunk = Assert.Single(stored);
        Assert.Equal("New Section", chunk.Heading);
        Assert.Equal(1, store.Count());
    }

    [Fact]
    public void All_returns_sections_ordered_by_path_then_ordinal()
    {
        using var store = new SqliteSectionStore(_temp.Combine("sections.db"));
        store.ReplaceFileSections("b.md", new[]
        {
            new SectionChunk("b.md", "Title B", "B1", 0, null, "Body."),
        });
        store.ReplaceFileSections("a.md", new[]
        {
            new SectionChunk("a.md", "Title A", "A1", 0, null, "Body."),
            new SectionChunk("a.md", "Title A", "A2", 1, null, "Body."),
        });

        var stored = store.All();

        Assert.Equal(new[] { "a.md/A1", "a.md/A2", "b.md/B1" }, stored.Select(c => $"{c.FilePath}/{c.Heading}"));
    }

    [Fact]
    public void Null_date_round_trips_as_null()
    {
        using var store = new SqliteSectionStore(_temp.Combine("sections.db"));
        store.ReplaceFileSections("a.md", new[]
        {
            new SectionChunk("a.md", "Title A", "Summary", 0, null, "Body."),
        });

        Assert.Null(store.All()[0].Date);
    }

    public void Dispose() => _temp.Dispose();
}