using AfterAction.Core.Ingest;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace AfterAction.Core.Tests;

/// <summary>
/// Integration coverage for <see cref="SqlServerSectionStore"/> against a real
/// Azure SQL Database free-tier server. Gated behind the
/// AFTERACTION_SQL_TEST_CONNECTION environment variable so the hermetic suite
/// never touches the network; when the variable is unset every fact returns
/// immediately and reports itself as skipped. The test cleans all rows it
/// writes so a seeded live store is never disturbed.
/// </summary>
public class SqlServerSectionStoreIntegrationTests
{
    private const string ConnectionVariable = "AFTERACTION_SQL_TEST_CONNECTION";

    private readonly ITestOutputHelper _output;

    public SqlServerSectionStoreIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Store_RoundTripsSectionsAndEmbeddings_WithCascadeCleanup()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            _output.WriteLine($"Skipped: {ConnectionVariable} is not set.");
            return;
        }

        using var store = new SqlServerSectionStore(connectionString);
        _ = store.Count(); // Touch the store first so EnsureSchema creates the tables.
        Clean(connectionString);

        Assert.Equal(0, store.Count());
        Assert.Equal(0, store.CountEmbedded());
        Assert.Empty(store.GetUnembeddedSections());

        var first = new SectionChunk("doc.md", "Doc", "First", 0, "2026-01-01", "First section body.");
        var second = new SectionChunk("doc.md", "Doc", "Second", 1, null, "Second section body.");
        store.ReplaceFileSections("doc.md", new[] { first, second });

        Assert.Equal(2, store.Count());
        var all = store.All();
        Assert.Equal(new[] { "First", "Second" }, all.Select(chunk => chunk.Heading).ToArray());
        Assert.Equal(2, store.GetUnembeddedSections().Count);

        var unembedded = store.GetUnembeddedSections();
        store.UpsertEmbeddings(new[]
        {
            new SectionEmbedding(unembedded[0].Id, "stub", "stub-v1", new[] { 0.1f, 0.9f }),
            new SectionEmbedding(unembedded[1].Id, "stub", "stub-v1", new[] { 0.8f, 0.2f }),
        });
        Assert.Equal(2, store.CountEmbedded());

        // Re-ingesting the file deletes every old row for it, so the foreign key
        // cascade drops all of its embeddings; the re-inserted row gets a fresh
        // identity and must be re-embedded, matching the SQLite store's contract.
        store.ReplaceFileSections("doc.md", new[] { first });
        Assert.Equal(1, store.Count());
        Assert.Equal(0, store.CountEmbedded());

        var reembeddedId = Assert.Single(store.GetUnembeddedSections()).Id;
        store.UpsertEmbeddings(new[]
        {
            new SectionEmbedding(reembeddedId, "stub", "stub-v1", new[] { 0.1f, 0.9f }),
        });

        var embedded = store.GetEmbeddedSections();
        var hit = Assert.Single(embedded);
        Assert.Equal("First", hit.Section.Heading);
        Assert.Equal(new[] { 0.1f, 0.9f }, hit.Vector);

        store.ClearEmbeddings();
        Assert.Equal(0, store.CountEmbedded());
        Assert.Equal(1, store.Count());

        Clean(connectionString);
    }

    [Fact]
    public void UpsertEmbeddings_ReplacesVectorInPlace()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            _output.WriteLine($"Skipped: {ConnectionVariable} is not set.");
            return;
        }

        using var store = new SqlServerSectionStore(connectionString);
        _ = store.Count(); // Touch the store first so EnsureSchema creates the tables.
        Clean(connectionString);

        store.ReplaceFileSections("doc.md", new[]
        {
            new SectionChunk("doc.md", "Doc", "Only", 0, null, "Only section body."),
        });

        var id = Assert.Single(store.GetUnembeddedSections()).Id;
        store.UpsertEmbeddings(new[] { new SectionEmbedding(id, "stub", "stub-v1", new[] { 1f, 0f }) });
        store.UpsertEmbeddings(new[] { new SectionEmbedding(id, "stub", "stub-v2", new[] { 0f, 1f }) });

        Assert.Equal(1, store.CountEmbedded());
        var embedded = Assert.Single(store.GetEmbeddedSections());
        Assert.Equal(new[] { 0f, 1f }, embedded.Vector);

        Clean(connectionString);
    }

    /// <summary>
    /// Removes every row the suite may have written so the live store starts
    /// empty and AutoIngest seeding behaves on the next cold start.
    /// </summary>
    private static void Clean(string connectionString)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM SectionEmbeddings;
            DELETE FROM Sections;
            """;
        command.ExecuteNonQuery();
    }
}