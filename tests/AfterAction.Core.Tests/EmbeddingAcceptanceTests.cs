using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using AfterAction.Core.Retrieval;

namespace AfterAction.Core.Tests;

/// <summary>
/// Hermetic end-to-end over a two-document fixture corpus: ingest, embed, then
/// search. Mirrors the Phase 2 roadmap acceptance: a "pool exhaustion" query
/// must return the checkout postmortem with its citation fields intact.
/// </summary>
public sealed class EmbeddingAcceptanceTests
{
    private const string PoolExhaustionPostmortem = """
        # Checkout DB pool exhaustion

        **Date:** 2026-04-17

        ## Summary

        The checkout service exhausted its database connection pool during a deploy,
        causing request timeouts for thirty minutes.

        ## Root cause

        A retry loop leaked connections faster than the pool could recycle them,
        saturating the connection pool until new checkouts failed.

        ## Resolution

        Cap retries at the transport layer, recycle leaked connections on timeout,
        and alert when pool utilization exceeds eighty percent.
        """;

    private const string DnsPostmortem = """
        # DNS misconfiguration delays failover

        **Date:** 2026-05-11

        ## Summary

        A typo in a CNAME record delayed failover for the notifications service.

        ## Root cause

        The CNAME pointed at a staging hostname instead of the production alias.

        ## Resolution

        Correct the record and add a lint step to infrastructure changes.
        """;

    [Fact]
    public async Task Search_PoolExhaustionQuery_ReturnsCheckoutPostmortemWithCitations()
    {
        using var temp = new TempDirectory();
        var (store, provider) = SeedCorpus(temp);

        var search = new SectionSearch(store, provider);
        var results = await search.SearchAsync("pool exhaustion", topK: 3);

        Assert.NotEmpty(results);

        var top = results[0];
        Assert.Equal("2026-04-17-checkout-db-pool-exhaustion.md", Path.GetFileName(top.FilePath));
        Assert.Equal("Checkout DB pool exhaustion", top.Title);
        Assert.Equal("2026-04-17", top.Date);
        Assert.False(string.IsNullOrWhiteSpace(top.Heading));
        Assert.Equal(1, top.Rank);
        Assert.True(top.Score > 0f);
        Assert.NotEmpty(top.Excerpt);

        // Every hit must carry citation fields; ranks must be sequential.
        Assert.All(results, (result, index) =>
        {
            Assert.Equal(index + 1, result.Rank);
            Assert.False(string.IsNullOrWhiteSpace(result.FilePath));
            Assert.False(string.IsNullOrWhiteSpace(result.Title));
            Assert.False(string.IsNullOrWhiteSpace(result.Heading));
        });
    }

    [Fact]
    public async Task Search_DnsQuery_RanksDnsPostmortemFirst()
    {
        using var temp = new TempDirectory();
        var (store, provider) = SeedCorpus(temp);

        var search = new SectionSearch(store, provider);
        var results = await search.SearchAsync("CNAME typo failover", topK: 2);

        Assert.NotEmpty(results);
        Assert.Equal("2026-05-11-dns-misconfiguration.md", Path.GetFileName(results[0].FilePath));
    }

    [Fact]
    public async Task Search_EmptyStore_ReturnsNoResults()
    {
        using var temp = new TempDirectory();
        var dbPath = temp.Combine("afteraction.db");

        using var store = new SqliteSectionStore(dbPath);
        var search = new SectionSearch(store, new StubEmbeddingProvider());

        var results = await search.SearchAsync("pool exhaustion", topK: 5);

        Assert.Empty(results);
    }

    /// <summary>Writes the fixture corpus to a temp dir, ingests, and embeds it.</summary>
    private static (SqliteSectionStore Store, StubEmbeddingProvider Provider) SeedCorpus(TempDirectory temp)
    {
        var corpus = temp.Combine("postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "2026-04-17-checkout-db-pool-exhaustion.md"), PoolExhaustionPostmortem);
        File.WriteAllText(Path.Combine(corpus, "2026-05-11-dns-misconfiguration.md"), DnsPostmortem);

        var dbPath = temp.Combine("afteraction.db");
        var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, store);

        var provider = new StubEmbeddingProvider();
        var embedded = EmbeddingRunner.EmbedMissingAsync(store, provider).GetAwaiter().GetResult();
        Assert.Equal(store.Count(), embedded);

        return (store, provider);
    }
}