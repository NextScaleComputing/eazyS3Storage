using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EazyStorage.Tests;

public sealed class ApiKeyAuditTests
{
    [Theory]
    [InlineData("PUT", "PutObject", 200)]
    [InlineData("GET", "GetObject", 200)]
    [InlineData("HEAD", "HeadObject", 404)]
    [InlineData("GET", "ListObjects", 200)]
    [InlineData("DELETE", "DeleteObject", 204)]
    [InlineData("POST", "DeleteObjects", 200)]
    [InlineData("PUT", "PutObject", 403)]
    public async Task VerifiedRequestsRecordKeyOperationAndOutcome(string method, string operation, int status)
    {
        var writer = new RecordingWriter();
        using var services = Services(writer);
        var context = Context(method, operation);
        var bucketId = Guid.NewGuid();
        var middleware = Middleware(services, ctx =>
        {
            ApiKeyActivity.MarkVerified(ctx, "test-key", bucketId);
            ctx.Response.StatusCode = status;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        var entry = Assert.Single(writer.Entries);
        Assert.Equal(ApiKeyActivity.RequestAction, entry.Action);
        Assert.Equal("test-key", entry.Actor);
        Assert.Equal(bucketId, entry.BucketId);
        Assert.Contains($"Operation={operation}", entry.Details);
        Assert.Contains($"Method={method}", entry.Details);
        Assert.Contains($"Status={status}", entry.Details);
        Assert.Contains("Path=/bucket/file.txt", entry.Details);
    }

    [Fact]
    public async Task CopyIsIdentifiedWithoutRecordingCredentialsQueryOrBody()
    {
        var writer = new RecordingWriter();
        using var services = Services(writer);
        var context = Context("PUT", "PutObject");
        context.Request.Headers["x-amz-copy-source"] = "/bucket/source.txt";
        context.Request.Headers.Authorization = "secret-authorization";
        context.Request.QueryString = new QueryString("?X-Amz-Signature=secret-signature");
        context.Request.Body = new MemoryStream("secret-body"u8.ToArray());
        var middleware = Middleware(services, ctx =>
        {
            ApiKeyActivity.MarkVerified(ctx, "test-key", Guid.NewGuid());
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        var entry = Assert.Single(writer.Entries);
        Assert.Contains("Operation=CopyObject", entry.Details);
        Assert.DoesNotContain("secret-", entry.Details);
    }

    [Fact]
    public async Task UnverifiedRequestsCannotImpersonateAnApiKey()
    {
        var writer = new RecordingWriter();
        using var services = Services(writer);
        var context = Context("DELETE", "DeleteObject");
        context.Request.Headers.Authorization = "AWS4-HMAC-SHA256 Credential=test-key/fake";
        await Middleware(services, _ => Task.CompletedTask).InvokeAsync(context);
        Assert.Empty(writer.Entries);
    }

    [Fact]
    public async Task ExceptionsAreRecordedAndRethrown()
    {
        var writer = new RecordingWriter();
        using var services = Services(writer);
        var middleware = Middleware(services, ctx =>
        {
            ApiKeyActivity.MarkVerified(ctx, "test-key", Guid.NewGuid());
            throw new IOException("Injected storage failure");
        });

        await Assert.ThrowsAsync<IOException>(() => middleware.InvokeAsync(Context("PUT", "PutObject")));
        Assert.Contains("Status=500", Assert.Single(writer.Entries).Details);
    }

    [Fact]
    public async Task CancelledRequestStillRecordsActivityWithIndependentToken()
    {
        var writer = new RecordingWriter();
        using var services = Services(writer);
        using var cancellation = new CancellationTokenSource();
        var context = Context("GET", "GetObject");
        context.RequestAborted = cancellation.Token;
        var middleware = Middleware(services, ctx =>
        {
            ApiKeyActivity.MarkVerified(ctx, "test-key", Guid.NewGuid());
            cancellation.Cancel();
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
        Assert.Contains("Status=499", Assert.Single(writer.Entries).Details);
    }

    [Fact]
    public async Task AuditFailureDoesNotChangeSuccessfulResponse()
    {
        var writer = new RecordingWriter { Fail = true };
        using var services = Services(writer);
        var context = Context("DELETE", "DeleteObject");
        await Middleware(services, ctx =>
        {
            ApiKeyActivity.MarkVerified(ctx, "test-key", Guid.NewGuid());
            ctx.Response.StatusCode = 204;
            return Task.CompletedTask;
        }).InvokeAsync(context);
        Assert.Equal(204, context.Response.StatusCode);
    }

    [Fact]
    public async Task LongPathsFitAuditDetailsColumn()
    {
        var writer = new RecordingWriter();
        using var services = Services(writer);
        var context = Context("GET", "GetObject");
        context.Request.Path = "/bucket/" + new string('x', 3000);
        await Middleware(services, ctx =>
        {
            ApiKeyActivity.MarkVerified(ctx, "test-key", Guid.NewGuid());
            return Task.CompletedTask;
        }).InvokeAsync(context);
        Assert.True(Assert.Single(writer.Entries).Details!.Length <= 2048);
    }

    [Theory]
    [InlineData("ApiKeyRequest", true)]
    [InlineData("ApiObjectUpload", true)]
    [InlineData("UserLogin", false)]
    [InlineData("ObjectPurged", false)]
    public void ActivityClassificationExcludesUnrelatedAudits(string action, bool expected)
    {
        Assert.Equal(expected, ApiKeyActivity.IsActivity.Compile()(new AuditLog { Action = action }));
    }

    private static DefaultHttpContext Context(string method, string operation)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = "/bucket/file.txt";
        context.Request.RouteValues["action"] = operation;
        return context;
    }

    private static ServiceProvider Services(RecordingWriter writer) =>
        new ServiceCollection().AddSingleton<IAuditLogWriter>(writer).BuildServiceProvider();

    private static ApiKeyAuditMiddleware Middleware(ServiceProvider services, RequestDelegate next) =>
        new(next, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ApiKeyAuditMiddleware>.Instance);

    private sealed class RecordingWriter : IAuditLogWriter
    {
        public bool Fail { get; init; }
        public List<AuditLog> Entries { get; } = [];

        public Task WriteAsync(string action, string? actor = null, Guid? bucketId = null, Guid? objectId = null,
            Guid? objectVersionId = null, string? details = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Fail) throw new IOException("Injected audit failure");
            Entries.Add(new AuditLog { Action = action, Actor = actor, BucketId = bucketId, Details = details });
            return Task.CompletedTask;
        }
    }
}
