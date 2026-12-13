using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Cluster;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Storage;

public sealed class IntegrityScrubOptions
{
    public const string SectionName = "Storage:IntegrityScrub";

    public bool Enabled { get; set; } = true;

    [Range(1, 720)]
    public int IntervalHours { get; set; } = 24;

    [Range(10, 5_000)]
    public int BatchSize { get; set; } = 200;
}

public sealed class IntegrityScrubberRunner(
    IServiceScopeFactory scopeFactory,
    IOptions<IntegrityScrubOptions> options,
    ILogger<IntegrityScrubberRunner> logger,
    IOptions<ClusterOptions>? clusterOptions = null)
{
    private string LocalNodeId =>
        clusterOptions?.Value.GetEffectiveNodeId() ?? ObjectVersionStorageLocation.DefaultNodeId;

    public async Task<IntegrityScrubRun> RunAsync(CancellationToken cancellationToken)
    {
        var localNodeId = LocalNodeId;
        var run = new IntegrityScrubRun
        {
            Id = Guid.NewGuid(),
            NodeId = localNodeId,
            StartedUtc = DateTime.UtcNow,
            Status = "Running"
        };

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            db.IntegrityScrubRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
        }

        var checkedPaths = new HashSet<string>(StringComparer.Ordinal);
        var cleanPaths = new HashSet<string>(StringComparer.Ordinal);
        var batchSize = Math.Clamp(options.Value.BatchSize, 10, 5_000);

        try
        {
            Guid? lastLocationId = null;
            while (true)
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
                var objectStorage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();

                var query = db.ObjectVersionStorageLocations.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.NodeId == localNodeId
                        && x.ReplicaState != BlobReplicaState.Deleting
                        && x.ObjectVersion != null
                        && x.ObjectVersion.PurgePendingUtc == null);
                if (lastLocationId.HasValue)
                    query = query.Where(x => x.Id.CompareTo(lastLocationId.Value) > 0);

                var batch = await query
                    .OrderBy(x => x.Id)
                    .Take(batchSize)
                    .Select(x => new
                    {
                        x.Id,
                        x.PhysicalPath,
                        x.ObjectVersionId,
                        BucketId = x.ObjectVersion!.StoredObject!.BucketId,
                        ExpectedBlobHash = x.ObjectVersion!.BlobHash
                    })
                    .ToListAsync(cancellationToken);

                if (batch.Count == 0) break;
                lastLocationId = batch[^1].Id;

                var newIssues = new List<IntegrityScrubIssue>();
                var corruptLocationIds = new List<Guid>();
                var verifiedLocationIds = new List<Guid>();
                foreach (var item in batch)
                {
                    if (!checkedPaths.Add(item.PhysicalPath)) continue;
                    run.BlobsChecked++;

                    try
                    {
                        await using var stream = await objectStorage.OpenReadAsync(item.PhysicalPath, cancellationToken);
                        if (stream is null)
                        {
                            corruptLocationIds.Add(item.Id);
                            newIssues.Add(CreateIssue(run.Id, localNodeId, item.BucketId, item.ObjectVersionId, item.PhysicalPath, item.ExpectedBlobHash, null, "MissingFile", "Blob file is missing from storage."));
                            continue;
                        }

                        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        var buffer = new byte[64 * 1024];
                        int read;
                        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            sha.AppendData(buffer, 0, read);
                            run.BytesVerified += read;
                        }

                        var actualHash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                        if (!string.Equals(actualHash, item.ExpectedBlobHash, StringComparison.OrdinalIgnoreCase))
                        {
                            corruptLocationIds.Add(item.Id);
                            newIssues.Add(CreateIssue(run.Id, localNodeId, item.BucketId, item.ObjectVersionId, item.PhysicalPath, item.ExpectedBlobHash, actualHash, "HashMismatch", "Computed SHA-256 does not match expected BlobHash."));
                        }
                        else
                        {
                            cleanPaths.Add(item.PhysicalPath);
                            verifiedLocationIds.Add(item.Id);
                        }
                    }
                    catch (CryptographicException ex)
                    {
                        corruptLocationIds.Add(item.Id);
                        newIssues.Add(CreateIssue(run.Id, localNodeId, item.BucketId, item.ObjectVersionId, item.PhysicalPath, item.ExpectedBlobHash, null, "DecryptionFailed", ex.Message));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        newIssues.Add(CreateIssue(run.Id, localNodeId, item.BucketId, item.ObjectVersionId, item.PhysicalPath, item.ExpectedBlobHash, null, "IoError", ex.Message));
                    }
                }

                var verifiedNow = DateTime.UtcNow;
                if (corruptLocationIds.Count > 0)
                {
                    await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
                        .Where(x => corruptLocationIds.Contains(x.Id))
                        .ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplicaState, BlobReplicaState.Corrupt), cancellationToken);
                }

                if (verifiedLocationIds.Count > 0)
                {
                    await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
                        .Where(x => verifiedLocationIds.Contains(x.Id))
                        .ExecuteUpdateAsync(u => u
                            .SetProperty(x => x.ReplicaState, BlobReplicaState.Committed)
                            .SetProperty(x => x.LastVerifiedUtc, verifiedNow), cancellationToken);
                }

                if (newIssues.Count > 0)
                {
                    run.IssuesFound += newIssues.Count;
                    db.IntegrityScrubIssues.AddRange(newIssues);
                    await db.SaveChangesAsync(cancellationToken);
                }

                if (batch.Count < batchSize) break;
            }

            // Mark previously unresolved issues on this node as resolved if verified clean in this run
            if (cleanPaths.Count > 0)
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
                var now = DateTime.UtcNow;
                var unresolved = await db.IntegrityScrubIssues
                    .Where(x => x.ResolvedUtc == null && x.NodeId == localNodeId)
                    .ToListAsync(cancellationToken);
                foreach (var issue in unresolved.Where(x => cleanPaths.Contains(x.PhysicalPath)))
                    issue.ResolvedUtc = now;
                await db.SaveChangesAsync(cancellationToken);
            }

            run.Status = run.IssuesFound == 0 ? "Succeeded" : "IssuesDetected";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Status = "Interrupted";
            throw;
        }
        catch (Exception ex)
        {
            run.Status = "Failed";
            run.ErrorMessage = ex.Message.Length > 1024 ? ex.Message[..1024] : ex.Message;
            logger.LogError(ex, "Integrity scrub run {RunId} failed.", run.Id);
        }
        finally
        {
            run.CompletedUtc = DateTime.UtcNow;
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            db.IntegrityScrubRuns.Update(run);
            db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                Action = "IntegrityScrubCompleted",
                Actor = "system:scrubber",
                CorrelationId = run.Id.ToString(),
                Details = $"Status={run.Status}; BlobsChecked={run.BlobsChecked}; BytesVerified={run.BytesVerified}; IssuesFound={run.IssuesFound}"
            });
            await db.SaveChangesAsync(CancellationToken.None);

            if (run.IssuesFound > 0)
            {
                var webhooks = scope.ServiceProvider.GetService<IAlertWebhookService>();
                if (webhooks is not null)
                {
                    await webhooks.SendAsync(
                        "IntegrityIssueDetected",
                        "critical",
                        $"Integrity scrub detected {run.IssuesFound} corrupted or missing blob(s).",
                        new { run.Id, run.BlobsChecked, run.IssuesFound, run.BytesVerified },
                        CancellationToken.None);
                }
            }
        }

        return run;
    }

    private static IntegrityScrubIssue CreateIssue(
        Guid runId,
        string nodeId,
        Guid bucketId,
        Guid versionId,
        string path,
        string expectedHash,
        string? actualHash,
        string issueType,
        string details) => new()
        {
            Id = Guid.NewGuid(),
            ScrubRunId = runId,
            NodeId = nodeId,
            BucketId = bucketId,
            ObjectVersionId = versionId,
            PhysicalPath = path.Length > 1024 ? path[..1024] : path,
            ExpectedBlobHash = expectedHash,
            ActualBlobHash = actualHash,
            IssueType = issueType,
            Details = details.Length > 1024 ? details[..1024] : details,
            DetectedUtc = DateTime.UtcNow
        };
}

public sealed class IntegrityScrubBackgroundService(
    IntegrityScrubberRunner runner,
    IOptions<IntegrityScrubOptions> options,
    ILogger<IntegrityScrubBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Background integrity scrubber is disabled.");
            return;
        }

        var interval = TimeSpan.FromHours(Math.Clamp(options.Value.IntervalHours, 1, 720));
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await runner.RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled integrity scrub failed.");
            }
        }
    }
}
