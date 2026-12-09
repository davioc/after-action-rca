namespace AfterAction.Core.Embeddings;

/// <summary>
/// Turns text into fixed-width vectors for retrieval. The deterministic local
/// stub keeps tests offline and reproducible; Phase 4 adds an Azure OpenAI
/// provider behind this same interface.
/// </summary>
public interface IEmbeddingProvider
{
    /// <summary>Stable identifier for the embedding family, e.g. "stub".</summary>
    string ProviderName { get; }

    /// <summary>Stable identifier for the exact model/stub version.</summary>
    string ModelName { get; }

    /// <summary>Width of every vector this provider emits.</summary>
    int Dimensions { get; }

    /// <summary>Embeds each text in order; result count matches input count.</summary>
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}