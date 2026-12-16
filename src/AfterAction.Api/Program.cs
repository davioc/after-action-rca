using System.Text.Json;
using AfterAction.Api;
using AfterAction.Api.Contracts;
using AfterAction.Api.IngestBridge;
using AfterAction.Api.RateLimiting;
using AfterAction.Api.RequestGuards;
using AfterAction.Core.Ask;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using AfterAction.Core.Retrieval;

// CLI verbs run without starting the web host:
//   dotnet run --project src/AfterAction.Api -- ingest [--corpus <dir>] [--db <path>]
//   dotnet run --project src/AfterAction.Api -- embed [--db <path>] [--force]
if (args.Length > 0)
{
    if (args[0].Equals("ingest", StringComparison.OrdinalIgnoreCase))
    {
        return IngestCli.Run(args);
    }

    if (args[0].Equals("embed", StringComparison.OrdinalIgnoreCase))
    {
        return EmbedCli.RunAsync(args).GetAwaiter().GetResult();
    }
}

var builder = WebApplication.CreateBuilder(args);

// Hard request guard: keep Kestrel from buffering multi-megabyte bodies on the
// public endpoints. The cap leaves headroom for the ingest bridge's bulk
// markdown; per-path middleware below enforces the small cap everywhere else,
// including under WebApplicationFactory, where TestServer does not run
// Kestrel limits.
builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = RequestLimits.MaxIngestRequestBodyBytes);

// Phase 4: use Azure OpenAI when configured; otherwise fall back to the
// deterministic stub embeddings and offline mock chat so local runs and tests
// stay hermetic. Container Apps inject these as AzureOpenAI__* env vars.
var azureEndpoint = builder.Configuration["AzureOpenAI:Endpoint"];
var azureApiKey = builder.Configuration["AzureOpenAI:ApiKey"];
var embeddingDeployment = builder.Configuration["AzureOpenAI:EmbeddingDeployment"] ?? "text-embedding-3-small";
var chatDeployment = builder.Configuration["AzureOpenAI:ChatDeployment"] ?? "gpt-4.1-mini";
var embeddingDimensions =
    int.TryParse(builder.Configuration["AzureOpenAI:EmbeddingDimensions"], out var dimensions) && dimensions > 0
        ? dimensions
        : 1536;

IEmbeddingProvider embeddingProvider;
IChatProvider chatProvider;
if (!string.IsNullOrWhiteSpace(azureEndpoint) && !string.IsNullOrWhiteSpace(azureApiKey))
{
    embeddingProvider = new AzureOpenAiEmbeddingProvider(azureEndpoint, azureApiKey, embeddingDeployment, embeddingDimensions);
    chatProvider = new AzureOpenAiChatProvider(azureEndpoint, azureApiKey, chatDeployment);
}
else
{
    embeddingProvider = new StubEmbeddingProvider();
    chatProvider = new MockChatProvider();
}

builder.Services.AddSingleton(embeddingProvider);
builder.Services.AddSingleton(chatProvider);
builder.Services.AddSingleton(sp => new SqliteSectionStore(
    sp.GetRequiredService<IConfiguration>()["AfterAction:DbPath"]
        ?? CliPaths.ResolveDatabasePath(corpusArg: null, dbArg: null)));
builder.Services.AddSingleton<SectionSearch>();
builder.Services.AddSingleton<GroundedAskService>();

// Container Apps has an ephemeral filesystem by default. When AutoIngest is on,
// seed the database from the corpus shipped in the image before accepting
// traffic, so a cold start is self-healing. Seeding triggers on an empty store
// rather than a missing file, so a persistent mount (see docs/deploy.md) left
// behind by a crashed cold start still gets seeded. Opt-in: tests and local
// runs keep their own db.
if (builder.Configuration.GetValue<bool>("AfterAction:AutoIngest"))
{
    var dbPath = builder.Configuration["AfterAction:DbPath"] ?? CliPaths.ResolveDatabasePath(corpusArg: null, dbArg: null);
    using var ingestStore = new SqliteSectionStore(dbPath);
    if (ingestStore.Count() == 0)
    {
        var corpus = CliPaths.ResolveCorpusDirectory(corpusArg: null);
        if (corpus is not null)
        {
            IngestRunner.IngestDirectory(corpus, ingestStore);
            EmbeddingRunner.EmbedMissingAsync(ingestStore, embeddingProvider).GetAwaiter().GetResult();
        }
    }
}

var app = builder.Build();

// Phase 5: per-IP fixed-window rate limit on /api/v1 endpoints. Configurable
// via AfterAction:RateLimit:*; PermitLimit <= 0 disables it. Counting is
// per-replica (see docs/deploy.md for the scaling trade-off).
var rateLimitPermitLimit = builder.Configuration.GetValue("AfterAction:RateLimit:PermitLimit", 60);
var rateLimitWindowSeconds = builder.Configuration.GetValue("AfterAction:RateLimit:WindowSeconds", 60);
app.UseMiddleware<RateLimiterMiddleware>(
    rateLimitPermitLimit,
    TimeSpan.FromSeconds(rateLimitWindowSeconds),
    TimeProvider.System);

// Reject oversized bodies before they are read; oversized text is rejected
// per-endpoint below, before any provider call.
app.UseMiddleware<RequestBodyLimitMiddleware>(
    RequestLimits.MaxRequestBodyBytes,
    RequestLimits.MaxIngestRequestBodyBytes);

app.MapGet("/", () => Results.Content(LandingPage.Html, "text/html"));

app.MapPost("/api/v1/ask", async (AskRequest request, GroundedAskService ask, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Question))
    {
        return Results.BadRequest(new { error = "question is required" });
    }

    if (request.Question.Length > RequestLimits.MaxTextLength)
    {
        return Results.BadRequest(new { error = $"question exceeds {RequestLimits.MaxTextLength} characters" });
    }

    var topK = Math.Clamp(request.TopK ?? 5, 1, 50);
    var result = await ask.AskAsync(request.Question, topK, cancellationToken);

    return Results.Ok(new AskResponse(
        result.Question,
        result.Answer,
        result.Sources.Select(source => new AskSourceDto(
            source.Rank,
            source.FilePath,
            source.Title,
            source.Heading,
            source.Date,
            source.Excerpt)).ToList(),
        result.Provider,
        result.Model));
});

app.MapPost("/api/v1/search", async (SearchRequest request, SectionSearch search, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Query))
    {
        return Results.BadRequest(new { error = "query is required" });
    }

    if (request.Query.Length > RequestLimits.MaxTextLength)
    {
        return Results.BadRequest(new { error = $"query exceeds {RequestLimits.MaxTextLength} characters" });
    }

    var topK = Math.Clamp(request.TopK ?? 5, 1, 50);
    var results = await search.SearchAsync(request.Query, topK, cancellationToken);

    return Results.Ok(new SearchResponse(
        request.Query,
        results.Select(result => new SearchResultDto(
            result.Rank,
            Math.Round(result.Score, 4),
            result.FilePath,
            result.Title,
            result.Heading,
            result.Date,
            result.Excerpt)).ToList()));
});

// Phase 8: machine-to-machine ingest bridge. Disabled until a shared secret
// is configured; every request signs its raw body with HMAC-SHA256 under that
// secret and carries a Unix-seconds timestamp bounded by a replay window, so
// captured requests expire instead of living forever.
var ingestSecret = builder.Configuration["AfterAction:IngestSecret"];
var ingestReplayWindowSeconds = builder.Configuration.GetValue("AfterAction:IngestReplayWindowSeconds", 300);

app.MapPost("/api/v1/ingest", async (HttpContext context, SqliteSectionStore store, IEmbeddingProvider embeddings, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(ingestSecret))
    {
        return Results.Json(
            new { error = "ingest endpoint is disabled; configure AfterAction:IngestSecret" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    using var buffer = new MemoryStream();
    await context.Request.Body.CopyToAsync(buffer, cancellationToken);
    var body = buffer.ToArray();

    if (body.Length > RequestLimits.MaxIngestRequestBodyBytes)
    {
        return Results.Json(
            new { error = $"ingest body exceeds {RequestLimits.MaxIngestRequestBodyBytes} bytes" },
            statusCode: StatusCodes.Status413PayloadTooLarge);
    }

    var outcome = HmacIngestVerifier.Verify(
        ingestSecret,
        context.Request.Headers[HmacIngestVerifier.SignatureHeader],
        context.Request.Headers[HmacIngestVerifier.TimestampHeader],
        body,
        DateTimeOffset.UtcNow,
        TimeSpan.FromSeconds(ingestReplayWindowSeconds));
    if (outcome != IngestAuthOutcome.Ok)
    {
        return Results.Json(
            new { error = DescribeIngestAuthFailure(outcome) },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    IngestRequest? request;
    try
    {
        request = JsonSerializer.Deserialize<IngestRequest>(body, Program.WebJson);
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { error = "request body is not valid JSON" });
    }

    var documents = request?.Documents ?? [];
    if (documents.Count == 0)
    {
        return Results.BadRequest(new { error = "documents is required" });
    }

    if (documents.Count > RequestLimits.MaxIngestDocuments)
    {
        return Results.BadRequest(new { error = $"ingest accepts at most {RequestLimits.MaxIngestDocuments} documents per request" });
    }

    // Validate every document before writing any, so a bad path never leaves
    // a half-applied request behind.
    var prepared = new List<(string RelativePath, IReadOnlyList<SectionChunk> Chunks)>(documents.Count);
    foreach (var document in documents)
    {
        if (string.IsNullOrWhiteSpace(document.Path) || string.IsNullOrWhiteSpace(document.Markdown))
        {
            return Results.BadRequest(new { error = "every document needs path and markdown" });
        }

        if (!TryNormalizeIngestPath(document.Path, out var relativePath))
        {
            return Results.BadRequest(new { error = $"invalid document path; expected a corpus-relative .md path, got '{document.Path}'" });
        }

        prepared.Add((relativePath, MarkdownChunker.ChunkFile(relativePath, document.Markdown)));
    }

    var sections = 0;
    foreach (var (relativePath, chunks) in prepared)
    {
        store.ReplaceFileSections(relativePath, chunks);
        sections += chunks.Count;
    }

    var embedded = await EmbeddingRunner.EmbedMissingAsync(store, embeddings, cancellationToken: cancellationToken);
    return Results.Ok(new IngestResponse(documents.Count, sections, embedded));
});

app.Run();

return 0;

static string DescribeIngestAuthFailure(IngestAuthOutcome outcome) => outcome switch
{
    IngestAuthOutcome.MissingHeaders => $"missing {HmacIngestVerifier.SignatureHeader} or {HmacIngestVerifier.TimestampHeader}",
    IngestAuthOutcome.BadTimestamp => $"{HmacIngestVerifier.TimestampHeader} is not Unix seconds",
    IngestAuthOutcome.TimestampOutsideWindow => "timestamp is outside the replay window",
    _ => "signature does not match",
};

static bool TryNormalizeIngestPath(string path, out string relativePath)
{
    var normalized = path.Replace('\\', '/');
    relativePath = normalized;
    if (normalized.StartsWith('/')
        || Path.IsPathRooted(path)
        || normalized.Split('/').Any(segment => segment == "..")
        || !normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    return true;
}

// Exposes Program to WebApplicationFactory<Program> in the test project.
public partial class Program
{
    /// <summary>Web-default JSON options (camelCase, case-insensitive) for ingest bodies.</summary>
    internal static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
}