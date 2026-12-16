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
    private readonly int _maxIngestRequestBodyBytes;

    public RequestBodyLimitMiddleware(RequestDelegate next, int maxRequestBodyBytes, int maxIngestRequestBodyBytes)
    {
        _next = next;
        _maxRequestBodyBytes = maxRequestBodyBytes;
        _maxIngestRequestBodyBytes = maxIngestRequestBodyBytes;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api/v1"))
        {
            // The ingest bridge carries bulk markdown, so it gets its own
            // larger cap; every other public endpoint keeps the small one.
            var cap = context.Request.Path.StartsWithSegments("/api/v1/ingest")
                ? _maxIngestRequestBodyBytes
                : _maxRequestBodyBytes;

            if (context.Request.ContentLength > cap)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "request body too large",
                    maxRequestBodyBytes = cap,
                });
                return;
            }
        }

        await _next(context);
    }
}