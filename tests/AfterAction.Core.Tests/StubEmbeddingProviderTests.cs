using AfterAction.Core.Embeddings;
using AfterAction.Core.Retrieval;

namespace AfterAction.Core.Tests;

public sealed class StubEmbeddingProviderTests
{
    [Fact]
    public async Task EmbedAsync_IsDeterministicAcrossCalls()
    {
        var provider = new StubEmbeddingProvider();
        var first = await provider.EmbedAsync(new[] { "connection pool exhaustion during deploy" });
        var second = await provider.EmbedAsync(new[] { "connection pool exhaustion during deploy" });

        Assert.Equal(first[0], second[0]);
    }

    [Fact]
    public async Task EmbedAsync_IsIndependentOfBatchPosition()
    {
        var provider = new StubEmbeddingProvider();
        var alone = await provider.EmbedAsync(new[] { "webhook retry storm" });
        var batched = await provider.EmbedAsync(new[] { "unrelated text about dns", "webhook retry storm" });

        Assert.Equal(alone[0], batched[1]);
    }

    [Fact]
    public async Task EmbedAsync_NormalizesNonEmptyVectors()
    {
        var provider = new StubEmbeddingProvider();
        var vectors = await provider.EmbedAsync(new[] { "pool exhaustion root cause" });

        var norm = Math.Sqrt(vectors[0].Sum(component => (double)component * component));
        Assert.True(Math.Abs(norm - 1.0) < 1e-4, $"Expected unit norm but got {norm}.");
    }

    [Fact]
    public async Task EmbedAsync_ProducesZeroVectorForTokenlessText()
    {
        var provider = new StubEmbeddingProvider();
        var vectors = await provider.EmbedAsync(new[] { string.Empty, "   ", "the and for" });

        Assert.All(vectors, vector => Assert.All(vector, component => Assert.Equal(0f, component)));
    }

    [Fact]
    public async Task EmbedAsync_ScoresSharedTokensHigherThanUnrelatedText()
    {
        var provider = new StubEmbeddingProvider();
        var query = await provider.EmbedAsync(new[] { "connection pool exhaustion" });
        var related = await provider.EmbedAsync(new[] { "The database connection pool was exhausted by leaked connections." });
        var unrelated = await provider.EmbedAsync(new[] { "A CNAME typo delayed notifications failover." });

        var relatedScore = VectorSimilarity.Cosine(query[0], related[0]);
        var unrelatedScore = VectorSimilarity.Cosine(query[0], unrelated[0]);

        Assert.True(relatedScore > unrelatedScore, $"Expected {relatedScore} > {unrelatedScore}.");
        Assert.True(relatedScore > 0f);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveDimensions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StubEmbeddingProvider(0));
    }
}