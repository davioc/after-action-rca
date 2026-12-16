using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AfterAction.Api.Contracts;
using AfterAction.Api.RequestGuards;
using AfterAction.Core.Ingest;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AfterAction.Api.Tests;

/// <summary>
/// Phase 8 ingest-bridge tests: the endpoint stores markdown only behind a
/// valid HMAC signature inside the replay window, caps payload size, and is
/// inert until a secret is configured. Hermetic per the tests rule: no ambient
/// env, no .env, no network; each test builds its own database and web host.
/// </summary>
public sealed class IngestBridgeTests : IDisposable
{
    private const string Secret = "test-ingest-secret";

    private const string Postmortem = """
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
    public async Task Ingest_ValidSignature_StoresSearchableSections()
    {
        var dbPath = CreateEmptyDatabase();
        await using var factory = CreateFactory(dbPath, Secret);
        var client = factory.CreateClient();

        var response = await PostIngestAsync(
            client,
            """{"documents":[{"path":"2026-04-17-checkout-db-pool-exhaustion.md","markdown":"# Checkout DB pool exhaustion\n\n## Summary\n\nThe checkout service exhausted its database connection pool during a deploy.\n"}]}""",
            Secret);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<IngestResponse>();
        Assert.NotNull(payload);
        Assert.Equal(1, payload.Documents);
        Assert.True(payload.Sections > 0);
        Assert.True(payload.Embedded > 0);

        var search = await client.PostAsJsonAsync("/api/v1/search", new { query = "pool exhaustion" });
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        var results = await search.Content.ReadFromJsonAsync<JsonElement>();
        var files = results.GetProperty("results").EnumerateArray()
            .Select(result => result.GetProperty("filePath").GetString())
            .ToList();
        Assert.Contains("2026-04-17-checkout-db-pool-exhaustion.md", files);
    }

    [Fact]
    public async Task Ingest_MissingAuthHeaders_ReturnsUnauthorized()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/ingest",
            new { documents = new[] { new { path = "a.md", markdown = "# a" } } });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_TamperedBody_ReturnsUnauthorized()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        const string original = """{"documents":[{"path":"a.md","markdown":"# a"}]}""";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = Sign(Secret, timestamp, Encoding.UTF8.GetBytes(original));

        // Same signature and timestamp, different body: the HMAC no longer matches.
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingest")
        {
            Content = new StringContent(
                """{"documents":[{"path":"a.md","markdown":"# tampered"}]}""",
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Add("X-AfterAction-Signature", signature);
        request.Headers.Add("X-AfterAction-Timestamp", timestamp);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_StaleTimestamp_ReturnsUnauthorized()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        const string body = """{"documents":[{"path":"a.md","markdown":"# a"}]}""";
        var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600).ToString();
        var response = await PostIngestAsync(client, body, Secret, timestamp);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_FutureTimestamp_ReturnsUnauthorized()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        const string body = """{"documents":[{"path":"a.md","markdown":"# a"}]}""";
        var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600).ToString();
        var response = await PostIngestAsync(client, body, Secret, timestamp);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_SecretNotConfigured_ReturnsServiceUnavailable()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), secret: null);
        var client = factory.CreateClient();

        const string body = """{"documents":[{"path":"a.md","markdown":"# a"}]}""";
        var response = await PostIngestAsync(client, body, Secret);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_PathTraversal_ReturnsBadRequest()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        var response = await PostIngestAsync(
            client,
            """{"documents":[{"path":"../evil.md","markdown":"# evil"}]}""",
            Secret);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_NonMarkdownPath_ReturnsBadRequest()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        var response = await PostIngestAsync(
            client,
            """{"documents":[{"path":"notes.txt","markdown":"# notes"}]}""",
            Secret);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_TooManyDocuments_ReturnsBadRequest()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        var documents = Enumerable.Range(0, RequestLimits.MaxIngestDocuments + 1)
            .Select(index => $$"""{"path":"doc-{{index}}.md","markdown":"# doc {{index}}"}""")
            .ToArray();
        var body = $$"""{"documents":[{{string.Join(",", documents)}}]}""";

        var response = await PostIngestAsync(client, body, Secret);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_ReplayedRequest_WithinWindow_IsIdempotent()
    {
        var dbPath = CreateEmptyDatabase();
        await using var factory = CreateFactory(dbPath, Secret);
        var client = factory.CreateClient();

        const string body = """{"documents":[{"path":"2026-06-02-payments-webhook-retry-storm.md","markdown":"# Payments webhook retry storm\n\n## Summary\n\nDuplicate confirmations after a retry storm.\n"}]}""";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = Sign(Secret, timestamp, Encoding.UTF8.GetBytes(body));

        var first = await PostIngestAsync(client, body, Secret, timestamp, signature);
        int countAfterFirst;
        using (var store = new SqliteSectionStore(dbPath))
        {
            countAfterFirst = store.Count();
        }

        var second = await PostIngestAsync(client, body, Secret, timestamp, signature);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(countAfterFirst > 0);

        // Re-ingesting a file replaces its rows, so the replay must not
        // duplicate sections.
        using var afterReplay = new SqliteSectionStore(dbPath);
        Assert.Equal(countAfterFirst, afterReplay.Count());
    }

    [Fact]
    public async Task Ingest_OversizedBody_ReturnsPayloadTooLarge()
    {
        await using var factory = CreateFactory(CreateEmptyDatabase(), Secret);
        var client = factory.CreateClient();

        var body = $$"""{"documents":[{"path":"big.md","markdown":"{{new string('x', RequestLimits.MaxIngestRequestBodyBytes + 1)}}"}]}""";
        var response = await PostIngestAsync(client, body, Secret);

        // HttpStatusCode.PayloadTooLarge does not exist in .NET 8.
        Assert.Equal((HttpStatusCode)413, response.StatusCode);
    }

    private static string Sign(string secret, string timestamp, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message, prefix.Length);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message)).ToLowerInvariant();
    }

    private static async Task<HttpResponseMessage> PostIngestAsync(
        HttpClient client,
        string body,
        string secret,
        string? timestamp = null,
        string? signature = null)
    {
        timestamp ??= DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        signature ??= Sign(secret, timestamp, Encoding.UTF8.GetBytes(body));

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingest")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-AfterAction-Signature", signature);
        request.Headers.Add("X-AfterAction-Timestamp", timestamp);
        return await client.SendAsync(request);
    }

    private WebApplicationFactory<Program> CreateFactory(string dbPath, string? secret) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AfterAction:DbPath", dbPath);
            if (secret is not null)
            {
                builder.UseSetting("AfterAction:IngestSecret", secret);
            }
        });

    private string CreateEmptyDatabase()
    {
        var root = TrackTempRoot("ingest");
        var dbPath = Path.Combine(root, "afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        return dbPath;
    }

    private string TrackTempRoot(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), $"afteraction-ingest-tests-{label}-{Guid.NewGuid():N}");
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