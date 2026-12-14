using System.Diagnostics;
using System.Globalization;

namespace EazyStorage.Service.Operations;

public sealed class ApiKeyAuditMiddleware(
    RequestDelegate next,
    IServiceScopeFactory scopeFactory,
    ILogger<ApiKeyAuditMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var failed = false;
        try
        {
            await next(context);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            if (ApiKeyActivity.GetVerified(context) is { } apiKey)
            {
                var status = context.RequestAborted.IsCancellationRequested ? 499
                    : failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
                var operation = context.Request.RouteValues["action"]?.ToString() ?? "S3Request";
                if (operation == "PutObject" && context.Request.Headers.ContainsKey("x-amz-copy-source"))
                    operation = "CopyObject";
                var path = context.Request.Path.Value ?? "/";
                if (path.Length > 1024) path = path[..1024] + "…";
                var duration = Stopwatch.GetElapsedTime(started).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture);
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await scope.ServiceProvider.GetRequiredService<IAuditLogWriter>().WriteAsync(
                        ApiKeyActivity.RequestAction,
                        actor: apiKey.AccessKey,
                        bucketId: apiKey.BucketId,
                        details: $"Operation={operation}; Method={context.Request.Method}; Status={status}; DurationMs={duration}; Path={path}",
                        cancellationToken: timeout.Token);
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Could not record API-key request activity for correlation {CorrelationId}.",
                        context.TraceIdentifier);
                }
            }
        }
    }
}
