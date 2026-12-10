using AfterAction.Core.Embeddings;

namespace AfterAction.Core.Ingest;

/// <summary>
/// The `afteraction embed` CLI verb: embeds every stored section that lacks a
/// vector (or all of them with --force). The CLI stays on the deterministic
/// stub so the verb works offline; the web host swaps in Azure OpenAI via
/// configuration (Phase 4).
/// </summary>
public static class EmbedCli
{
    public static async Task<int> RunAsync(string[] args)
    {
        string? dbArg = null;
        var force = false;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--db" when i + 1 < args.Length:
                    dbArg = args[++i];
                    break;
                case "--force":
                    force = true;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete option: {args[i]}");
                    return 1;
            }
        }

        var dbPath = CliPaths.ResolveDatabasePath(corpusArg: null, dbArg);
        if (!File.Exists(dbPath))
        {
            Console.Error.WriteLine($"No database found at {dbPath}. Run the `ingest` verb first.");
            return 1;
        }

        using var store = new SqliteSectionStore(dbPath);

        // The CLI verb stays on the stub so it works offline; the web host
        // resolves IEmbeddingProvider from configuration instead.
        var provider = new StubEmbeddingProvider();

        var embedded = await EmbeddingRunner.EmbedMissingAsync(store, provider, force);
        if (embedded == 0)
        {
            Console.WriteLine($"All {store.CountEmbedded()} sections already embedded in {dbPath} (use --force to re-embed).");
        }
        else
        {
            Console.WriteLine($"Embedded {embedded} new sections into {dbPath} using {provider.ProviderName}/{provider.ModelName} ({store.CountEmbedded()} total).");
        }

        return 0;
    }
}