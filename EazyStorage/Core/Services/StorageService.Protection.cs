using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Core.Services;

public sealed partial class StorageService
{
    public async Task<bool> SetProtectionAsync(Guid bucketId, Guid objectId, bool isProtected, string reason, CancellationToken cancellationToken)
    {
        if (operationContext?.IsAdministrator != true)
            throw new UnauthorizedAccessException("Only an administrator can change file protection.");
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        reason = reason.Trim();
        if (reason.Length > 512) throw new ArgumentException("The protection reason must not exceed 512 characters.", nameof(reason));

        using var mutation = await mutationLock.AcquireAsync(bucketId, cancellationToken);
        var existing = await db.Objects.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == objectId && x.BucketId == bucketId, cancellationToken);
        if (existing is null) return false;
        await db.Entry(existing).ReloadAsync(cancellationToken);
        var now = DateTime.UtcNow;

        if (!isProtected && existing.IsUnderComplianceLock(now))
            throw new StorageProtectionConflictException($"Object is under WORM Compliance lock until {existing.RetainUntilUtc:u} and cannot be unlocked early.");

        if (existing.IsProtected == isProtected) return true;
        if (isProtected)
        {
            if (existing.DeletedUtc is not null)
                throw new StorageProtectionConflictException("Restore the recycled file before enabling protection.");
            if (await db.ObjectVersions.IgnoreQueryFilters().AnyAsync(x => x.StoredObjectId == objectId && x.PurgePendingUtc != null, cancellationToken))
                throw new StorageProtectionConflictException("Historical versions are already queued for removal. Let cleanup finish before enabling protection.");
        }

        existing.IsProtected = isProtected;
        existing.ProtectionChangedUtc = now;
        existing.ProtectionChangedBy = operationContext.Actor;
        existing.ProtectionReason = reason;
        AddLifecycleAudit(isProtected ? "ObjectProtectionEnabled" : "ObjectProtectionDisabled", existing, details: $"Reason={reason}");
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> SetObjectLockAsync(
        Guid bucketId,
        Guid objectId,
        ObjectLockMode lockMode,
        DateTime? retainUntilUtc,
        string reason,
        CancellationToken cancellationToken)
    {
        if (operationContext?.IsAdministrator != true)
            throw new UnauthorizedAccessException("Only an administrator can change WORM object lock settings.");
        if (!Enum.IsDefined(lockMode))
            throw new ArgumentException("Invalid object lock mode.", nameof(lockMode));
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        reason = reason.Trim();
        if (reason.Length > 512)
            throw new ArgumentException("The lock reason must not exceed 512 characters.", nameof(reason));

        var normalizedRetain = retainUntilUtc switch
        {
            null => (DateTime?)null,
            { Kind: DateTimeKind.Utc } utc => utc,
            { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
            var unspecified => DateTime.SpecifyKind(unspecified.Value, DateTimeKind.Utc)
        };

        var now = DateTime.UtcNow;
        if (lockMode != ObjectLockMode.None && (normalizedRetain is null || normalizedRetain <= now))
            throw new ArgumentException("A future RetainUntilUtc timestamp is required when enabling Governance or Compliance lock.", nameof(retainUntilUtc));

        using var mutation = await mutationLock.AcquireAsync(bucketId, cancellationToken);
        var existing = await db.Objects.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == objectId && x.BucketId == bucketId, cancellationToken);
        if (existing is null) return false;
        await db.Entry(existing).ReloadAsync(cancellationToken);

        if (existing.IsUnderComplianceLock(now))
        {
            if (lockMode != ObjectLockMode.Compliance || normalizedRetain is null || normalizedRetain < existing.RetainUntilUtc)
                throw new StorageProtectionConflictException($"Object is under WORM Compliance lock until {existing.RetainUntilUtc:u}. Compliance locks can only be extended, never shortened or removed.");
        }

        if (lockMode != ObjectLockMode.None)
        {
            if (existing.DeletedUtc is not null)
                throw new StorageProtectionConflictException("Restore the recycled file before enabling object lock.");
            if (await db.ObjectVersions.IgnoreQueryFilters().AnyAsync(x => x.StoredObjectId == objectId && x.PurgePendingUtc != null, cancellationToken))
                throw new StorageProtectionConflictException("Historical versions are already queued for removal. Let cleanup finish before enabling object lock.");
        }

        existing.LockMode = lockMode;
        existing.RetainUntilUtc = lockMode == ObjectLockMode.None ? null : normalizedRetain;
        existing.ProtectionChangedUtc = now;
        existing.ProtectionChangedBy = operationContext.Actor;
        existing.ProtectionReason = reason;
        AddLifecycleAudit(
            "ObjectLockUpdated",
            existing,
            details: $"Mode={lockMode}; RetainUntilUtc={existing.RetainUntilUtc?.ToString("O") ?? "None"}; Reason={reason}");
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
