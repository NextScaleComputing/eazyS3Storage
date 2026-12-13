using System.Diagnostics;

namespace EazyStorage.Service.Operations;

public sealed class OperationalContextMiddleware(RequestDelegate next, ILogger<OperationalContextMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers["X-Correlation-ID"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId))
            correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

        context.Response.Headers["X-Correlation-ID"] = correlationId;
        var stopwatch = Stopwatch.StartNew();
        var requestCanceled = false;

        using (logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = correlationId,
            ["RequestMethod"] = context.Request.Method,
            ["RequestPath"] = context.Request.Path.Value
        }))
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                requestCanceled = true;
                // Match the outer exception handler without writing to a disconnected client.
                if (!context.Response.HasStarted)
                    context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
                throw;
            }
            finally
            {
                stopwatch.Stop();
                OperationalTelemetry.OperationDurationMilliseconds.Record(stopwatch.Elapsed.TotalMilliseconds,
                    new KeyValuePair<string, object?>("operation", "http.request"),
                    new KeyValuePair<string, object?>("http.route", context.Request.Path.Value));
                if (requestCanceled)
                    logger.LogInformation("Request canceled by the client after {ElapsedMilliseconds}ms.",
                        stopwatch.Elapsed.TotalMilliseconds);
                else
                    logger.LogInformation(
                        "Request completed with status {StatusCode} in {ElapsedMilliseconds}ms.",
                        context.Response.StatusCode,
                        stopwatch.Elapsed.TotalMilliseconds);
            }
        }
    }
}
