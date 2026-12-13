using System.Reflection;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Services;
using EazyStorage.Service.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public sealed class ClusterMembershipService(
    IServiceScopeFactory scopeFactory,
    IOptions<ClusterOptions> options,
    NodeIdentityStore identityStore,
    DiskSpaceGuard diskSpaceGuard,
    ILogger<ClusterMembershipService> logger)
{
    private static readonly string AppVersion =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";

    public async Task RegisterAndValidateLocalNodeAsync(CancellationToken cancellationToken)
    {
        var cluster = options.Value;
        var nodeId = cluster.GetEffectiveNodeId();
        var instanceId = identityStore.GetOrCreateInstanceId();
        var advertiseEndpoint = NodeIdentityStore.ResolveAdvertiseEndpoint(cluster);
        var (capacity, free) = ReadDiskMetrics();

        await GaleraRetryHelper.ExecuteAsync(async () =>
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            await EnsureClusterSettingsRowAsync(db, cancellationToken);
            await UpsertLocalNodeAsync(db, nodeId, instanceId, advertiseEndpoint, cluster.FailureDomain, capacity, free, cancellationToken);
        }, cancellationToken);

        logger.LogInformation(
            "Registered cluster node {NodeId} (InstanceId={InstanceId}, ClusterEnabled={Enabled}, Endpoint={Endpoint}).",
            nodeId, instanceId, cluster.Enabled, string.IsNullOrEmpty(advertiseEndpoint) ? "local-only" : advertiseEndpoint);
    }

    public async Task SendHeartbeatAndSweepAsync(CancellationToken cancellationToken)
    {
        var cluster = options.Value;
        var nodeId = cluster.GetEffectiveNodeId();
        var instanceId = identityStore.GetOrCreateInstanceId();
        var (capacity, free) = ReadDiskMetrics();
        var now = DateTime.UtcNow;

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();

        await db.ClusterNodes
            .Where(x => x.NodeId == nodeId && x.InstanceId == instanceId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.LastHeartbeatUtc, now)
                .SetProperty(x => x.CapacityBytes, capacity)
                .SetProperty(x => x.FreeBytes, free)
                .SetProperty(x => x.Status, x => x.Status == ClusterNodeStatus.Offline ? ClusterNodeStatus.Healthy : x.Status),
                cancellationToken);

        var settings = await db.ClusterSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken);
        var timeoutSeconds = Math.Clamp(settings?.HeartbeatTimeoutSeconds ?? 45, 15, 600);
        var staleCutoff = now.AddSeconds(-timeoutSeconds);

        await db.ClusterNodes
            .Where(x => x.NodeId != nodeId && x.Status == ClusterNodeStatus.Healthy && x.LastHeartbeatUtc < staleCutoff)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, ClusterNodeStatus.Offline), cancellationToken);
    }

    private static async Task EnsureClusterSettingsRowAsync(StorageDbContext db, CancellationToken cancellationToken)
    {
        if (await db.ClusterSettings.AnyAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken))
            return;

        db.ClusterSettings.Add(new ClusterSetting
        {
            Id = ClusterSetting.SingletonId,
            ClusterId = Guid.NewGuid(),
            DesiredReplicationFactor = 1,
            MinWriteQuorum = 1,
            BackfillMaxBytesPerSecond = 50L * 1024 * 1024,
            BackfillMaxConcurrency = 2,
            HeartbeatTimeoutSeconds = 45,
            UpdatedUtc = DateTime.UtcNow
        });

        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); }
    }

    private static async Task UpsertLocalNodeAsync(
        StorageDbContext db,
        string nodeId,
        Guid instanceId,
        string advertiseEndpoint,
        string failureDomain,
        long capacity,
        long free,
        CancellationToken cancellationToken)
    {
        var existing = await db.ClusterNodes.SingleOrDefaultAsync(x => x.NodeId == nodeId, cancellationToken);
        var now = DateTime.UtcNow;

        if (existing is null)
        {
            db.ClusterNodes.Add(new ClusterNode
            {
                Id = Guid.NewGuid(),
                NodeId = nodeId,
                InstanceId = instanceId,
                AdvertiseEndpoint = advertiseEndpoint,
                FailureDomain = string.IsNullOrWhiteSpace(failureDomain) ? "default" : failureDomain.Trim(),
                Status = ClusterNodeStatus.Healthy,
                CapacityBytes = capacity,
                FreeBytes = free,
                Version = AppVersion,
                JoinedUtc = now,
                LastHeartbeatUtc = now
            });
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        if (existing.InstanceId != Guid.Empty && existing.InstanceId != instanceId)
        {
            throw new InvalidOperationException(
                $"NodeId '{nodeId}' is already registered to another storage volume (InstanceId={existing.InstanceId}). Configure a unique Cluster__NodeId (e.g., 'node-2').");
        }

        existing.InstanceId = instanceId;
        existing.AdvertiseEndpoint = advertiseEndpoint;
        existing.FailureDomain = string.IsNullOrWhiteSpace(failureDomain) ? "default" : failureDomain.Trim();
        existing.CapacityBytes = capacity;
        existing.FreeBytes = free;
        existing.Version = AppVersion;
        existing.LastHeartbeatUtc = now;
        if (existing.Status == ClusterNodeStatus.Offline)
            existing.Status = ClusterNodeStatus.Healthy;
        await db.SaveChangesAsync(cancellationToken);
    }

    private (long Capacity, long Free) ReadDiskMetrics()
    {
        var status = diskSpaceGuard.GetStatus();
        return status.Capacity is { } cap ? (cap.TotalBytes, cap.AvailableBytes) : (0, 0);
    }
}

public sealed class ClusterHeartbeatService(
    ClusterMembershipService membership,
    IOptions<ClusterOptions> options,
    ILogger<ClusterHeartbeatService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.HeartbeatIntervalSeconds, 5, 300));
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await membership.SendHeartbeatAndSweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Cluster heartbeat tick failed.");
            }
        }
    }
}
