using System.Diagnostics;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public sealed record ReplicationHealResult(
    int ReplicasCreated,
    int DrainedReplicasRemoved,
    int FailedAttempts,
    long BytesTransferred,
    bool SkippedNotLeader);

public sealed class ClusterReplicationHealerRunner(
    IServiceScopeFactory scopeFactory,
    IClusterLeaseService leaseService,
    IOptions<ClusterOptions> options,
    ILogger<ClusterReplicationHealerRunner> logger)
{
    public const string LeaseName = "replication-healer";

    public async Task<ReplicationHealResult> RunOnceAsync(int maxVersionsPerPass = 200, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return new ReplicationHealResult(0, 0, 0, 0, SkippedNotLeader: false);

        var lease = await leaseService.TryAcquireAsync(LeaseName, TimeSpan.FromMinutes(3), cancellationToken);
        if (lease is null)
            return new ReplicationHealResult(0, 0, 0, 0, SkippedNotLeader: true);

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            var router = scope.ServiceProvider.GetRequiredService<IClusterBlobRouter>();

            var settings = await db.ClusterSettings.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken)
                ?? new ClusterSetting();
            var nodes = await db.ClusterNodes.AsNoTracking().ToListAsync(cancellationToken);
            var healthyNodes = nodes
                .Where(x => x.Status == ClusterNodeStatus.Healthy)
                .Where(x => string.Equals(x.NodeId, router.LocalNodeId, StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(x.AdvertiseEndpoint))
                .ToList();

            var effectiveTarget = Math.Min(Math.Clamp(settings.DesiredReplicationFactor, 1, 5), healthyNodes.Count);
            if (effectiveTarget == 0)
                return new ReplicationHealResult(0, 0, 0, 0, SkippedNotLeader: false);

            var healthyIds = healthyNodes.Select(x => x.NodeId).ToHashSet(StringComparer.Ordinal);
            var reachableIds = nodes.Where(x => x.Status != ClusterNodeStatus.Offline).Select(x => x.NodeId).ToHashSet(StringComparer.Ordinal);
            var drainingIds = nodes.Where(x => x.Status == ClusterNodeStatus.Draining).Select(x => x.NodeId).ToHashSet(StringComparer.Ordinal);

            var versions = await db.ObjectVersions
                .Include(x => x.StorageLocations)
                .Include(x => x.StoredObject)
                .ThenInclude(x => x!.Bucket)
                .Where(x => x.PurgePendingUtc == null)
                .OrderBy(x => x.CreatedUtc)
                .Take(maxVersionsPerPass)
                .ToListAsync(cancellationToken);

            var created = 0;
            var drained = 0;
            var failed = 0;
            long transferredBytes = 0;
            var throttleStopwatch = Stopwatch.StartNew();

            foreach (var version in versions)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var healthyCommitted = version.StorageLocations
                    .Where(x => x.ReplicaState == BlobReplicaState.Committed && healthyIds.Contains(x.NodeId))
                    .ToList();

                if (healthyCommitted.Count < effectiveTarget)
                {
                    var source = version.StorageLocations
                        .Where(x => x.ReplicaState == BlobReplicaState.Committed && reachableIds.Contains(x.NodeId))
                        .OrderByDescending(x => string.Equals(x.NodeId, router.LocalNodeId, StringComparison.Ordinal))
                        .FirstOrDefault();

                    if (source is not null)
                    {
                        var existingHealthySet = healthyCommitted.Select(x => x.NodeId).ToHashSet(StringComparer.Ordinal);
                        var needed = effectiveTarget - healthyCommitted.Count;
                        var targets = SelectHealTargets(healthyNodes, existingHealthySet, version.Size, needed);
                        var metadata = BuildSidecarMetadata(version, source.PhysicalPath);

                        foreach (var target in targets)
                        {
                            try
                            {
                                var pulled = await router.PullReplicaAsync(
                                    target.NodeId, source.NodeId, version.StoredObject!.BucketId,
                                    source.PhysicalPath, version.BlobHash, metadata, cancellationToken);
                                if (!pulled) { failed++; continue; }

                                UpsertCommittedLocation(db, version, target.NodeId, source.PhysicalPath);
                                await db.SaveChangesAsync(cancellationToken);
                                created++;
                                transferredBytes += version.Size;
                                await ApplyThrottleAsync(transferredBytes, settings.BackfillMaxBytesPerSecond, throttleStopwatch, cancellationToken);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                failed++;
                                logger.LogWarning(ex, "Failed to heal version {VersionId} onto node {TargetNodeId}.", version.Id, target.NodeId);
                            }
                        }
                    }
                }

                // Evacuate draining node replicas once healthy replica target is satisfied.
                if (drainingIds.Count > 0)
                {
                    var currentHealthyCount = version.StorageLocations
                        .Count(x => x.ReplicaState == BlobReplicaState.Committed && healthyIds.Contains(x.NodeId));
                    if (currentHealthyCount >= effectiveTarget)
                    {
                        var drainingLocations = version.StorageLocations
                            .Where(x => drainingIds.Contains(x.NodeId))
                            .ToList();
                        foreach (var drainingLoc in drainingLocations)
                        {
                            drained += await EvacuateDrainingLocationAsync(db, router, version, drainingLoc, cancellationToken);
                        }
                    }
                }
            }

            return new ReplicationHealResult(created, drained, failed, transferredBytes, SkippedNotLeader: false);
        }
        finally
        {
            await leaseService.ReleaseAsync(lease, CancellationToken.None);
        }
    }

    private static List<ClusterNode> SelectHealTargets(
        List<ClusterNode> healthyNodes,
        HashSet<string> existingNodeIds,
        long bytesNeeded,
        int count)
    {
        var usedDomains = healthyNodes
            .Where(x => existingNodeIds.Contains(x.NodeId))
            .Select(x => x.FailureDomain)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = healthyNodes
            .Where(x => !existingNodeIds.Contains(x.NodeId))
            .Where(x => x.FreeBytes == 0 || x.FreeBytes >= bytesNeeded)
            .ToList();

        var result = new List<ClusterNode>(count);
        foreach (var node in candidates.OrderByDescending(x => x.FreeBytes).ToList())
        {
            if (result.Count >= count) break;
            if (usedDomains.Add(node.FailureDomain))
            {
                result.Add(node);
                candidates.Remove(node);
            }
        }

        foreach (var node in candidates.OrderByDescending(x => x.FreeBytes))
        {
            if (result.Count >= count) break;
            result.Add(node);
        }

        return result;
    }

    private static void UpsertCommittedLocation(StorageDbContext db, ObjectVersion version, string targetNodeId, string physicalPath)
    {
        var existing = version.StorageLocations.FirstOrDefault(x => string.Equals(x.NodeId, targetNodeId, StringComparison.Ordinal));
        var now = DateTime.UtcNow;
        if (existing is null)
        {
            var created = new ObjectVersionStorageLocation
            {
                Id = Guid.NewGuid(),
                ObjectVersionId = version.Id,
                NodeId = targetNodeId,
                ReplicaState = BlobReplicaState.Committed,
                PhysicalPath = physicalPath,
                MetadataCheck = true,
                LastVerifiedUtc = now,
                CreatedUtc = now
            };
            version.StorageLocations.Add(created);
            db.ObjectVersionStorageLocations.Add(created);
        }
        else
        {
            existing.ReplicaState = BlobReplicaState.Committed;
            existing.PhysicalPath = physicalPath;
            existing.MetadataCheck = true;
            existing.LastVerifiedUtc = now;
        }
    }

    private static async Task<int> EvacuateDrainingLocationAsync(
        StorageDbContext db,
        IClusterBlobRouter router,
        ObjectVersion version,
        ObjectVersionStorageLocation drainingLoc,
        CancellationToken cancellationToken)
    {
        var path = drainingLoc.PhysicalPath;
        var nodeId = drainingLoc.NodeId;
        var bucketId = version.StoredObject!.BucketId;

        db.ObjectVersionStorageLocations.Remove(drainingLoc);
        version.StorageLocations.Remove(drainingLoc);
        await db.SaveChangesAsync(cancellationToken);

        var stillReferenced = await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
            .AnyAsync(x => x.NodeId == nodeId && x.PhysicalPath == path, cancellationToken);
        if (!stillReferenced)
        {
            var deleted = await router.DeleteFromNodeAsync(nodeId, path, deleteSidecar: true, cancellationToken);
            if (!deleted)
            {
                db.PendingBlobDeletions.Add(new PendingBlobDeletion
                {
                    NodeId = nodeId,
                    BucketId = bucketId,
                    PhysicalPath = path,
                    DeleteMetadataSidecar = true,
                    NextAttemptUtc = DateTime.UtcNow.AddMinutes(1)
                });
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        return 1;
    }

    private static ObjectVersionStorageMetadata? BuildSidecarMetadata(ObjectVersion version, string physicalPath)
    {
        if (version.StoredObject?.Bucket is null) return null;
        var fileName = Path.GetFileName(physicalPath);
        var key = version.StoredObject.Key.Replace('\\', '/');
        return new ObjectVersionStorageMetadata(
            SchemaVersion: 1,
            Bucket: version.StoredObject.Bucket.Name,
            PhysicalFileName: fileName,
            MetadataFileName: fileName + ".mt",
            ContentSha256: version.BlobHash,
            ContentLength: version.Size,
            ObjectVersions:
            [
                new ObjectVersionRecoveryMetadata(
                    version.Id,
                    key,
                    Path.GetFileName(key),
                    version.ContentType,
                    version.CreatedUtc,
                    version.ContentDisposition,
                    version.CacheControl,
                    version.UserMetadataJson)
            ]);
    }

    private static async Task ApplyThrottleAsync(
        long transferredBytes,
        long maxBytesPerSecond,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        if (maxBytesPerSecond <= 0 || transferredBytes <= 0) return;
        var expectedSeconds = (double)transferredBytes / maxBytesPerSecond;
        var remainingSeconds = expectedSeconds - stopwatch.Elapsed.TotalSeconds;
        if (remainingSeconds > 0.05)
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(remainingSeconds, 5)), cancellationToken);
    }
}

public sealed class ClusterReplicationHealerBackgroundService(
    ClusterReplicationHealerRunner runner,
    ILogger<ClusterReplicationHealerBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var result = await runner.RunOnceAsync(cancellationToken: stoppingToken);
                if (result.ReplicasCreated > 0 || result.DrainedReplicasRemoved > 0)
                {
                    logger.LogInformation(
                        "Replication healer pass completed: Created={Created}, Drained={Drained}, Failed={Failed}, Bytes={Bytes}.",
                        result.ReplicasCreated, result.DrainedReplicasRemoved, result.FailedAttempts, result.BytesTransferred);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Cluster replication healer pass failed.");
            }
        }
    }
}
