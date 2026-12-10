using System.Net;
using System.Net.Http.Json;
using System.Text;
using AfterAction.Api.RateLimiting;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AfterAction.Api.Tests;

/// <summary>
/// Rate-limit tests. Unit tests drive RateLimiterMiddleware directly with a
/// mutable clock for deterministic window behavior; the integration test
/// proves the middleware is wired into the real pipeline. Hermetic per the
/// tests rule: no ambient env, no .env, no network.
/// </summary>
public sealed class RateLimiterTests : IDisposable
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private readonly List<string> _tempRoots = new();

    // --- Unit tests -------------------------------------------------------

    [Fact]
    public async Task Requests_UnderLimit_ReachNext()
    {
        var (harness, _) = BuildHarness(permitLimit: 2);

        var (firstStatus, _, _) = await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        var (secondStatus, _, _) = await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");

        Assert.Equal(200, firstStatus);
        Assert.Equal(200, secondStatus);
        Assert.Equal(2, harness.NextCalls);
    }

    [Fact]
    public async Task Requests_OverLimit_Return429WithRetryAfter()
    {
        var (harness, clock) = BuildHarness(permitLimit: 2);

        await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        var (status, retryAfter, body) = await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");

        Assert.Equal(429, status);
        Assert.Equal("60", retryAfter);
        Assert.Contains("rate limit exceeded", body);
        Assert.Contains("\"retryAfterSeconds\":60", body);
        Assert.Equal(2, harness.NextCalls);
    }

    [Fact]
    public async Task RetryAfter_CountsDown_WithinWindow()
    {
        var (harness, clock) = BuildHarness(permitLimit: 1);

        await InvokeAsync(harness, "/api/v1/ask", "10.0.0.1");
        clock.Now = clock.Now.AddSeconds(25);
        var (_, retryAfter, _) = await InvokeAsync(harness, "/api/v1/ask", "10.0.0.1");

        Assert.Equal("35", retryAfter);
    }

    [Fact]
    public async Task WindowRollsOver_AllowsAgain()
    {
        var (harness, clock) = BuildHarness(permitLimit: 1);

        await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        var (status, _, _) = await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        Assert.Equal(429, status);

        clock.Now = clock.Now.Add(Window).AddSeconds(1);
        await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");

        Assert.Equal(2, harness.NextCalls);
    }

    [Fact]
    public async Task DifferentIps_GetSeparateWindows()
    {
        var (harness, clock) = BuildHarness(permitLimit: 1);

        await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        var (firstStatus, _, _) = await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        var (secondStatus, _, _) = await InvokeAsync(harness, "/api/v1/search", "10.0.0.2");

        Assert.Equal(429, firstStatus);
        Assert.Equal(200, secondStatus);
        Assert.Equal(2, harness.NextCalls);
    }

    [Fact]
    public async Task NonApiPaths_AreNotLimited()
    {
        var (harness, clock) = BuildHarness(permitLimit: 1);

        await InvokeAsync(harness, "/", "10.0.0.1");
        var (status, _, _) = await InvokeAsync(harness, "/", "10.0.0.1");

        Assert.Equal(200, status);
        Assert.Equal(2, harness.NextCalls);
    }

    [Fact]
    public async Task LimitZero_DisablesLimiting()
    {
        var (harness, clock) = BuildHarness(permitLimit: 0);

        for (var i = 0; i < 5; i++)
        {
            await InvokeAsync(harness, "/api/v1/search", "10.0.0.1");
        }

        Assert.Equal(5, harness.NextCalls);
    }

    // --- Integration test -------------------------------------------------

    [Fact]
    public async Task Search_OverConfiguredLimit_Returns429()
    {
        var root = TrackTempRoot("rate-limit");
        var dbPath = CreateSeededDatabase(root);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("AfterAction:DbPath", dbPath)
                   .UseSetting("AfterAction:RateLimit:PermitLimit", "2")
                   .UseSetting("AfterAction:RateLimit:WindowSeconds", "60"));
        var client = factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/search", new { query = "pool exhaustion" });
        await client.PostAsJsonAsync("/api/v1/search", new { query = "dns failover" });
        var response = await client.PostAsJsonAsync("/api/v1/search", new { query = "anything" });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.True(response.Headers.Contains("Retry-After"));
    }

    // --- Helpers ----------------------------------------------------------

    private static (Harness Harness, MutableClock Clock) BuildHarness(int permitLimit)
    {
        var clock = new MutableClock();
        var harness = new Harness();
        var middleware = new RateLimiterMiddleware(harness.Next, permitLimit, Window, clock);
        harness.Middleware = middleware;
        return (harness, clock);
    }

    private static async Task<(int StatusCode, string? RetryAfter, string Body)> InvokeAsync(
        Harness harness, string path, string ip)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        var body = new MemoryStream();
        context.Response.Body = body;

        await harness.Middleware.InvokeAsync(context);

        return (context.Response.StatusCode, context.Response.Headers.RetryAfter.ToString(), Encoding.UTF8.GetString(body.ToArray()));
    }

    private sealed class Harness
    {
        public RateLimiterMiddleware Middleware { get; set; } = null!;
        public int NextCalls { get; private set; }

        public Task Next(HttpContext context)
        {
            NextCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private string CreateSeededDatabase(string root)
    {
        var corpus = Path.Combine(root, "postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "2026-04-17-checkout-db-pool-exhaustion.md"),
            "# Checkout DB pool exhaustion\n\n## Root cause\n\nA retry loop leaked connections.\n");

        var dbPath = Path.Combine(root, "afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, store);
        EmbeddingRunner.EmbedMissingAsync(store, new StubEmbeddingProvider()).GetAwaiter().GetResult();
        return dbPath;
    }

    private string TrackTempRoot(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), $"afteraction-ratelimit-tests-{label}-{Guid.NewGuid():N}");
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