using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Storage;

public sealed class StorageCleanupRunner(
    IServiceScopeFactory scopeFactory,
    IOptions<RecycleBinOptions> recycleOptions,
    IOptions<VersionRetentionOptions> retentionOptions,
    ILogger<StorageCleanupRunner> logger)
{
    public async Task<CleanupRun> RunAsync(CancellationToken cancellationToken)
    {
        var run = new CleanupRun();
        var now = DateTime.UtcNow;
        var defaultExpiredBefore = now.AddDays(-recycleOptions.Value.RetentionDays);
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            await db.CleanupRuns.Where(x => x.Status == "Running")
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "Interrupted")
                    .SetProperty(x => x.CompletedUtc, now), cancellationToken);
            await db.CleanupFailures.Where(failure => !db.Objects.IgnoreQueryFilters().Any(x => x.Id == failure.ObjectId && !x.IsProtected))
                .ExecuteDeleteAsync(cancellationToken);
            db.CleanupRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
        }

        try
        {
            // 1. Per-bucket object auto-expiration lifecycle
            await ExpireLifecycleObjectsAsync(now, cancellationToken);

            // 2. Cleanup abandoned multipart uploads
            await CleanupAbandonedMultipartUploadsAsync(now, cancellationToken);

            // 3. Per-bucket recycle purge & version retention
            List<BucketLifecycleSnapshot> buckets;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
                buckets = await db.Buckets.AsNoTracking()
                    .Select(b => new BucketLifecycleSnapshot(
                        b.Id,
                        b.RecycleRetentionDaysOverride,
                        b.MaxRecentVersionsOverride,
                        b.MaxOlderVersionsOverride))
                    .ToListAsync(cancellationToken);
            }

            foreach (var bucket in buckets)
            {
                var bucketExpiredBefore = bucket.RecycleRetentionDaysOverride is > 0
                    ? now.AddDays(-bucket.RecycleRetentionDaysOverride.Value)
                    : defaultExpiredBefore;

                var failedExpired = 0;
                while (true)
                {
                    var candidates = await GetCandidatesAsync(bucket.Id, bucketExpiredBefore, failedExpired, true, now, cancellationToken);
                    foreach (var item in candidates)
                    {
                        if (!await ProcessAsync(run, "Recycle", item.Id, bucket, bucketExpiredBefore, cancellationToken))
                            failedExpired++;
                    }
                    if (candidates.Count < 100) break;
                }

                for (var offset = 0; ; offset += 100)
                {
                    var candidates = await GetCandidatesAsync(bucket.Id, bucketExpiredBefore, offset, false, now, cancellationToken);
                    foreach (var item in candidates)
                        await ProcessAsync(run, "Versions", item.Id, bucket, bucketExpiredBefore, cancellationToken);
                    if (candidates.Count < 100) break;
                }
            }

            // 4. Reconcile cached Bucket.UsedBytes
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
                await storage.ReconcileBucketUsageAsync(cancellationToken);
            }

            run.Status = run.FailureCount == 0 ? "Completed" : "CompletedWithFailures";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Status = "Interrupted";
            throw;
        }
        catch (Exception exception)
        {
            run.Status = "Failed";
            run.FailureCount++;
            run.Error = Limit(exception.Message);
            logger.LogError(exception, "Cleanup run {RunId} failed.", run.Id);
        }
        finally
        {
            run.CompletedUtc = DateTime.UtcNow;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await SaveRunAsync(run, true, timeout.Token);
        }
        return run;
    }

    private async Task ExpireLifecycleObjectsAsync(DateTime now, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
        var expiringBuckets = await db.Buckets.AsNoTracking()
            .Where(b => b.ObjectExpirationDays != null && b.ObjectExpirationDays > 0)
            .Select(b => new { b.Id, b.Name, Days = b.ObjectExpirationDays!.Value })
            .ToListAsync(cancellationToken);

        foreach (var bucket in expiringBuckets)
        {
            var cutoff = now.AddDays(-bucket.Days);
            var keysToExpire = await db.Objects.AsNoTracking()
                .Where(o => o.BucketId == bucket.Id
                    && !o.IsProtected
                    && (o.LockMode == ObjectLockMode.None || o.RetainUntilUtc == null || o.RetainUntilUtc <= now)
                    && o.CurrentVersion != null
                    && o.CurrentVersion.CreatedUtc <= cutoff)
                .Select(o => o.Key)
                .Take(500)
                .ToListAsync(cancellationToken);

            foreach (var key in keysToExpire)
            {
                try
                {
                    await storage.DeleteAsync(bucket.Name, key, cancellationToken, actor: "system:lifecycle");
                }
                catch (StorageObjectProtectedException)
                {
                    // Skip objects protected concurrently
                }
            }
        }
    }

    private async Task CleanupAbandonedMultipartUploadsAsync(DateTime now, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var blobRouter = scope.ServiceProvider.GetService<IClusterBlobRouter>();
        var objectStorage = scope.ServiceProvider.GetService<IObjectStorage>();
        var expired = await db.MultipartUploads
            .Include(x => x.Parts)
            .Where(x => x.ExpiresUtc <= now)
            .Take(100)
            .ToListAsync(cancellationToken);

        if (expired.Count == 0) return;

        foreach (var upload in expired)
        {
            foreach (var part in upload.Parts)
            {
                try
                {
                    if (blobRouter is not null)
                    {
                        var deleted = await blobRouter.DeleteFromNodeAsync(part.NodeId, part.PhysicalPath, deleteSidecar: false, cancellationToken);
                        if (!deleted)
                        {
                            db.PendingBlobDeletions.Add(new PendingBlobDeletion
                            {
                                NodeId = part.NodeId,
                                BucketId = upload.BucketId,
                                PhysicalPath = part.PhysicalPath,
                                DeleteMetadataSidecar = false,
                                NextAttemptUtc = now.AddMinutes(1)
                            });
                        }
                    }
                    else if (objectStorage is not null)
                    {
                        await objectStorage.DeleteAsync(part.PhysicalPath, cancellationToken);
                    }
                }
                catch (Exception ex) { logger.LogWarning(ex, "Failed to delete expired multipart part {Path}.", part.PhysicalPath); }
            }
            db.MultipartUploads.Remove(upload);
        }

        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Cleaned up {Count} abandoned multipart uploads.", expired.Count);
    }

    private async Task<List<Candidate>> GetCandidatesAsync(
        Guid bucketId,
        DateTime expiredBefore,
        int skip,
        bool recycled,
        DateTime now,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var query = db.Objects.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.BucketId == bucketId
                && !x.IsProtected
                && (x.LockMode == ObjectLockMode.None || x.RetainUntilUtc == null || x.RetainUntilUtc <= now));
        query = recycled
            ? query.Where(x => x.DeletedUtc != null && x.DeletedUtc <= expiredBefore)
            : query;
        return await query.OrderBy(x => x.Id).Skip(skip).Take(100)
            .Select(x => new Candidate(x.Id, x.BucketId)).ToListAsync(cancellationToken);
    }

    private async Task<bool> ProcessAsync(
        CleanupRun run,
        string operation,
        Guid objectId,
        BucketLifecycleSnapshot bucket,
        DateTime expiredBefore,
        CancellationToken cancellationToken)
    {
        Exception? failure = null;
        CleanupResult result = default;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<StorageOperationContext>();
            context.Actor = "system:cleanup";
            context.CorrelationId = run.Id.ToString();
            var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
            var policy = retentionOptions.Value;
            var recentLimit = bucket.MaxRecentVersionsOverride is > 0
                ? bucket.MaxRecentVersionsOverride.Value
                : (policy.Enabled ? policy.MaxRecentVersions : int.MaxValue);
            var olderLimit = bucket.MaxOlderVersionsOverride is > 0
                ? bucket.MaxOlderVersionsOverride.Value
                : (policy.Enabled ? policy.MaxOlderVersions : int.MaxValue);

            result = operation == "Recycle"
                ? await storage.PurgeWithResultAsync(objectId, expiredBefore, cancellationToken)
                : await storage.PruneVersionsAsync(objectId, run.StartedUtc.AddDays(-policy.RecentDays),
                    recentLimit, olderLimit, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            failure = exception;
            if (exception is StorageCleanupException partial) result = partial.Completed;
            run.FailureCount++;
            logger.LogError(exception, "Cleanup {Operation} failed for object {ObjectId} in run {RunId}.", operation, objectId, run.Id);
        }
        run.PurgedObjects += result.ObjectsRemoved;
        run.PrunedVersions += result.VersionsRemoved;
        run.ReclaimedBytes += result.ReclaimedBytes;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            if (failure is null)
            {
                await db.CleanupFailures.Where(x => x.ObjectId == objectId
                        && (x.Operation == operation || result.ObjectsRemoved > 0))
                    .ExecuteDeleteAsync(cancellationToken);
            }
            else
            {
                var entry = await db.CleanupFailures.SingleOrDefaultAsync(x => x.Operation == operation && x.ObjectId == objectId, cancellationToken);
                if (entry is null)
                {
                    entry = new CleanupFailure { Operation = operation, ObjectId = objectId, BucketId = bucket.Id, LastError = "" };
                    db.CleanupFailures.Add(entry);
                }
                entry.ConsecutiveFailures++;
                entry.LastFailedUtc = DateTime.UtcNow;
                entry.LastError = Limit(failure.GetBaseException().Message);
                db.AuditLogs.Add(new AuditLog
                {
                    Id = Guid.NewGuid(), Action = "CleanupItemFailed", Actor = "system:cleanup", BucketId = bucket.Id,
                    ObjectId = objectId, CorrelationId = run.Id.ToString(), Details = Limit($"Operation={operation}; Attempts={entry.ConsecutiveFailures}; {entry.LastError}")
                });
                await db.SaveChangesAsync(cancellationToken);
                if (entry.ConsecutiveFailures >= recycleOptions.Value.FailureAlertThreshold)
                {
                    logger.LogCritical("Repeated cleanup failure: {Operation} for object {ObjectId} has failed {FailureCount} consecutive times.", operation, objectId, entry.ConsecutiveFailures);
                    var webhooks = scope.ServiceProvider.GetService<Operations.IAlertWebhookService>();
                    if (webhooks is not null)
                    {
                        await webhooks.SendAsync(
                            "CleanupRepeatedFailure",
                            "critical",
                            $"Cleanup {operation} failed {entry.ConsecutiveFailures} consecutive times for object {objectId}.",
                            new { operation, objectId, bucketId = bucket.Id, entry.ConsecutiveFailures, entry.LastError },
                            cancellationToken);
                    }
                }
            }
        }
        await SaveRunAsync(run, false, cancellationToken);
        return failure is null;
    }

    private async Task SaveRunAsync(CleanupRun run, bool completed, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        db.CleanupRuns.Update(run);
        if (completed)
        {
            db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(), Action = "CleanupRunFinished", Actor = "system:cleanup", CorrelationId = run.Id.ToString(),
                Details = Limit($"Status={run.Status}; PurgedObjects={run.PurgedObjects}; PrunedVersions={run.PrunedVersions}; ReclaimedBytes={run.ReclaimedBytes}; Failures={run.FailureCount}; {run.Error}")
            });
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string Limit(string value) => value[..Math.Min(value.Length, 2048)];
    private sealed record Candidate(Guid Id, Guid BucketId);
    private sealed record BucketLifecycleSnapshot(
        Guid Id,
        int? RecycleRetentionDaysOverride,
        int? MaxRecentVersionsOverride,
        int? MaxOlderVersionsOverride);
}
