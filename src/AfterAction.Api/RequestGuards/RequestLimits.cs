namespace AfterAction.Api.RequestGuards;

/// <summary>
/// Hard caps that keep the public endpoints' per-call cost bounded. Text is
/// rejected before any provider call; the body cap is enforced by Kestrel in
/// production and by <see cref="RequestBodyLimitMiddleware"/> under
/// WebApplicationFactory (TestServer does not run Kestrel limits).
/// </summary>
public static class RequestLimits
{
    /// <summary>Maximum characters accepted for a question or query.</summary>
    public const int MaxTextLength = 2000;

    /// <summary>Maximum accepted request body size, in bytes.</summary>
    public const int MaxRequestBodyBytes = 32 * 1024;
}