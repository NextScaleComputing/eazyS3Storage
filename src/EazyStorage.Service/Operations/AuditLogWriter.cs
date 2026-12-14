using System.Diagnostics;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;

namespace EazyStorage.Service.Operations;

public interface IAuditLogWriter
{
    Task WriteAsync(
        string action,
        string? actor = null,
        Guid? bucketId = null,
        Guid? objectId = null,
        Guid? objectVersionId = null,
        string? details = null,
        CancellationToken cancellationToken = default);
}

public sealed class AuditLogWriter(
    StorageDbContext db,
    IHttpContextAccessor httpContextAccessor,
    ILogger<AuditLogWriter> logger) : IAuditLogWriter
{
    public async Task WriteAsync(
        string action,
        string? actor = null,
        Guid? bucketId = null,
        Guid? objectId = null,
        Guid? objectVersionId = null,
        string? details = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        var context = httpContextAccessor.HttpContext;
        var correlationId = Activity.Current?.TraceId.ToString();
        if (string.IsNullOrWhiteSpace(correlationId))
            correlationId = context?.TraceIdentifier;

        db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            Action = action,
            Actor = actor ?? context?.User.Identity?.Name,
            CorrelationId = correlationId,
            BucketId = bucketId,
            ObjectId = objectId,
            ObjectVersionId = objectVersionId,
            ClientIpAddress = context?.Connection.RemoteIpAddress?.ToString(),
            Details = details
        });

        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Audit event {AuditAction} recorded for actor {Actor}, bucket {BucketId}, object {ObjectId}, and version {ObjectVersionId} with correlation {CorrelationId}.",
            action, actor ?? context?.User.Identity?.Name, bucketId, objectId, objectVersionId, correlationId);
    }
}
