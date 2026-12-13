using System.Security.Cryptography;
using System.Text;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public sealed record GaleraClusterStatus(
    bool IsGaleraEnabled,
    string State,
    int ClusterSize,
    string ClusterStatus,
    string? IncomingAddresses);

public sealed record ClusterNodeSummary(
    ClusterNode Node,
    bool IsLocal,
    int CommittedReplicaCount,
    int CorruptReplicaCount,
    int PendingDeletionCount);

public sealed record ClusterOverview(
    bool ClusterEnabled,
    string LocalNodeId,
    string OverallStatus,
    ClusterSetting Policy,
    GaleraClusterStatus Galera,
    int TotalVersions,
    int UnderReplicatedVersions,
    int CorruptReplicas,
    int PendingDeletions,
    double SyncPercent,
    IReadOnlyList<ClusterNodeSummary> Nodes,
    IReadOnlyList<ClusterJoinToken> ActiveTokens,
    IReadOnlyList<string> DetectedLocalIps);

public sealed record ClusterPolicyUpdateRequest(
    int DesiredReplicationFactor,
    int MinWriteQuorum,
    long BackfillMaxMegabytesPerSecond,
    int BackfillMaxConcurrency,
    int HeartbeatTimeoutSeconds = 45);

public sealed record CreateJoinTokenRequest(
    string TargetNodeId,
    string TargetAdvertiseIp,
    string? FailureDomain = null,
    int ExpiryMinutes = 30);

public sealed record GeneratedJoinBundle(
    Guid TokenId,
    string JoinToken,
    string TargetNodeId,
    string TargetAdvertiseIp,
    DateTime ExpiresUtc,
    string EnvFileContent,
    string ComposeCommand);

public sealed class ClusterManagementService(
    StorageDbContext db,
    IOptions<ClusterOptions> clusterOptions,
    IConfiguration configuration,
    IAuditLogWriter auditLogs)
{
    public async Task<ClusterOverview> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var opts = clusterOptions.Value;
        var localNodeId = opts.GetEffectiveNodeId();
        var policy = await GetOrCreatePolicyAsync(cancellationToken);
        var nodes = await db.ClusterNodes.AsNoTracking().OrderBy(x => x.NodeId).ToListAsync(cancellationToken);
        var replicaCounts = await db.ObjectVersionStorageLocations.AsNoTracking()
            .GroupBy(x => new { x.NodeId, x.ReplicaState })
            .Select(g => new { g.Key.NodeId, g.Key.ReplicaState, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var pendingByNode = await db.PendingBlobDeletions.AsNoTracking()
            .GroupBy(x => x.NodeId)
            .Select(g => new { NodeId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.NodeId, x => x.Count, StringComparer.Ordinal, cancellationToken);

        var summaries = nodes.Select(n => new ClusterNodeSummary(
            n,
            string.Equals(n.NodeId, localNodeId, StringComparison.Ordinal),
            replicaCounts.Where(r => r.NodeId == n.NodeId && r.ReplicaState == BlobReplicaState.Committed).Sum(r => r.Count),
            replicaCounts.Where(r => r.NodeId == n.NodeId && r.ReplicaState == BlobReplicaState.Corrupt).Sum(r => r.Count),
            pendingByNode.GetValueOrDefault(n.NodeId)))
            .ToList();

        var healthyNodeIds = nodes.Where(x => x.Status == ClusterNodeStatus.Healthy).Select(x => x.NodeId).ToArray();
        var totalVersions = await db.ObjectVersions.AsNoTracking().CountAsync(x => x.PurgePendingUtc == null, cancellationToken);
        var desired = Math.Clamp(policy.DesiredReplicationFactor, 1, 5);
        var underReplicated = desired > 1 && totalVersions > 0
            ? await db.ObjectVersions.AsNoTracking()
                .Where(v => v.PurgePendingUtc == null
                    && v.StorageLocations.Count(l => l.ReplicaState == BlobReplicaState.Committed && healthyNodeIds.Contains(l.NodeId)) < desired)
                .CountAsync(cancellationToken)
            : 0;
        var corruptReplicas = replicaCounts.Where(r => r.ReplicaState == BlobReplicaState.Corrupt).Sum(r => r.Count);
        var pendingDeletions = pendingByNode.Values.Sum();
        var syncPercent = totalVersions == 0 ? 100.0 : Math.Clamp(100.0 * (totalVersions - underReplicated) / totalVersions, 0.0, 100.0);

        var now = DateTime.UtcNow;
        var activeTokens = await db.ClusterJoinTokens.AsNoTracking()
            .Where(x => x.ConsumedUtc == null && x.ExpiresUtc > now)
            .OrderByDescending(x => x.CreatedUtc)
            .Take(10)
            .ToListAsync(cancellationToken);

        var galera = await QueryGaleraStatusAsync(cancellationToken);
        var overall = ComputeOverallStatus(nodes, policy, underReplicated, corruptReplicas, galera);

        return new ClusterOverview(
            opts.Enabled,
            localNodeId,
            overall,
            policy,
            galera,
            totalVersions,
            underReplicated,
            corruptReplicas,
            pendingDeletions,
            syncPercent,
            summaries,
            activeTokens,
            NodeIdentityStore.DetectHostLanIPv4Addresses());
    }

    public async Task<ClusterSetting> UpdatePolicyAsync(
        ClusterPolicyUpdateRequest request,
        string actor,
        CancellationToken cancellationToken)
    {
        if (request.DesiredReplicationFactor is < 1 or > 5)
            throw new ArgumentException("DesiredReplicationFactor must be between 1 and 5.");
        if (request.MinWriteQuorum < 1 || request.MinWriteQuorum > request.DesiredReplicationFactor)
            throw new ArgumentException("MinWriteQuorum must be between 1 and DesiredReplicationFactor.");
        if (request.BackfillMaxMegabytesPerSecond is < 1 or > 10_000)
            throw new ArgumentException("BackfillMaxMegabytesPerSecond must be between 1 and 10000 MB/s.");
        if (request.BackfillMaxConcurrency is < 1 or > 16)
            throw new ArgumentException("BackfillMaxConcurrency must be between 1 and 16.");
        if (request.HeartbeatTimeoutSeconds is < 15 or > 600)
            throw new ArgumentException("HeartbeatTimeoutSeconds must be between 15 and 600 seconds.");

        var policy = await GetOrCreatePolicyAsync(cancellationToken);
        policy.DesiredReplicationFactor = request.DesiredReplicationFactor;
        policy.MinWriteQuorum = request.MinWriteQuorum;
        policy.BackfillMaxBytesPerSecond = request.BackfillMaxMegabytesPerSecond * 1024L * 1024L;
        policy.BackfillMaxConcurrency = request.BackfillMaxConcurrency;
        policy.HeartbeatTimeoutSeconds = request.HeartbeatTimeoutSeconds;
        policy.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        await auditLogs.WriteAsync(
            "ClusterPolicyUpdated",
            actor: actor,
            details: $"R={policy.DesiredReplicationFactor}; W={policy.MinWriteQuorum}; BackfillMBps={request.BackfillMaxMegabytesPerSecond}; Concurrency={policy.BackfillMaxConcurrency}",
            cancellationToken: cancellationToken);

        return policy;
    }

    public async Task<ClusterNode> SetNodeStatusAsync(
        string nodeId,
        ClusterNodeStatus targetStatus,
        string actor,
        CancellationToken cancellationToken)
    {
        var node = await db.ClusterNodes.SingleOrDefaultAsync(x => x.NodeId == nodeId, cancellationToken)
            ?? throw new KeyNotFoundException($"Cluster node '{nodeId}' was not found.");

        if (targetStatus == ClusterNodeStatus.Draining)
        {
            var remainingHealthy = await db.ClusterNodes.CountAsync(
                x => x.NodeId != nodeId && x.Status == ClusterNodeStatus.Healthy, cancellationToken);
            if (remainingHealthy == 0)
                throw new InvalidOperationException("Cannot drain the last remaining healthy node in the cluster.");
        }

        node.Status = targetStatus;
        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ClusterNodeStatusChanged",
            actor: actor,
            details: $"NodeId={nodeId}; Status={targetStatus}",
            cancellationToken: cancellationToken);
        return node;
    }

    public async Task RemoveNodeAsync(string nodeId, string actor, CancellationToken cancellationToken)
    {
        var localNodeId = clusterOptions.Value.GetEffectiveNodeId();
        if (string.Equals(nodeId, localNodeId, StringComparison.Ordinal))
            throw new InvalidOperationException("Cannot remove the currently active local node.");

        var node = await db.ClusterNodes.SingleOrDefaultAsync(x => x.NodeId == nodeId, cancellationToken)
            ?? throw new KeyNotFoundException($"Cluster node '{nodeId}' was not found.");

        var remainingReplicas = await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
            .CountAsync(x => x.NodeId == nodeId && x.ReplicaState == BlobReplicaState.Committed, cancellationToken);
        if (remainingReplicas > 0 && node.Status != ClusterNodeStatus.Offline)
            throw new InvalidOperationException($"Node '{nodeId}' still holds {remainingReplicas} committed replica(s). Drain it until 0 replicas remain before removing.");

        await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
            .Where(x => x.NodeId == nodeId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.PendingBlobDeletions
            .Where(x => x.NodeId == nodeId)
            .ExecuteDeleteAsync(cancellationToken);
        db.ClusterNodes.Remove(node);
        await db.SaveChangesAsync(cancellationToken);

        await auditLogs.WriteAsync(
            "ClusterNodeRemoved",
            actor: actor,
            details: $"NodeId={nodeId}; CleanedReplicas={remainingReplicas}",
            cancellationToken: cancellationToken);
    }

    public async Task<GeneratedJoinBundle> CreateJoinTokenAsync(
        CreateJoinTokenRequest request,
        string actor,
        CancellationToken cancellationToken)
    {
        var targetNodeId = request.TargetNodeId?.Trim() ?? string.Empty;
        var targetIp = request.TargetAdvertiseIp?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(targetNodeId) || targetNodeId.Length > 64)
            throw new ArgumentException("TargetNodeId is required (max 64 characters).");
        if (string.IsNullOrWhiteSpace(targetIp) || targetIp.Length > 256)
            throw new ArgumentException("TargetAdvertiseIp is required.");
        if (await db.ClusterNodes.AsNoTracking().AnyAsync(x => x.NodeId == targetNodeId, cancellationToken))
            throw new InvalidOperationException($"NodeId '{targetNodeId}' is already registered in this cluster.");

        var rawSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawSecret))).ToLowerInvariant();
        var expiryMinutes = Math.Clamp(request.ExpiryMinutes, 5, 1440);
        var now = DateTime.UtcNow;
        var expiresUtc = now.AddMinutes(expiryMinutes);
        var failureDomain = string.IsNullOrWhiteSpace(request.FailureDomain) ? "default" : request.FailureDomain.Trim();

        var record = new ClusterJoinToken
        {
            Id = Guid.NewGuid(),
            TokenHash = tokenHash,
            TargetNodeId = targetNodeId,
            TargetAdvertiseIp = targetIp,
            FailureDomain = failureDomain,
            CreatedBy = actor,
            CreatedUtc = now,
            ExpiresUtc = expiresUtc
        };
        db.ClusterJoinTokens.Add(record);
        await db.SaveChangesAsync(cancellationToken);

        await auditLogs.WriteAsync(
            "ClusterJoinTokenCreated",
            actor: actor,
            details: $"TargetNodeId={targetNodeId}; TargetIp={targetIp}; ExpiresUtc={expiresUtc:O}",
            cancellationToken: cancellationToken);

        var envContent = await BuildJoinEnvSnippetAsync(targetNodeId, targetIp, failureDomain, rawSecret, cancellationToken);
        var command = $"docker compose -f docker-compose.cluster.yaml --env-file .env.{targetNodeId} up -d";
        return new GeneratedJoinBundle(record.Id, rawSecret, targetNodeId, targetIp, expiresUtc, envContent, command);
    }

    private async Task<ClusterSetting> GetOrCreatePolicyAsync(CancellationToken cancellationToken)
    {
        var policy = await db.ClusterSettings.SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken);
        if (policy is not null) return policy;

        policy = new ClusterSetting { Id = ClusterSetting.SingletonId };
        db.ClusterSettings.Add(policy);
        await db.SaveChangesAsync(cancellationToken);
        return policy;
    }

    private async Task<string> BuildJoinEnvSnippetAsync(
        string targetNodeId,
        string targetIp,
        string failureDomain,
        string joinToken,
        CancellationToken cancellationToken)
    {
        var opts = clusterOptions.Value;
        var existingIps = (await db.ClusterNodes.AsNoTracking()
            .Where(x => x.AdvertiseEndpoint != "")
            .Select(x => x.AdvertiseEndpoint)
            .ToListAsync(cancellationToken))
            .Select(ExtractHost)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();

        if (!string.IsNullOrWhiteSpace(opts.GaleraPeers))
        {
            foreach (var peer in opts.GaleraPeers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                existingIps.Add(peer);
        }

        if (existingIps.Count == 0)
        {
            var localDetected = NodeIdentityStore.DetectHostLanIPv4Addresses().FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(localDetected)) existingIps.Add(localDetected);
        }

        existingIps.Add(targetIp);
        var peersCsv = string.Join(",", existingIps.Distinct(StringComparer.OrdinalIgnoreCase));
        var peerPort = opts.InternalPort ?? 8080;
        var scheme = opts.AdvertiseEndpoint?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true ? "https" : "http";
        var secretPlaceholder = string.IsNullOrWhiteSpace(opts.SharedSecret) ? "<SET_CLUSTER_SHARED_SECRET>" : opts.SharedSecret;
        var dbPasswordPlaceholder = string.IsNullOrWhiteSpace(configuration["Database:Password"]) ? "<SET_MARIADB_PASSWORD>" : "<COPY_EXISTING_MARIADB_PASSWORD>";

        var sb = new StringBuilder();
        sb.AppendLine($"# Generated for {targetNodeId} (Join Token: {joinToken})");
        sb.AppendLine($"NODE_ID={targetNodeId}");
        sb.AppendLine($"NODE_IP={targetIp}");
        sb.AppendLine($"NODE_FAILURE_DOMAIN={failureDomain}");
        sb.AppendLine($"CLUSTER_ENABLED=true");
        sb.AppendLine($"CLUSTER_ADVERTISE_ENDPOINT={scheme}://{targetIp}:{peerPort}");
        sb.AppendLine($"CLUSTER_SHARED_SECRET={secretPlaceholder}");
        sb.AppendLine($"GALERA_PEERS={peersCsv}");
        sb.AppendLine($"GALERA_BOOTSTRAP=false");
        sb.AppendLine($"DATABASE_AUTO_MIGRATE=false");
        sb.AppendLine($"EAZYSTORAGE_DB_PASSWORD={dbPasswordPlaceholder}");
        sb.AppendLine($"EAZYSTORAGE_ENCRYPTION_MASTER_KEY=<COPY_EXISTING_MASTER_KEY_IF_ENABLED>");
        return sb.ToString();
    }

    private async Task<GaleraClusterStatus> QueryGaleraStatusAsync(CancellationToken cancellationToken)
    {
        if (db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true)
            return new GaleraClusterStatus(false, "Standalone", 1, "Standalone", null);

        try
        {
            var connection = db.Database.GetDbConnection();
            var shouldClose = connection.State != System.Data.ConnectionState.Open;
            if (shouldClose) await connection.OpenAsync(cancellationToken);
            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "SHOW STATUS WHERE Variable_name IN ('wsrep_on','wsrep_local_state_comment','wsrep_cluster_size','wsrep_cluster_status','wsrep_incoming_addresses')";
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                        map[reader.GetString(0)] = reader.GetString(1);
                }

                var isOn = string.Equals(map.GetValueOrDefault("wsrep_on"), "ON", StringComparison.OrdinalIgnoreCase)
                    || map.ContainsKey("wsrep_cluster_size");
                if (!isOn)
                    return new GaleraClusterStatus(false, "Standalone", 1, "Standalone", null);

                var size = int.TryParse(map.GetValueOrDefault("wsrep_cluster_size"), out var parsedSize) ? parsedSize : 1;
                return new GaleraClusterStatus(
                    true,
                    map.GetValueOrDefault("wsrep_local_state_comment") ?? "Unknown",
                    size,
                    map.GetValueOrDefault("wsrep_cluster_status") ?? "Unknown",
                    map.GetValueOrDefault("wsrep_incoming_addresses"));
            }
            finally
            {
                if (shouldClose) await connection.CloseAsync();
            }
        }
        catch
        {
            return new GaleraClusterStatus(false, "Standalone", 1, "Standalone", null);
        }
    }

    private static string ComputeOverallStatus(
        List<ClusterNode> nodes,
        ClusterSetting policy,
        int underReplicated,
        int corruptReplicas,
        GaleraClusterStatus galera)
    {
        var healthyCount = nodes.Count(x => x.Status == ClusterNodeStatus.Healthy);
        if (healthyCount < policy.MinWriteQuorum || corruptReplicas > 0)
            return "Degraded";
        if (galera.IsGaleraEnabled && !string.Equals(galera.ClusterStatus, "Primary", StringComparison.OrdinalIgnoreCase))
            return "Degraded";
        if (underReplicated > 0 || nodes.Any(x => x.Status is ClusterNodeStatus.Offline or ClusterNodeStatus.Draining))
            return "Warning";
        return "Healthy";
    }

    private static string ExtractHost(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;
}
