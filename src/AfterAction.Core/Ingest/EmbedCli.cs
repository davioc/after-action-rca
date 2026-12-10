using AfterAction.Core.Embeddings;

namespace AfterAction.Core.Ingest;

/// <summary>
/// The `afteraction embed` CLI verb: embeds every stored section that lacks a
/// vector (or all of them with --force) using the configured provider. The
/// deterministic stub is the only provider until Phase 4 adds Azure OpenAI.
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

        // Phase 4 swaps this for an Azure OpenAI provider behind IEmbeddingProvider.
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