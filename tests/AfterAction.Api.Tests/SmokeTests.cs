using AfterAction.Core;

namespace AfterAction.Api.Tests;

/// <summary>
/// Phase 0 smoke test. Phase 3 adds in-memory endpoint tests for /api/v1/ask
/// with an offline mock provider (hermetic tests rule: no ambient env, no .env).
/// </summary>
public class SmokeTests
{
    [Fact]
    public void Api_can_reference_core()
    {
        Assert.Equal("AfterAction", AfterActionInfo.Name);
    }
}