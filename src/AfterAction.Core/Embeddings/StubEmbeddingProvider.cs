using System.Security.Cryptography;
using System.Text;

namespace AfterAction.Core.Embeddings;

/// <summary>
/// Deterministic, offline embedding stub: a hashed bag-of-words projected into
/// a fixed-width vector and L2-normalized. The same input always yields the
/// same vector on any machine (SHA-256 based), which keeps tests hermetic and
/// ranking reproducible until the Azure OpenAI provider lands in Phase 4.
/// Texts sharing tokens score higher under cosine similarity, so retrieval
/// behaves sensibly for keyword-ish queries like "pool exhaustion".
/// </summary>
public sealed class StubEmbeddingProvider : IEmbeddingProvider
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "that", "this", "from", "have", "has", "was", "were",
        "are", "but", "not", "you", "all", "can", "out", "its", "our", "they", "them",
        "their", "about", "into", "over", "after", "before", "when", "then", "than",
        "each", "which", "what", "will", "would", "could", "should", "there", "here",
        "been", "being", "more", "most", "other", "some", "such", "only", "own", "same",
        "too", "very", "just", "also", "any", "who", "how", "why", "one", "two",
    };

    public string ProviderName => "stub";

    public string ModelName => "deterministic-hash-v1";

    public int Dimensions { get; }

    public StubEmbeddingProvider(int dimensions = 128)
    {
        if (dimensions <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dimensions), "Dimensions must be positive.");
        }

        Dimensions = dimensions;
    }

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);

        IReadOnlyList<float[]> vectors = texts.Select(Embed).ToList();
        return Task.FromResult(vectors);
    }

    private float[] Embed(string text)
    {
        var vector = new float[Dimensions];
        foreach (var token in Tokenize(text))
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            var value = BitConverter.ToUInt64(hash, 0);
            var dimension = (int)(value % (ulong)Dimensions);
            var sign = (value >> 63) == 0 ? 1f : -1f;
            vector[dimension] += sign;
        }

        Normalize(vector);
        return vector;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var token = new StringBuilder();
        foreach (var character in text.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                token.Append(character);
                continue;
            }

            if (token.Length > 0)
            {
                AddIfMeaningful(tokens, token.ToString());
                token.Clear();
            }
        }

        if (token.Length > 0)
        {
            AddIfMeaningful(tokens, token.ToString());
        }

        return tokens;
    }

    private static void AddIfMeaningful(List<string> tokens, string value)
    {
        // Skip short fragments and common stopwords so ranking tracks content words.
        if (value.Length >= 3 && !StopWords.Contains(value))
        {
            tokens.Add(value);
        }
    }

    private static void Normalize(float[] vector)
    {
        var sumOfSquares = 0.0;
        foreach (var component in vector)
        {
            sumOfSquares += (double)component * component;
        }

        if (sumOfSquares <= 0)
        {
            return; // No meaningful tokens: leave the zero vector, cosine against it scores 0.
        }

        var norm = Math.Sqrt(sumOfSquares);
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }
    }
}