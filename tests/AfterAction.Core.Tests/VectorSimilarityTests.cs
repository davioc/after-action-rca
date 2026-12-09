using AfterAction.Core.Retrieval;

namespace AfterAction.Core.Tests;

public sealed class VectorSimilarityTests
{
    [Fact]
    public void Cosine_IdenticalVectors_ScoresOne()
    {
        var vector = new float[] { 1f, 2f, 3f };
        Assert.Equal(1f, VectorSimilarity.Cosine(vector, vector), precision: 5);
    }

    [Fact]
    public void Cosine_OrthogonalVectors_ScoresZero()
    {
        Assert.Equal(0f, VectorSimilarity.Cosine(new float[] { 1f, 0f }, new float[] { 0f, 1f }), precision: 5);
    }

    [Fact]
    public void Cosine_OppositeVectors_ScoresMinusOne()
    {
        Assert.Equal(-1f, VectorSimilarity.Cosine(new float[] { 1f, 2f }, new float[] { -1f, -2f }), precision: 5);
    }

    [Fact]
    public void Cosine_ZeroVector_ScoresZero()
    {
        Assert.Equal(0f, VectorSimilarity.Cosine(new float[] { 0f, 0f }, new float[] { 1f, 1f }));
    }

    [Fact]
    public void Cosine_MismatchedDimensions_Throws()
    {
        Assert.Throws<ArgumentException>(() => VectorSimilarity.Cosine(new float[] { 1f }, new float[] { 1f, 2f }));
    }
}