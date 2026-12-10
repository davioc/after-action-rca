namespace AfterAction.Core.Ingest;

/// <summary>
/// The `afteraction ingest` CLI verb: resolves the corpus and database paths,
/// runs the ingest, and lists the resulting sections. Returns a process exit
/// code so the host can decide whether to start the web server instead.
/// </summary>
public static class IngestCli
{
    public static int Run(string[] args)
    {
        string? corpusArg = null;
        string? dbArg = null;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--corpus" when i + 1 < args.Length:
                    corpusArg = args[++i];
                    break;
                case "--db" when i + 1 < args.Length:
                    dbArg = args[++i];
                    break;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete option: {args[i]}");
                    return 1;
            }
        }

        var corpusDirectory = CliPaths.ResolveCorpusDirectory(corpusArg);
        if (corpusDirectory is null)
        {
            Console.Error.WriteLine(
                "Corpus directory not found. Pass --corpus <dir>, or run from the repository " +
                "root that contains data/postmortems.");
            return 1;
        }

        var dbPath = CliPaths.ResolveDatabasePath(corpusArg, dbArg);

        using var store = new SqliteSectionStore(dbPath);
        var sections = IngestRunner.IngestDirectory(corpusDirectory, store);

        Console.WriteLine($"Ingested {sections.Count} sections into {dbPath}");
        Console.WriteLine($"Corpus: {corpusDirectory}");
        Console.WriteLine();
        foreach (var section in sections)
        {
            var date = section.Date ?? "undated";
            Console.WriteLine($"[{section.Ordinal:00}] {section.FilePath} :: {section.Heading} ({date}) - {section.Content.Length} chars");
        }

        return 0;
    }
}