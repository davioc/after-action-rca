using AfterAction.Core.Ingest;

namespace AfterAction.Core.Embeddings;

/// <summary>
/// Orchestrates embedding: finds sections that lack a stored vector, embeds
/// them in one provider batch, and persists the results. Re-running is
/// incremental by default; <c>force</c> clears and re-embeds everything.
/// </summary>
public static class EmbeddingRunner
{
    public static async Task<int> EmbedMissingAsync(
        SqliteSectionStore store,
        IEmbeddingProvider provider,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(provider);

        if (force)
        {
            store.ClearEmbeddings();
        }

        var unembedded = store.GetUnembeddedSections();
        if (unembedded.Count == 0)
        {
            return 0;
        }

        var texts = unembedded.Select(entry => entry.Content).ToList();
        var vectors = await provider.EmbedAsync(texts, cancellationToken);

        if (vectors.Count != texts.Count)
        {
            throw new InvalidOperationException(
                $"Provider '{provider.ProviderName}' returned {vectors.Count} vectors for {texts.Count} texts.");
        }

        var embeddings = unembedded
            .Select((entry, index) => new SectionEmbedding(entry.Id, provider.ProviderName, provider.ModelName, vectors[index]))
            .ToList();

        store.UpsertEmbeddings(embeddings);
        return embeddings.Count;
    }
}