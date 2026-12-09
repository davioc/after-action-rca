using AfterAction.Core;

namespace AfterAction.Core.Tests;

/// <summary>
/// Phase 0 smoke test. Phase 1 replaces these with chunk-boundary tests
/// over the markdown corpus in data/postmortems.
/// </summary>
public class SmokeTests
{
    [Fact]
    public void Core_exposes_product_identity()
    {
        Assert.Equal("AfterAction", AfterActionInfo.Name);
        Assert.False(string.IsNullOrWhiteSpace(AfterActionInfo.Version));
    }
}