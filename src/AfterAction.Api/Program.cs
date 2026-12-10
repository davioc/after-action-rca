using AfterAction.Api.Contracts;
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
// public endpoints. The middleware below enforces the same cap under
// WebApplicationFactory, where TestServer does not run Kestrel limits.
builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = RequestLimits.MaxRequestBodyBytes);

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

// Container Apps has an ephemeral filesystem. When AutoIngest is on, build the
// database from the corpus shipped in the image before accepting traffic, so a
// cold start is self-healing. Opt-in: tests and local runs keep their own db.
if (builder.Configuration.GetValue<bool>("AfterAction:AutoIngest"))
{
    var dbPath = builder.Configuration["AfterAction:DbPath"] ?? CliPaths.ResolveDatabasePath(corpusArg: null, dbArg: null);
    if (!File.Exists(dbPath))
    {
        var corpus = CliPaths.ResolveCorpusDirectory(corpusArg: null);
        using var ingestStore = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, ingestStore);
        EmbeddingRunner.EmbedMissingAsync(ingestStore, embeddingProvider).GetAwaiter().GetResult();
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
app.UseMiddleware<RequestBodyLimitMiddleware>(RequestLimits.MaxRequestBodyBytes);

app.MapGet("/", () => "AfterAction - retrieval-augmented RCA agent. Try POST /api/v1/search and POST /api/v1/ask.");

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

app.Run();

return 0;

// Exposes Program to WebApplicationFactory<Program> in the test project.
public partial class Program;