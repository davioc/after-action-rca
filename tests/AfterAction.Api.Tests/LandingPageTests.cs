using System.Net;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AfterAction.Api.Tests;

/// <summary>
/// Root landing page tests. Hermetic per the tests rule: no ambient env, no
/// .env, no network; each test builds its own corpus, database, and web host.
/// </summary>
public sealed class LandingPageTests : IDisposable
{
    private const string PoolExhaustionPostmortem = """
        # Checkout DB pool exhaustion

        **Date:** 2026-04-17

        ## Summary

        The checkout service exhausted its database connection pool during a deploy.
        """;

    private readonly List<string> _tempRoots = new();

    [Fact]
    public async Task GetRoot_ReturnsSelfContainedHtmlLandingPage()
    {
        await using var factory = CreateFactory(CreateSeededDatabase());
        var client = factory.CreateClient();

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("AfterAction", body);
        Assert.Contains("/api/v1/search", body);
        Assert.Contains("/api/v1/ask", body);
        Assert.Contains("incident-triage-engine", body);
        Assert.Contains("scales to zero", body);

        // Self-contained page: no external asset or script references.
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", body);
        Assert.DoesNotContain("https://cdn", body);
    }

    private WebApplicationFactory<Program> CreateFactory(string dbPath) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("AfterAction:DbPath", dbPath));

    private string CreateSeededDatabase()
    {
        var root = TrackTempRoot("landing");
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
        var root = Path.Combine(Path.GetTempPath(), $"afteraction-landing-tests-{label}-{Guid.NewGuid():N}");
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