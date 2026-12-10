using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;

namespace AfterAction.Core.Retrieval;

/// <summary>One ranked hit with everything a caller needs to cite it.</summary>
public sealed record SearchResult(
    int Rank,
    float Score,
    string FilePath,
    string Title,
    string Heading,
    string? Date,
    string Excerpt);

/// <summary>
/// Top-k retrieval over embedded sections: embeds the query, scores it against
/// every stored vector with cosine similarity, and returns the best matches
/// with citation fields (path, title, heading, date). Phase 4 moves this to
/// Azure AI Search behind the same shape.
/// </summary>
public sealed class SectionSearch
{
    private const int ExcerptLength = 240;

    private readonly SqliteSectionStore _store;
    private readonly IEmbeddingProvider _provider;

    public SectionSearch(SqliteSectionStore store, IEmbeddingProvider provider)
    {
        _store = store;
        _provider = provider;
    }

    public async Task<IReadOnlyList<SearchResult>> SearchAsync(
        string query,
        int topK,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        var queryVectors = await _provider.EmbedAsync(new[] { query }, cancellationToken);
        if (queryVectors.Count != 1)
        {
            throw new InvalidOperationException("Provider returned no vector for the query.");
        }

        var queryVector = queryVectors[0];

        return _store.GetEmbeddedSections()
            .Select(embedded => new
            {
                embedded,
                Score = VectorSimilarity.Cosine(queryVector, embedded.Vector),
            })
            .Where(candidate => candidate.Score > 0f)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.embedded.Section.FilePath, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.embedded.Section.Ordinal)
            .Take(topK)
            .Select((candidate, index) => new SearchResult(
                Rank: index + 1,
                Score: candidate.Score,
                FilePath: candidate.embedded.Section.FilePath,
                Title: candidate.embedded.Section.Title,
                Heading: candidate.embedded.Section.Heading,
                Date: candidate.embedded.Section.Date,
                Excerpt: BuildExcerpt(candidate.embedded.Section.Content)))
            .ToList();
    }

    private static string BuildExcerpt(string content)
    {
        var trimmed = content.Trim();
        return trimmed.Length <= ExcerptLength ? trimmed : string.Concat(trimmed.AsSpan(0, ExcerptLength), "...");
    }
}