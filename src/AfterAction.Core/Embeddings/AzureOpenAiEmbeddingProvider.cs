using System.ClientModel;
using Azure.AI.OpenAI;
using OpenAI.Embeddings;

namespace AfterAction.Core.Embeddings;

/// <summary>
/// Azure OpenAI embedding provider. Wraps the SDK behind IEmbeddingProvider so
/// the rest of the pipeline is unchanged when it replaces the deterministic
/// stub in Phase 4. Construction is offline-safe: no network until EmbedAsync.
/// </summary>
public sealed class AzureOpenAiEmbeddingProvider : IEmbeddingProvider
{
    private readonly EmbeddingClient _client;

    public AzureOpenAiEmbeddingProvider(string endpoint, string apiKey, string deploymentName, int dimensions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(deploymentName);
        ArgumentOutOfRangeException.ThrowIfLessThan(dimensions, 1);

        var openAiClient = new AzureOpenAIClient(new Uri(endpoint), new ApiKeyCredential(apiKey));
        _client = openAiClient.GetEmbeddingClient(deploymentName);

        ProviderName = "azure-openai";
        ModelName = deploymentName;
        Dimensions = dimensions;
    }

    public string ProviderName { get; }

    public string ModelName { get; }

    public int Dimensions { get; }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
        {
            return Array.Empty<float[]>();
        }

        ClientResult<OpenAIEmbeddingCollection> response =
            await _client.GenerateEmbeddingsAsync(texts, null, cancellationToken);

        var vectors = new List<float[]>();
        foreach (var embedding in response.Value)
        {
            vectors.Add(embedding.ToFloats().ToArray());
        }

        if (vectors.Count != texts.Count)
        {
            throw new InvalidOperationException(
                $"Azure OpenAI returned {vectors.Count} embeddings for {texts.Count} inputs.");
        }

        return vectors;
    }
}