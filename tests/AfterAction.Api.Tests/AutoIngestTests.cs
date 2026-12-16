using AfterAction.Core.Ingest;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AfterAction.Api.Tests;

/// <summary>
/// Phase 9 auto-ingest tests: with AfterAction:AutoIngest on, the host seeds an
/// empty store (including one left behind by a crashed cold start) from the
/// bundled corpus, and never rewrites a store that already has sections.
/// Hermetic per the tests rule: no ambient env, no .env, no network; each test
/// builds its own database and web host.
/// </summary>
public sealed class AutoIngestTests : IDisposable
{
    private readonly List<string> _tempRoots = new();

    [Fact]
    public async Task AutoIngest_EmptyExistingDatabase_IsSeededFromBundledCorpus()
    {
        // Simulates a persistent mount whose database file exists but holds no
        // sections, e.g. a cold start that died mid-seed.
        var dbPath = CreateEmptyDatabase();

        await using var factory = CreateFactory(dbPath);
        using var client = factory.CreateClient();
        using var store = new SqliteSectionStore(dbPath);

        Assert.True(store.Count() > 0);
    }

    [Fact]
    public async Task AutoIngest_PopulatedDatabase_IsLeftAlone()
    {
        var dbPath = CreateEmptyDatabase();
        int seeded;
        using (var store = new SqliteSectionStore(dbPath))
        {
            store.ReplaceFileSections(
                "custom-note.md",
                MarkdownChunker.ChunkFile("custom-note.md", "# Custom note\n\n## Summary\n\nA note that predates the run.\n"));
            seeded = store.Count();
        }

        await using var factory = CreateFactory(dbPath);
        using var client = factory.CreateClient();
        using var after = new SqliteSectionStore(dbPath);

        Assert.Equal(seeded, after.Count());
    }

    private WebApplicationFactory<Program> CreateFactory(string dbPath) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AfterAction:DbPath", dbPath);
            builder.UseSetting("AfterAction:AutoIngest", "true");
        });

    private string CreateEmptyDatabase()
    {
        var root = TrackTempRoot("auto-ingest");
        var dbPath = Path.Combine(root, "afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        return dbPath;
    }

    private string TrackTempRoot(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), $"afteraction-auto-ingest-tests-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        _tempRoots.Add(root);
        return root;
    }

    public void Dispose()
    {
        foreach (var root in _tempRoots)
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup; the OS temp dir reclaims it.
            }
        }
    }
}