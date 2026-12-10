using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AfterAction.Api.Contracts;
using AfterAction.Api.RequestGuards;
using AfterAction.Core.Ask;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AfterAction.Api.Tests;

/// <summary>
/// Request-guard tests: oversized text is rejected with 400 before any
/// provider call, and oversized bodies are rejected with 413 before being
/// read. Hermetic per the tests rule: no ambient env, no .env, no network;
/// each test builds its own corpus, database, and web host.
/// </summary>
public sealed class RequestBodyGuardTests : IDisposable
{
    private const string PoolExhaustionPostmortem = """
        # Checkout DB pool exhaustion

        **Date:** 2026-04-17

        ## Summary

        The checkout service exhausted its database connection pool during a deploy.

        ## Root cause

        A retry loop leaked connections faster than the pool could recycle them.

        ## Resolution

        Cap retries at the transport layer and alert on high pool utilization.
        """;

    private readonly List<string> _tempRoots = new();

    [Fact]
    public async Task Ask_OversizedQuestion_ReturnsBadRequest()
    {
        await using var factory = CreateFactory(CreateSeededDatabase());
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/ask",
            new { question = new string('a', RequestLimits.MaxTextLength + 1) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("exceeds", payload.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Search_OversizedQuery_ReturnsBadRequest()
    {
        await using var factory = CreateFactory(CreateSeededDatabase());
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/search",
            new { query = new string('b', RequestLimits.MaxTextLength + 1) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("exceeds", payload.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Ask_ExactlyMaxLengthQuestion_IsAccepted()
    {
        await using var factory = CreateFactory(CreateSeededDatabase());
        var client = factory.CreateClient();

        const string prefix = "pool exhaustion ";
        var question = prefix + new string('c', RequestLimits.MaxTextLength - prefix.Length);
        Assert.Equal(RequestLimits.MaxTextLength, question.Length);

        var response = await client.PostAsJsonAsync("/api/v1/ask", new { question });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<AskResponse>();
        Assert.NotNull(payload);
        Assert.Equal("mock", payload.Provider);
    }

    [Fact]
    public async Task Ask_OversizedBody_Returns413_WithoutReachingEndpoint()
    {
        await using var factory = CreateFactory(CreateSeededDatabase());
        var client = factory.CreateClient();

        // Comfortably over the 32 KB body cap; the guard rejects on the
        // Content-Length header before the body is read or parsed.
        var response = await client.PostAsJsonAsync(
            "/api/v1/ask",
            new { question = new string('d', RequestLimits.MaxRequestBodyBytes + 1000) });

        // HttpStatusCode.PayloadTooLarge does not exist in .NET 8.
        Assert.Equal((HttpStatusCode)413, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("request body too large", body);
    }

    private WebApplicationFactory<Program> CreateFactory(string dbPath) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("AfterAction:DbPath", dbPath));

    private string CreateSeededDatabase()
    {
        var root = TrackTempRoot("guards");
        var corpus = Path.Combine(root, "postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "2026-04-17-checkout-db-pool-exhaustion.md"), PoolExhaustionPostmortem);

        var dbPath = Path.Combine(root, "afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, store);
        EmbeddingRunner.EmbedMissingAsync(store, new StubEmbeddingProvider()).GetAwaiter().GetResult();
        return dbPath;
    }

    private string TrackTempRoot(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), $"afteraction-guard-tests-{label}-{Guid.NewGuid():N}");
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