using System.Collections.Concurrent;
using System.Text.Json;

namespace AfterAction.Api.RateLimiting;

/// <summary>
/// Fixed-window rate limiter, per client IP, for /api/v1 endpoints. Counts
/// independently per replica: Container Apps may scale out, so this is a
/// runaway-client guard, not a distributed quota (see docs/deploy.md).
/// PermitLimit &lt;= 0 disables limiting. Only /api/v1 paths are limited;
/// the root page stays open.
/// </summary>
public sealed class RateLimiterMiddleware
{
    private const string ApiPrefix = "/api/v1";

    private readonly RequestDelegate _next;
    private readonly int _permitLimit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, WindowState> _windows = new();

    public RateLimiterMiddleware(RequestDelegate next, int permitLimit, TimeSpan window, TimeProvider clock)
    {
        _next = next;
        _permitLimit = permitLimit;
        _window = window;
        _clock = clock;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (_permitLimit <= 0 || !context.Request.Path.StartsWithSegments(ApiPrefix))
        {
            await _next(context);
            return;
        }

        var key = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var now = _clock.GetUtcNow();

        var state = _windows.AddOrUpdate(
            key,
            _ => new WindowState(now, 1),
            (_, existing) => now - existing.WindowStart < _window
                ? existing with { Count = existing.Count + 1 }
                : new WindowState(now, 1));

        if (state.Count > _permitLimit)
        {
            var retryAfter = _window - (now - state.WindowStart);
            var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));

            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = retryAfterSeconds.ToString();
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(JsonSerializer.Serialize(new
            {
                error = "rate limit exceeded",
                retryAfterSeconds,
            }));
            return;
        }

        await _next(context);
    }

    private readonly record struct WindowState(DateTimeOffset WindowStart, int Count);
}