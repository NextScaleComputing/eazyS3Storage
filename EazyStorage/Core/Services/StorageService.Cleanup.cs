using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Core.Services;

public sealed partial class StorageService
{
    private async Task<long> RemoveVersionFilesAsync(Guid bucketId, IReadOnlyList<ObjectVersion> versions, CancellationToken cancellationToken)
    {
        var versionIds = versions.Select(x => x.Id).ToArray();
        var now = DateTime.UtcNow;
        if (await db.ObjectVersions.IgnoreQueryFilters()
            .AnyAsync(x => versionIds.Contains(x.Id) && (x.StoredObject!.IsProtected
                || (x.StoredObject!.LockMode != ObjectLockMode.None && x.StoredObject!.RetainUntilUtc != null && x.StoredObject!.RetainUntilUtc > now)), cancellationToken))
            throw new StorageObjectProtectedException();
        var pathNodes = CollectPathNodeMap(bucketId, versions, Router.LocalNodeId);
        long reclaimed = 0;
        try
        {
            foreach (var (path, nodeIds) in pathNodes)
            {
                var hashes = versions.Where(version => GetContentAddressedPath(bucketId, version.BlobHash) == path)
                    .Select(version => version.BlobHash).ToArray();
                var nodesToDelete = new List<string>();
                var sharedNodes = new List<string>();

                foreach (var nodeId in nodeIds)
                {
                    var isShared = await IsBlobSharedOnNodeAsync(bucketId, path, nodeId, versionIds, hashes, cancellationToken);
                    if (isShared) sharedNodes.Add(nodeId);
                    else nodesToDelete.Add(nodeId);
                }

                if (sharedNodes.Contains(Router.LocalNodeId, StringComparer.Ordinal))
                    await PruneLocalSidecarVersionsAsync(path, versionIds, cancellationToken);

                if (nodesToDelete.Count > 0)
                {
                    var deleteResult = await Router.DeleteFromReplicasAsync(
                        bucketId, path, nodesToDelete, deleteSidecar: true, cancellationToken);
                    await QueuePendingDeletionsAsync(bucketId, path, deleteResult.UnreachableNodeIds, cancellationToken);
                    if (deleteResult.AnyExisted)
                    {
                        reclaimed += versions.Where(version => GetContentAddressedPath(bucketId, version.BlobHash) == path
                                || version.StorageLocations.Any(x => x.PhysicalPath == path))
                            .Max(version => version.Size);
                    }
                }
            }
            return reclaimed;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new StorageCleanupException(new CleanupResult(0, 0, reclaimed), exception);
        }
    }

    private static Dictionary<string, HashSet<string>> CollectPathNodeMap(
        Guid bucketId,
        IReadOnlyList<ObjectVersion> versions,
        string localNodeId)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            if (version.StorageLocations.Count == 0)
            {
                var fallbackPath = GetContentAddressedPath(bucketId, version.BlobHash);
                map.TryAdd(fallbackPath, new HashSet<string>(StringComparer.Ordinal));
                map[fallbackPath].Add(localNodeId);
                continue;
            }

            foreach (var loc in version.StorageLocations)
            {
                map.TryAdd(loc.PhysicalPath, new HashSet<string>(StringComparer.Ordinal));
                map[loc.PhysicalPath].Add(string.IsNullOrWhiteSpace(loc.NodeId) ? localNodeId : loc.NodeId);
            }
        }
        return map;
    }

    private async Task<bool> IsBlobSharedOnNodeAsync(
        Guid bucketId,
        string path,
        string nodeId,
        Guid[] versionIds,
        string[] hashes,
        CancellationToken cancellationToken)
    {
        if (await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
            .AnyAsync(x => x.PhysicalPath == path && x.NodeId == nodeId && !versionIds.Contains(x.ObjectVersionId), cancellationToken))
            return true;

        if (!Router.IsClusterEnabled && hashes.Length > 0)
        {
            return await db.ObjectVersions.IgnoreQueryFilters()
                .AnyAsync(x => !versionIds.Contains(x.Id) && x.StoredObject!.BucketId == bucketId && hashes.Contains(x.BlobHash), cancellationToken);
        }

        return false;
    }

    private async Task PruneLocalSidecarVersionsAsync(string path, Guid[] versionIds, CancellationToken cancellationToken)
    {
        var metadata = await objects.ReadMetadataAsync(path, cancellationToken);
        if (metadata is null) return;
        await objects.WriteMetadataAsync(path, metadata with
        {
            ObjectVersions = metadata.ObjectVersions.Where(x => !versionIds.Contains(x.ObjectVersionId)).ToList()
        }, cancellationToken);
    }

    private async Task QueuePendingDeletionsAsync(
        Guid bucketId,
        string path,
        IReadOnlyList<string> unreachableNodeIds,
        CancellationToken cancellationToken)
    {
        if (unreachableNodeIds.Count == 0) return;
        var now = DateTime.UtcNow;
        foreach (var nodeId in unreachableNodeIds)
        {
            var exists = await db.PendingBlobDeletions
                .AnyAsync(x => x.NodeId == nodeId && x.PhysicalPath == path, cancellationToken);
            if (!exists)
            {
                db.PendingBlobDeletions.Add(new PendingBlobDeletion
                {
                    Id = Guid.NewGuid(),
                    NodeId = nodeId,
                    BucketId = bucketId,
                    PhysicalPath = path,
                    DeleteMetadataSidecar = true,
                    CreatedUtc = now,
                    NextAttemptUtc = now.AddMinutes(1)
                });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> CommitCleanupAsync(StoredObject storedObject, string action, string details,
        Guid? versionId, Func<Task<int>> deleteRows, CancellationToken cancellationToken)
    {
        var audit = AddLifecycleAudit(action, storedObject, "system:cleanup", details, versionId);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry after a lost commit acknowledgement must not duplicate the audit or deletion.
            if (await db.AuditLogs.AsNoTracking().AnyAsync(x => x.Id == audit.Id, cancellationToken)) return true;
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var removed = await deleteRows();
            if (removed > 0)
            {
                db.Entry(audit).State = EntityState.Added;
                await db.SaveChangesAsync(cancellationToken);
            }
            else db.Entry(audit).State = EntityState.Detached;
            await transaction.CommitAsync(cancellationToken);
            return removed > 0;
        });
    }
}
