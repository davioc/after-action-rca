namespace AfterAction.Api.RequestGuards;

/// <summary>
/// Rejects oversized request bodies before they are read, so an abusive client
/// cannot push a multi-megabyte payload through to the provider pipeline.
/// Bodies without a Content-Length (chunked uploads) fall through to the
/// endpoint validation, which caps text length before any provider call.
/// </summary>
public sealed class RequestBodyLimitMiddleware
{
    private readonly RequestDelegate _next;
    private readonly int _maxRequestBodyBytes;

    public RequestBodyLimitMiddleware(RequestDelegate next, int maxRequestBodyBytes)
    {
        _next = next;
        _maxRequestBodyBytes = maxRequestBodyBytes;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api/v1")
            && context.Request.ContentLength > _maxRequestBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "request body too large",
                maxRequestBodyBytes = _maxRequestBodyBytes,
            });
            return;
        }

        await _next(context);
    }
}