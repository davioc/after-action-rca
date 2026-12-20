namespace AfterAction.Core.Ingest;

/// <summary>
/// Storage abstraction for section chunks and their embeddings. Phase 10 adds
/// the Azure SQL Serverless implementation; SQLite stays the local and hermetic
/// test backend. Implementations open a connection per operation, so they are
/// safe to share across requests.
/// </summary>
public interface ISectionStore : IDisposable
{
    /// <summary>
    /// Replaces all stored sections for one file in a single transaction, so
    /// re-ingesting a document is idempotent and never duplicates rows.
    /// </summary>
    void ReplaceFileSections(string filePath, IEnumerable<SectionChunk> chunks);

    /// <summary>All stored sections, in corpus order.</summary>
    IReadOnlyList<SectionChunk> All();

    /// <summary>Number of stored sections.</summary>
    int Count();

    /// <summary>Sections that have no stored embedding yet, in corpus order.</summary>
    IReadOnlyList<(int Id, string Content)> GetUnembeddedSections();

    /// <summary>
    /// Persists embeddings for section rows in one transaction. Re-embedding a
    /// section replaces its previous vector.
    /// </summary>
    void UpsertEmbeddings(IReadOnlyList<SectionEmbedding> embeddings);

    /// <summary>All sections that have a stored embedding, in corpus order.</summary>
    IReadOnlyList<EmbeddedSection> GetEmbeddedSections();

    /// <summary>Number of stored embeddings.</summary>
    int CountEmbedded();

    /// <summary>Removes every stored embedding (sections keep their rows).</summary>
    void ClearEmbeddings();
}