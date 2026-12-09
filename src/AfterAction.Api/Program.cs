using AfterAction.Api.Contracts;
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

// Phase 2: the deterministic stub keeps search offline and reproducible;
// Phase 4 swaps in Azure OpenAI behind the same interface.
builder.Services.AddSingleton<IEmbeddingProvider>(_ => new StubEmbeddingProvider());
builder.Services.AddSingleton(sp => new SqliteSectionStore(
    sp.GetRequiredService<IConfiguration>()["AfterAction:DbPath"]
        ?? CliPaths.ResolveDatabasePath(corpusArg: null, dbArg: null)));
builder.Services.AddSingleton<SectionSearch>();

var app = builder.Build();

app.MapGet("/", () => "AfterAction - retrieval-augmented RCA agent. Search and ask endpoints land in Phase 2-3.");

app.MapPost("/api/v1/search", async (SearchRequest request, SectionSearch search, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Query))
    {
        return Results.BadRequest(new { error = "query is required" });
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