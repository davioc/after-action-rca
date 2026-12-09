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

        var corpusDirectory = ResolveCorpusDirectory(corpusArg);
        if (corpusDirectory is null)
        {
            Console.Error.WriteLine(
                "Corpus directory not found. Pass --corpus <dir>, or run from the repository " +
                "root that contains data/postmortems.");
            return 1;
        }

        var dbPath = Path.GetFullPath(dbArg ?? Path.Combine(corpusDirectory, "..", "afteraction.db"));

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

    /// <summary>
    /// Uses --corpus when given; otherwise walks up from the current directory
    /// looking for data/postmortems so `dotnet run --project src/AfterAction.Api -- ingest`
    /// works from anywhere inside the repo.
    /// </summary>
    private static string? ResolveCorpusDirectory(string? corpusArg)
    {
        if (corpusArg is not null)
        {
            return Directory.Exists(corpusArg) ? Path.GetFullPath(corpusArg) : null;
        }

        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (var depth = 0; depth < 6 && directory is not null; depth++)
        {
            var candidate = Path.Combine(directory.FullName, "data", "postmortems");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}