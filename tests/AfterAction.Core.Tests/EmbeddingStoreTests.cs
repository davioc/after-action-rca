using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;

namespace AfterAction.Core.Tests;

public sealed class EmbeddingStoreTests
{
    [Fact]
    public async Task UpsertEmbeddings_RoundTripsVectors()
    {
        using var temp = new TempDirectory();
        var dbPath = temp.Combine("afteraction.db");

        using var store = new SqliteSectionStore(dbPath);
        store.ReplaceFileSections("doc.md", new[]
        {
            new SectionChunk("doc.md", "Doc", "Section", 0, "2026-01-01", "pool exhaustion content"),
        });

        var sectionId = store.GetUnembeddedSections()[0].Id;
        var provider = new StubEmbeddingProvider();
        var vectors = await provider.EmbedAsync(new[] { "pool exhaustion content" });
        store.UpsertEmbeddings(new[]
        {
            new SectionEmbedding(sectionId, provider.ProviderName, provider.ModelName, vectors[0]),
        });

        var embedded = Assert.Single(store.GetEmbeddedSections());
        Assert.Equal("doc.md", embedded.Section.FilePath);
        Assert.Equal(vectors[0], embedded.Vector);
        Assert.Equal(1, store.CountEmbedded());
        Assert.Empty(store.GetUnembeddedSections());
    }

    [Fact]
    public async Task ReIngestingAFile_DropsItsEmbeddingsAndKeepsOthers()
    {
        using var temp = new TempDirectory();
        var corpus = temp.Combine("postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "a.md"), "# Alpha\n\n## One\n\nAlpha content.\n");
        File.WriteAllText(Path.Combine(corpus, "b.md"), "# Beta\n\n## One\n\nBeta content.\n");

        var dbPath = temp.Combine("afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, store);

        var provider = new StubEmbeddingProvider();
        await EmbeddingRunner.EmbedMissingAsync(store, provider);
        Assert.Equal(2, store.CountEmbedded());

        // Re-ingest only a.md: its embeddings must cascade away; b.md keeps its.
        var refreshed = MarkdownChunker.ChunkFile("a.md", "# Alpha\n\n## One\n\nAlpha content, revised.\n");
        store.ReplaceFileSections("a.md", refreshed);

        Assert.Equal(1, store.CountEmbedded());
        var remaining = Assert.Single(store.GetEmbeddedSections());
        Assert.Equal("b.md", remaining.Section.FilePath);

        // The revised file now shows up as unembedded, with its new content.
        var unembedded = Assert.Single(store.GetUnembeddedSections());
        Assert.Contains("revised", unembedded.Content);
    }

    [Fact]
    public async Task EmbedMissingAsync_ForceReembedsEverySection()
    {
        using var temp = new TempDirectory();
        var corpus = temp.Combine("postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "a.md"), "# Alpha\n\n## One\n\nAlpha content.\n");

        var dbPath = temp.Combine("afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, store);

        var provider = new StubEmbeddingProvider();
        Assert.Equal(1, await EmbeddingRunner.EmbedMissingAsync(store, provider));
        Assert.Equal(0, await EmbeddingRunner.EmbedMissingAsync(store, provider)); // incremental: nothing to do

        Assert.Equal(1, await EmbeddingRunner.EmbedMissingAsync(store, provider, force: true));
        Assert.Equal(1, store.CountEmbedded());
    }

    [Fact]
    public async Task EmbedMissingAsync_ProviderCountMismatch_Throws()
    {
        using var temp = new TempDirectory();
        var dbPath = temp.Combine("afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        store.ReplaceFileSections("doc.md", new[]
        {
            new SectionChunk("doc.md", "Doc", "Section", 0, null, "content"),
        });

        var mismatched = new MismatchedProvider();
        await Assert.ThrowsAsync<InvalidOperationException>(() => EmbeddingRunner.EmbedMissingAsync(store, mismatched));
    }

    private sealed class MismatchedProvider : IEmbeddingProvider
    {
        public string ProviderName => "mismatched";

        public string ModelName => "test";

        public int Dimensions => 4;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            // Returns one fewer vector than requested on purpose.
            return Task.FromResult<IReadOnlyList<float[]>>(Array.Empty<float[]>());
        }
    }
}