using System.Net;
using System.Net.Http.Json;
using AfterAction.Api.Contracts;
using AfterAction.Core.Ask;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AfterAction.Api.Tests;

/// <summary>
/// In-memory endpoint tests for POST /api/v1/ask over a seeded temp database
/// with the offline mock chat provider. Hermetic per the tests rule: no
/// ambient env, no .env, no network; each test builds its own corpus,
/// database, and web host.
/// </summary>
public sealed class AskEndpointTests : IDisposable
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
    public async Task Ask_Post_ReturnsAnswerWithCitedSources()
    {
        var dbPath = CreateSeededDatabase();
        await using var factory = CreateFactory(dbPath);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ask", new { question = "pool exhaustion", topK = 3 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<AskResponse>();
        Assert.NotNull(payload);
        Assert.Equal("pool exhaustion", payload.Question);
        Assert.StartsWith("[mock]", payload.Answer);
        Assert.Equal("mock", payload.Provider);
        Assert.Equal("offline-v1", payload.Model);

        Assert.NotEmpty(payload.Sources);
        var top = payload.Sources[0];
        Assert.Equal(1, top.Rank);
        Assert.EndsWith("2026-04-17-checkout-db-pool-exhaustion.md", top.FilePath);
        Assert.Equal("Checkout DB pool exhaustion", top.Title);
        Assert.Equal("2026-04-17", top.Date);
        Assert.False(string.IsNullOrWhiteSpace(top.Heading));
        Assert.NotEmpty(top.Excerpt);
    }

    [Fact]
    public async Task Ask_Post_EmptyStore_ReturnsNoContextAnswerWithNoSources()
    {
        var root = TrackTempRoot("empty-store");
        var dbPath = Path.Combine(root, "afteraction.db");
        await using var factory = CreateFactory(dbPath);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ask", new { question = "pool exhaustion" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<AskResponse>();
        Assert.NotNull(payload);
        Assert.Equal(GroundedAskService.NoContextAnswer, payload.Answer);
        Assert.Empty(payload.Sources);
    }

    [Fact]
    public async Task Ask_Post_EmptyQuestion_ReturnsBadRequest()
    {
        var dbPath = CreateSeededDatabase();
        await using var factory = CreateFactory(dbPath);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ask", new { question = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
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