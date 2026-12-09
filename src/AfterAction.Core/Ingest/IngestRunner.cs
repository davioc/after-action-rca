namespace AfterAction.Core.Ingest;

/// <summary>
/// Walks a markdown corpus directory, chunks every .md file, and persists the
/// sections through a <see cref="SqliteSectionStore"/>.
/// </summary>
public static class IngestRunner
{
    public static IReadOnlyList<string> FindCorpusFiles(string corpusDirectory) =>
        Directory
            .EnumerateFiles(corpusDirectory, "*.md", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Ingests every markdown file in the corpus. FilePath on each chunk is
    /// relative to the corpus root so stored citations stay stable.
    /// </summary>
    public static IReadOnlyList<SectionChunk> IngestDirectory(string corpusDirectory, SqliteSectionStore store)
    {
        var all = new List<SectionChunk>();
        foreach (var file in FindCorpusFiles(corpusDirectory))
        {
            var relativePath = Path.GetRelativePath(corpusDirectory, file);
            var chunks = MarkdownChunker.ChunkFile(relativePath, File.ReadAllText(file));
            store.ReplaceFileSections(relativePath, chunks);
            all.AddRange(chunks);
        }

        return all;
    }
}