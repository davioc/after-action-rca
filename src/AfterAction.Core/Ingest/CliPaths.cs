namespace AfterAction.Core.Ingest;

/// <summary>
/// Shared path resolution for CLI verbs and the web host: lets
/// `dotnet run --project src/AfterAction.Api -- ingest` and the search
/// endpoint work from anywhere inside the repository.
/// </summary>
public static class CliPaths
{
    /// <summary>
    /// Uses --corpus when given; otherwise walks up from the current directory
    /// (at most 6 parents) looking for data/postmortems.
    /// </summary>
    public static string? ResolveCorpusDirectory(string? corpusArg)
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

    /// <summary>
    /// Resolution order: explicit --db; else next to the resolved corpus
    /// (data/afteraction.db); else the nearest existing data/afteraction.db
    /// walking up from the current directory; else data/afteraction.db below
    /// the current directory.
    /// </summary>
    public static string ResolveDatabasePath(string? corpusArg, string? dbArg)
    {
        if (dbArg is not null)
        {
            return Path.GetFullPath(dbArg);
        }

        var corpus = ResolveCorpusDirectory(corpusArg);
        if (corpus is not null)
        {
            return Path.GetFullPath(Path.Combine(corpus, "..", "afteraction.db"));
        }

        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (var depth = 0; depth < 6 && directory is not null; depth++)
        {
            var candidate = Path.Combine(directory.FullName, "data", "afteraction.db");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "data", "afteraction.db"));
    }
}