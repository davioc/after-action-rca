using AfterAction.Core.Ingest;

// CLI verbs run without starting the web host:
//   dotnet run --project src/AfterAction.Api -- ingest [--corpus <dir>] [--db <path>]
if (args.Length > 0 && args[0].Equals("ingest", StringComparison.OrdinalIgnoreCase))
{
    return IngestCli.Run(args);
}

var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

// Phase 0 placeholder. Phase 2 adds POST /api/v1/search, Phase 3 adds POST /api/v1/ask.
app.MapGet("/", () => "AfterAction - retrieval-augmented RCA agent. Search and ask endpoints land in Phase 2-3.");

app.Run();

return 0;