using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public sealed record PendingDeletionRunResult(int DeletedCount, int SkippedReferencedCount, int DeferredCount, bool SkippedNotLeader);

public sealed class ClusterPendingDeletionRunner(
    IServiceScopeFactory scopeFactory,
    IClusterLeaseService leaseService,
    IOptions<ClusterOptions> options,
    ILogger<ClusterPendingDeletionRunner> logger)
{
    public const string LeaseName = "pending-blob-gc";

    public async Task<PendingDeletionRunResult> RunOnceAsync(int batchSize = 100, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return new PendingDeletionRunResult(0, 0, 0, SkippedNotLeader: false);

        var lease = await leaseService.TryAcquireAsync(LeaseName, TimeSpan.FromMinutes(2), cancellationToken);
        if (lease is null)
            return new PendingDeletionRunResult(0, 0, 0, SkippedNotLeader: true);

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            var router = scope.ServiceProvider.GetRequiredService<IClusterBlobRouter>();
            var now = DateTime.UtcNow;

            var reachableNodes = (await db.ClusterNodes.AsNoTracking()
                .Where(x => x.Status != ClusterNodeStatus.Offline)
                .Select(x => x.NodeId)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

            var items = await db.PendingBlobDeletions
                .Where(x => x.NextAttemptUtc <= now)
                .OrderBy(x => x.CreatedUtc)
                .Take(batchSize)
                .ToListAsync(cancellationToken);

            var deleted = 0;
            var skipped = 0;
            var deferred = 0;

            foreach (var item in items)
            {
                if (!reachableNodes.Contains(item.NodeId))
                {
                    item.NextAttemptUtc = now.AddMinutes(1);
                    deferred++;
                    continue;
                }

                // Deduplication safety: never delete if another ObjectVersion on this node now references the same path.
                var stillReferenced = await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
                    .AnyAsync(x => x.NodeId == item.NodeId && x.PhysicalPath == item.PhysicalPath, cancellationToken);
                if (stillReferenced)
                {
                    db.PendingBlobDeletions.Remove(item);
                    skipped++;
                    continue;
                }

                var ok = await router.DeleteFromNodeAsync(item.NodeId, item.PhysicalPath, item.DeleteMetadataSidecar, cancellationToken);
                if (ok)
                {
                    db.PendingBlobDeletions.Remove(item);
                    deleted++;
                }
                else
                {
                    item.AttemptCount++;
                    var backoffMinutes = Math.Min(60, 1 << Math.Min(item.AttemptCount, 6));
                    item.NextAttemptUtc = now.AddMinutes(backoffMinutes);
                    item.LastError = "Peer did not acknowledge blob deletion.";
                    deferred++;
                }
            }

            if (items.Count > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
                if (deleted > 0 || skipped > 0)
                {
                    logger.LogInformation(
                        "Pending blob GC pass completed: Deleted={Deleted}, SkippedReferenced={Skipped}, Deferred={Deferred}.",
                        deleted, skipped, deferred);
                }
            }

            return new PendingDeletionRunResult(deleted, skipped, deferred, SkippedNotLeader: false);
        }
        finally
        {
            await leaseService.ReleaseAsync(lease, CancellationToken.None);
        }
    }
}

public sealed class ClusterPendingDeletionBackgroundService(
    ClusterPendingDeletionRunner runner,
    ILogger<ClusterPendingDeletionBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await runner.RunOnceAsync(cancellationToken: stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Cluster pending blob deletion pass failed.");
            }
        }
    }
}
