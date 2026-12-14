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
            await UpsertLocalNodeAsync(db, cluster, nodeId, instanceId, advertiseEndpoint, capacity, free, cancellationToken);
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

        var timeoutSeconds = await GetHeartbeatTimeoutSecondsAsync(db, cancellationToken);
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

    private async Task UpsertLocalNodeAsync(
        StorageDbContext db,
        ClusterOptions cluster,
        string nodeId,
        Guid instanceId,
        string advertiseEndpoint,
        long capacity,
        long free,
        CancellationToken cancellationToken)
    {
        var existing = await db.ClusterNodes.SingleOrDefaultAsync(x => x.NodeId == nodeId, cancellationToken);
        var now = DateTime.UtcNow;
        var failureDomain = string.IsNullOrWhiteSpace(cluster.FailureDomain) ? "default" : cluster.FailureDomain.Trim();

        if (existing is null)
        {
            db.ClusterNodes.Add(CreateLocalNode(nodeId, instanceId, advertiseEndpoint, failureDomain, capacity, free, now));
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        await ValidateOrRebindInstanceIdAsync(db, existing, cluster.Enabled, nodeId, instanceId, now, cancellationToken);
        ApplyLocalNodeUpdate(existing, instanceId, advertiseEndpoint, failureDomain, capacity, free, now);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task ValidateOrRebindInstanceIdAsync(
        StorageDbContext db,
        ClusterNode existing,
        bool clusterEnabled,
        string nodeId,
        Guid instanceId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (existing.InstanceId == Guid.Empty || existing.InstanceId == instanceId)
            return;

        if (await CanRebindStaleSingleNodeAsync(db, existing, clusterEnabled, now, cancellationToken))
        {
            logger.LogWarning(
                "Rebinding single-node '{NodeId}' from stale InstanceId={PreviousInstanceId} (LastHeartbeatUtc={LastHeartbeatUtc:O}) to local storage volume InstanceId={InstanceId}.",
                nodeId, existing.InstanceId, existing.LastHeartbeatUtc, instanceId);
            return;
        }

        throw new InvalidOperationException(
            $"NodeId '{nodeId}' is already registered to another storage volume (InstanceId={existing.InstanceId}). Configure a unique Cluster__NodeId (e.g., 'node-2').");
    }

    private static async Task<bool> CanRebindStaleSingleNodeAsync(
        StorageDbContext db,
        ClusterNode existing,
        bool clusterEnabled,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (clusterEnabled)
            return false;

        if (await db.ClusterNodes.AnyAsync(x => x.NodeId != existing.NodeId, cancellationToken))
            return false;

        if (existing.Status == ClusterNodeStatus.Offline)
            return true;

        var timeoutSeconds = await GetHeartbeatTimeoutSecondsAsync(db, cancellationToken);
        return existing.LastHeartbeatUtc < now.AddSeconds(-timeoutSeconds);
    }

    private static async Task<int> GetHeartbeatTimeoutSecondsAsync(StorageDbContext db, CancellationToken cancellationToken)
    {
        var settings = await db.ClusterSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken);
        return Math.Clamp(settings?.HeartbeatTimeoutSeconds ?? 45, 15, 600);
    }

    private static ClusterNode CreateLocalNode(
        string nodeId, Guid instanceId, string advertiseEndpoint, string failureDomain, long capacity, long free, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        NodeId = nodeId,
        InstanceId = instanceId,
        AdvertiseEndpoint = advertiseEndpoint,
        FailureDomain = failureDomain,
        Status = ClusterNodeStatus.Healthy,
        CapacityBytes = capacity,
        FreeBytes = free,
        Version = AppVersion,
        JoinedUtc = now,
        LastHeartbeatUtc = now
    };

    private static void ApplyLocalNodeUpdate(
        ClusterNode existing, Guid instanceId, string advertiseEndpoint, string failureDomain, long capacity, long free, DateTime now)
    {
        existing.InstanceId = instanceId;
        existing.AdvertiseEndpoint = advertiseEndpoint;
        existing.FailureDomain = failureDomain;
        existing.CapacityBytes = capacity;
        existing.FreeBytes = free;
        existing.Version = AppVersion;
        existing.LastHeartbeatUtc = now;
        if (existing.Status == ClusterNodeStatus.Offline)
            existing.Status = ClusterNodeStatus.Healthy;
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
