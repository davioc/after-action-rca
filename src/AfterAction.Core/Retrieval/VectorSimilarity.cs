namespace AfterAction.Core.Retrieval;

/// <summary>
/// Cosine similarity over embedding vectors. Vectors from the stub provider are
/// already L2-normalized, but the norm is recomputed here so any provider works.
/// </summary>
public static class VectorSimilarity
{
    /// <summary>
    /// Returns the cosine of the angle between two equally sized vectors.
    /// An empty vector or a zero-magnitude vector scores 0 (no signal).
    /// </summary>
    public static float Cosine(IReadOnlyList<float> a, IReadOnlyList<float> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (a.Count == 0 || b.Count == 0)
        {
            return 0f;
        }

        if (a.Count != b.Count)
        {
            throw new ArgumentException("Vectors must have the same dimension.", nameof(b));
        }

        var dot = 0.0;
        var normA = 0.0;
        var normB = 0.0;
        for (var i = 0; i < a.Count; i++)
        {
            dot += (double)a[i] * b[i];
            normA += (double)a[i] * a[i];
            normB += (double)b[i] * b[i];
        }

        if (normA <= 0 || normB <= 0)
        {
            return 0f;
        }

        return (float)(dot / (Math.Sqrt(normA) * Math.Sqrt(normB)));
    }
}