using EazyStorage.Infrastructure.Data;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Core.Services;

public sealed partial class StorageService
{
    public async Task<bool> RestoreAsync(Guid bucketId, Guid objectId, CancellationToken cancellationToken)
    {
        using var mutation = await mutationLock.AcquireAsync(bucketId, cancellationToken);
        var existing = await db.Objects.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == objectId && x.BucketId == bucketId && x.DeletedUtc != null, cancellationToken);
        if (existing is null) return false;

        // A failed filesystem purge may have removed only some versions. Never expose an incomplete file.
        if (!await HasAllVersionFilesAsync(objectId, cancellationToken)) return false;

        var bucketName = await db.Buckets.Where(x => x.Id == bucketId).Select(x => x.Name).SingleAsync(cancellationToken);
        await RepairVersionMetadataAsync(objectId, bucketName, existing.Key, cancellationToken);
        existing.ParentObjectFolder = await ObjectFolderResolver.GetParentObjectFolderAsync(db, bucketId, existing.Key, cancellationToken);
        existing.DeletedUtc = null;
        AddLifecycleAudit("ObjectRestored", existing);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> PurgeAsync(Guid objectId, DateTime deletedBeforeUtc, CancellationToken cancellationToken) =>
        (await PurgeWithResultAsync(objectId, deletedBeforeUtc, cancellationToken)).ObjectsRemoved > 0;

    public async Task<CleanupResult> PurgeWithResultAsync(Guid objectId, DateTime deletedBeforeUtc, CancellationToken cancellationToken)
    {
        var bucketId = await db.Objects.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == objectId)
            .Select(x => (Guid?)x.BucketId)
            .SingleOrDefaultAsync(cancellationToken);
        if (bucketId is null) return default;

        using var mutation = await mutationLock.AcquireAsync(bucketId.Value, cancellationToken);
        var now = DateTime.UtcNow;
        var existing = await db.Objects.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == objectId && x.DeletedUtc != null && x.DeletedUtc <= deletedBeforeUtc, cancellationToken);
        if (existing is null || existing.IsActivelyProtected(now)) return default;
        var versions = await db.ObjectVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.StoredObjectId == objectId).Include(x => x.StorageLocations).ToListAsync(cancellationToken);
        var totalVersionBytes = versions.Sum(x => x.Size);
        var reclaimed = await RemoveVersionFilesAsync(existing.BucketId, versions, cancellationToken);
        try
        {
            var expired = db.Objects.IgnoreQueryFilters()
                .Where(x => x.Id == objectId
                    && !x.IsProtected
                    && (x.LockMode == Infrastructure.Entities.ObjectLockMode.None || x.RetainUntilUtc == null || x.RetainUntilUtc <= now)
                    && x.DeletedUtc != null && x.DeletedUtc <= deletedBeforeUtc);
            var removed = await CommitCleanupAsync(existing, "ObjectPurged", $"Versions={versions.Count}; ReclaimedBytes={reclaimed}", null, async () =>
            {
                await expired.ExecuteUpdateAsync(update => update.SetProperty(x => x.CurrentVersionId, (Guid?)null), cancellationToken);
                var count = await expired.ExecuteDeleteAsync(cancellationToken);
                if (count > 0 && totalVersionBytes > 0)
                {
                    await db.Buckets.Where(b => b.Id == existing.BucketId)
                        .ExecuteUpdateAsync(u => u.SetProperty(b => b.UsedBytes, b => b.UsedBytes > totalVersionBytes ? b.UsedBytes - totalVersionBytes : 0), cancellationToken);
                }
                return count;
            }, cancellationToken);
            return new CleanupResult(removed ? 1 : 0, 0, reclaimed);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new StorageCleanupException(new CleanupResult(0, 0, reclaimed), exception);
        }
    }

    private async Task RepairVersionMetadataAsync(Guid objectId, string bucketName, string key, CancellationToken cancellationToken)
    {
        var versions = await db.ObjectVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.StoredObjectId == objectId && x.PurgePendingUtc == null)
            .Include(x => x.StorageLocations)
            .ToListAsync(cancellationToken);
        foreach (var version in versions)
        {
            var committed = version.StorageLocations
                .Where(x => x.ReplicaState == Infrastructure.Entities.BlobReplicaState.Committed)
                .ToList();
            if (committed.Count == 0) continue;

            var stored = new EazyStorage.Service.Core.Interfaces.StoredFile(version.Size, version.BlobHash, version.Md5Hash);
            var metadata = await CreateMetadataAsync(bucketName, key, committed[0].PhysicalPath, stored, version, cancellationToken);
            var placements = committed.Select(x => new BlobPlacement(x.NodeId, x.PhysicalPath, x.ReplicaState)).ToList();
            await Router.WriteMetadataOnReplicasAsync(placements, metadata, cancellationToken);
        }
    }

    private async Task<bool> HasAllVersionFilesAsync(Guid objectId, CancellationToken cancellationToken)
    {
        var versions = await db.ObjectVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.StoredObjectId == objectId && x.PurgePendingUtc == null)
            .Include(x => x.StorageLocations)
            .ToListAsync(cancellationToken);
        foreach (var version in versions)
        {
            if (version.StorageLocations.Count == 0) return false;
            if (!await Router.ExistsOnAnyReplicaAsync(version, cancellationToken)) return false;
        }

        return true;
    }
}
