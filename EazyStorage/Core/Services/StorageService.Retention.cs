using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Core.Services;

public sealed partial class StorageService
{
    public async Task<CleanupResult> PruneVersionsAsync(Guid objectId, DateTime recentCutoffUtc,
        int recentLimit, int olderLimit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(recentLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(olderLimit, 1);
        var bucketId = await db.Objects.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == objectId)
            .Select(x => (Guid?)x.BucketId)
            .SingleOrDefaultAsync(cancellationToken);
        if (bucketId is null) return default;

        using var mutation = await mutationLock.AcquireAsync(bucketId.Value, cancellationToken);
        var now = DateTime.UtcNow;
        var existing = await db.Objects.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == objectId, cancellationToken);
        if (existing is null || existing.IsActivelyProtected(now)) return default;
        var versions = await db.ObjectVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.StoredObjectId == objectId)
            .Include(x => x.StorageLocations)
            .OrderByDescending(x => x.CreatedUtc).ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        var keep = versions.Where(x => x.PurgePendingUtc == null)
            .GroupBy(x => x.CreatedUtc >= recentCutoffUtc)
            .SelectMany(group => group.OrderByDescending(x => x.Id == existing.CurrentVersionId)
                .ThenByDescending(x => x.CreatedUtc).ThenByDescending(x => x.Id)
                .Take(group.Key ? recentLimit : olderLimit))
            .Select(x => x.Id).ToHashSet();
        var remove = versions.Where(x => x.Id != existing.CurrentVersionId
            && (x.PurgePendingUtc != null || (existing.DeletedUtc == null && !keep.Contains(x.Id)))).ToList();
        if (remove.Count == 0) return default;

        // Persist intent before touching blobs. Interrupted historical deletions remain hidden and retryable.
        var ids = remove.Select(x => x.Id).ToArray();
        await db.ObjectVersions.IgnoreQueryFilters().Where(x => ids.Contains(x.Id) && x.PurgePendingUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.PurgePendingUtc, (DateTime?)DateTime.UtcNow), cancellationToken);
        var completed = new CleanupResult();
        foreach (var version in remove)
        {
            long reclaimed = 0;
            try
            {
                reclaimed = await RemoveVersionFilesAsync(existing.BucketId, [version], cancellationToken);
                var removed = await CommitCleanupAsync(existing, "ObjectVersionPruned",
                    $"CreatedUtc={version.CreatedUtc:O}; ReclaimedBytes={reclaimed}", version.Id,
                    async () =>
                    {
                        var deleted = await db.ObjectVersions.IgnoreQueryFilters()
                            .Where(x => x.Id == version.Id && x.PurgePendingUtc != null && !x.StoredObject!.IsProtected
                                && (x.StoredObject!.LockMode == Infrastructure.Entities.ObjectLockMode.None || x.StoredObject!.RetainUntilUtc == null || x.StoredObject!.RetainUntilUtc <= now))
                            .ExecuteDeleteAsync(cancellationToken);
                        if (deleted > 0 && version.Size > 0)
                        {
                            await db.Buckets.Where(b => b.Id == existing.BucketId)
                                .ExecuteUpdateAsync(u => u.SetProperty(b => b.UsedBytes, b => b.UsedBytes > version.Size ? b.UsedBytes - version.Size : 0), cancellationToken);
                        }
                        return deleted;
                    }, cancellationToken);
                completed += new CleanupResult(0, removed ? 1 : 0, reclaimed);
            }
            catch (StorageCleanupException exception)
            {
                throw new StorageCleanupException(completed + exception.Completed, exception);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new StorageCleanupException(completed + new CleanupResult(0, 0, reclaimed), exception);
            }
        }
        return completed;
    }
}
