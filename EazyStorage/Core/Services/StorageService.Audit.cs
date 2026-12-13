using EazyStorage.Infrastructure.Entities;

namespace EazyStorage.Service.Core.Services;

public sealed partial class StorageService
{
    private AuditLog AddLifecycleAudit(string action, StoredObject storedObject, string? actor = null,
        string? details = null, Guid? versionId = null)
    {
        var message = $"Key={storedObject.Key}; {details}";
        var audit = new AuditLog
        {
            Id = Guid.NewGuid(),
            Action = action,
            Actor = actor ?? operationContext?.Actor ?? "system",
            BucketId = storedObject.BucketId,
            ObjectId = storedObject.Id,
            ObjectVersionId = versionId,
            CorrelationId = operationContext?.CorrelationId,
            ClientIpAddress = operationContext?.ClientIpAddress,
            Details = message[..Math.Min(message.Length, 2048)]
        };
        db.AuditLogs.Add(audit);
        return audit;
    }
}
