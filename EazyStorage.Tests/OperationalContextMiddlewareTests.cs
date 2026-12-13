using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EazyStorage.Tests;

public sealed class OperationalContextMiddlewareTests
{
    [Fact]
    public async Task AbortedRequestIsMarked499AndCancellationStillPropagates()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var context = new DefaultHttpContext { RequestAborted = source.Token };
        context.Request.Headers["X-Correlation-ID"] = "canceled-request";
        var exception = new OperationCanceledException(source.Token);
        var middleware = new OperationalContextMiddleware(
            _ => Task.FromException(exception), NullLogger<OperationalContextMiddleware>.Instance);

        var thrown = await Assert.ThrowsAsync<OperationCanceledException>(() => middleware.InvokeAsync(context));

        Assert.Same(exception, thrown);
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
        Assert.Equal("canceled-request", context.Response.Headers["X-Correlation-ID"].ToString());
        Assert.Equal(0, context.Response.Body.Length);
    }

    [Fact]
    public async Task CancellationWithoutRequestAbortIsNotClassifiedAsClientCancellation()
    {
        var context = new DefaultHttpContext();
        var exception = new OperationCanceledException();
        var middleware = new OperationalContextMiddleware(
            _ => Task.FromException(exception), NullLogger<OperationalContextMiddleware>.Instance);

        var thrown = await Assert.ThrowsAsync<OperationCanceledException>(() => middleware.InvokeAsync(context));

        Assert.Same(exception, thrown);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task SuccessfulRequestPreservesItsStatus()
    {
        var context = new DefaultHttpContext();
        var middleware = new OperationalContextMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status302Found;
            return Task.CompletedTask;
        }, NullLogger<OperationalContextMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(context.Response.Headers["X-Correlation-ID"].ToString()));
    }
}
