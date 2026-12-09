using System.Net;
using System.Net.Http.Json;
using AfterAction.Api.Contracts;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AfterAction.Api.Tests;

/// <summary>
/// In-memory endpoint tests for POST /api/v1/search over a seeded temp database.
/// Hermetic per the tests rule: no ambient env, no .env, no network; each test
/// builds its own corpus, database, and web host.
/// </summary>
public sealed class SearchEndpointTests : IDisposable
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

    private readonly List<string> _tempRoots = new();

    [Fact]
    public async Task Search_Post_ReturnsRankedHitsWithCitationFields()
    {
        var dbPath = CreateSeededDatabase();
        await using var factory = CreateFactory(dbPath);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/search", new { query = "pool exhaustion", topK = 3 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<SearchResponse>();
        Assert.NotNull(payload);
        Assert.Equal("pool exhaustion", payload.Query);
        Assert.NotEmpty(payload.Results);

        var top = payload.Results[0];
        Assert.Equal(1, top.Rank);
        Assert.EndsWith("2026-04-17-checkout-db-pool-exhaustion.md", top.FilePath);
        Assert.Equal("Checkout DB pool exhaustion", top.Title);
        Assert.Equal("2026-04-17", top.Date);
        Assert.False(string.IsNullOrWhiteSpace(top.Heading));
        Assert.NotEmpty(top.Excerpt);
        Assert.True(top.Score > 0);

        Assert.All(payload.Results, (result, index) =>
        {
            Assert.Equal(index + 1, result.Rank);
            Assert.False(string.IsNullOrWhiteSpace(result.FilePath));
            Assert.False(string.IsNullOrWhiteSpace(result.Title));
            Assert.False(string.IsNullOrWhiteSpace(result.Heading));
        });
    }

    [Fact]
    public async Task Search_Post_RespectsTopK()
    {
        var dbPath = CreateSeededDatabase();
        await using var factory = CreateFactory(dbPath);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/search", new { query = "postmortem", topK = 1 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<SearchResponse>();
        Assert.NotNull(payload);
        var single = Assert.Single(payload.Results);
        Assert.Equal(1, single.Rank);
    }

    [Fact]
    public async Task Search_Post_EmptyQuery_ReturnsBadRequest()
    {
        var dbPath = CreateSeededDatabase();
        await using var factory = CreateFactory(dbPath);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/search", new { query = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Search_Post_EmptyStore_ReturnsEmptyResults()
    {
        // No ingest or embed: the database exists but holds no sections.
        var root = TrackTempRoot("empty-store");
        var dbPath = Path.Combine(root, "afteraction.db");
        await using var factory = CreateFactory(dbPath);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/search", new { query = "pool exhaustion" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<SearchResponse>();
        Assert.NotNull(payload);
        Assert.Empty(payload.Results);
    }

    private WebApplicationFactory<Program> CreateFactory(string dbPath) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("AfterAction:DbPath", dbPath));

    private string CreateSeededDatabase()
    {
        var root = TrackTempRoot("seeded");
        var corpus = Path.Combine(root, "postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "2026-04-17-checkout-db-pool-exhaustion.md"), PoolExhaustionPostmortem);
        File.WriteAllText(Path.Combine(corpus, "2026-05-11-dns-misconfiguration.md"), DnsPostmortem);

        var dbPath = Path.Combine(root, "afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, store);
        EmbeddingRunner.EmbedMissingAsync(store, new StubEmbeddingProvider()).GetAwaiter().GetResult();
        return dbPath;
    }

    private string TrackTempRoot(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), $"afteraction-api-tests-{label}-{Guid.NewGuid():N}");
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