using System.Globalization;
using System.Text;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Storage;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Operations;

public sealed class PrometheusMetricsExporter(
    StorageDbContext db,
    DiskSpaceGuard diskSpaceGuard)
{
    public async Task<string> RenderAsync(CancellationToken cancellationToken)
    {
        var sb = new StringBuilder(4096);
        var now = DateTime.UtcNow;

        var buckets = await db.Buckets.AsNoTracking()
            .Select(b => new { b.Name, b.UsedBytes, b.QuotaBytes })
            .ToListAsync(cancellationToken);

        var activeObjects = await db.Objects.CountAsync(cancellationToken);
        var recycledObjects = await db.Objects.IgnoreQueryFilters().CountAsync(x => x.DeletedUtc != null, cancellationToken);
        var versionsTotal = await db.ObjectVersions.IgnoreQueryFilters().CountAsync(cancellationToken);
        var activeMultiparts = await db.MultipartUploads.CountAsync(cancellationToken);
        var cleanupFailures = await db.CleanupFailures.CountAsync(cancellationToken);
        var integrityIssues = await db.IntegrityScrubIssues.CountAsync(x => x.ResolvedUtc == null, cancellationToken);
        var lastScrub = await db.IntegrityScrubRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc)
            .Select(x => (DateTime?)x.CompletedUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var users = await db.Users.AsNoTracking()
            .Select(u => new { u.Role, u.IsEnabled, u.LockoutEndUtc })
            .ToListAsync(cancellationToken);

        var apiKeys = await db.ApiKeys.AsNoTracking()
            .ToListAsync(cancellationToken);

        WriteGauge(sb, "eazystorage_buckets_total", "Total number of storage buckets.", buckets.Count);
        WriteGauge(sb, "eazystorage_objects_active_total", "Total number of active objects.", activeObjects);
        WriteGauge(sb, "eazystorage_objects_recycled_total", "Total number of recycled objects.", recycledObjects);
        WriteGauge(sb, "eazystorage_object_versions_total", "Total number of stored object versions.", versionsTotal);
        WriteGauge(sb, "eazystorage_multipart_uploads_active_total", "Total number of in-progress multipart uploads.", activeMultiparts);
        WriteGauge(sb, "eazystorage_cleanup_failures_unresolved_total", "Total unresolved cleanup failures.", cleanupFailures);
        WriteGauge(sb, "eazystorage_integrity_issues_unresolved_total", "Total unresolved blob integrity issues.", integrityIssues);

        if (lastScrub.HasValue)
        {
            var unix = new DateTimeOffset(DateTime.SpecifyKind(lastScrub.Value, DateTimeKind.Utc)).ToUnixTimeSeconds();
            WriteGauge(sb, "eazystorage_integrity_last_run_timestamp_seconds", "Unix timestamp of last completed integrity scrub.", unix);
        }

        sb.AppendLine("# HELP eazystorage_bucket_used_bytes Logical storage bytes used per bucket.");
        sb.AppendLine("# TYPE eazystorage_bucket_used_bytes gauge");
        long totalUsed = 0;
        foreach (var bucket in buckets)
        {
            totalUsed += bucket.UsedBytes;
            sb.Append("eazystorage_bucket_used_bytes{bucket=\"").Append(EscapeLabel(bucket.Name)).Append("\"} ")
                .AppendLine(bucket.UsedBytes.ToString(CultureInfo.InvariantCulture));
        }
        WriteGauge(sb, "eazystorage_storage_used_bytes_total", "Total logical storage bytes across all buckets.", totalUsed);

        sb.AppendLine("# HELP eazystorage_bucket_quota_bytes Configured quota bytes per bucket (-1 if unlimited).");
        sb.AppendLine("# TYPE eazystorage_bucket_quota_bytes gauge");
        foreach (var bucket in buckets)
        {
            sb.Append("eazystorage_bucket_quota_bytes{bucket=\"").Append(EscapeLabel(bucket.Name)).Append("\"} ")
                .AppendLine((bucket.QuotaBytes ?? -1).ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine("# HELP eazystorage_users_total Number of users by role.");
        sb.AppendLine("# TYPE eazystorage_users_total gauge");
        foreach (var group in users.GroupBy(x => x.Role))
        {
            sb.Append("eazystorage_users_total{role=\"").Append(RoleNames.ToRoleName(group.Key)).Append("\"} ")
                .AppendLine(group.Count().ToString(CultureInfo.InvariantCulture));
        }
        WriteGauge(sb, "eazystorage_users_locked_total", "Number of currently locked-out user accounts.",
            users.Count(u => u.LockoutEndUtc is { } l && l > now));

        sb.AppendLine("# HELP eazystorage_apikeys_total Number of S3 API keys by lifecycle status.");
        sb.AppendLine("# TYPE eazystorage_apikeys_total gauge");
        foreach (var status in Enum.GetValues<ApiKeyLifecycleStatus>())
        {
            var count = apiKeys.Count(k => ApiKeyService.GetStatus(k, now) == status);
            sb.Append("eazystorage_apikeys_total{status=\"").Append(status.ToString().ToLowerInvariant()).Append("\"} ")
                .AppendLine(count.ToString(CultureInfo.InvariantCulture));
        }

        var clusterSetting = await db.ClusterSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken);
        var clusterNodes = await db.ClusterNodes.AsNoTracking().ToListAsync(cancellationToken);
        var pendingDeletions = await db.PendingBlobDeletions.CountAsync(cancellationToken);
        var desiredReplicas = clusterSetting?.DesiredReplicationFactor ?? 1;

        WriteGauge(sb, "eazystorage_cluster_replication_factor", "Configured desired blob replication factor.", desiredReplicas);
        WriteGauge(sb, "eazystorage_cluster_pending_deletions_total", "Queued offline-node blob deletions awaiting recovery.", pendingDeletions);
        sb.AppendLine("# HELP eazystorage_cluster_nodes Number of cluster nodes by status.");
        sb.AppendLine("# TYPE eazystorage_cluster_nodes gauge");
        foreach (var status in Enum.GetValues<ClusterNodeStatus>())
        {
            var count = clusterNodes.Count(n => n.Status == status);
            sb.Append("eazystorage_cluster_nodes{status=\"").Append(status.ToString().ToLowerInvariant()).Append("\"} ")
                .AppendLine(count.ToString(CultureInfo.InvariantCulture));
        }

        var healthyNodeIds = clusterNodes
            .Where(n => n.Status == ClusterNodeStatus.Healthy)
            .Select(n => n.NodeId)
            .ToArray();
        var underReplicated = desiredReplicas > 1
            ? await db.ObjectVersions.AsNoTracking()
                .Where(v => v.PurgePendingUtc == null
                    && v.StorageLocations.Count(l => l.ReplicaState == BlobReplicaState.Committed && healthyNodeIds.Contains(l.NodeId)) < desiredReplicas)
                .CountAsync(cancellationToken)
            : 0;
        WriteGauge(sb, "eazystorage_cluster_under_replicated_versions_total", "Object versions currently below target replication factor.", underReplicated);

        var disk = diskSpaceGuard.GetStatus();
        if (disk.Capacity is { TotalBytes: > 0 } capacity)
        {
            var freePercent = (double)capacity.AvailableBytes / capacity.TotalBytes * 100.0;
            WriteGauge(sb, "eazystorage_disk_total_bytes", "Total storage volume capacity in bytes.", capacity.TotalBytes);
            WriteGauge(sb, "eazystorage_disk_free_bytes", "Available storage volume capacity in bytes.", capacity.AvailableBytes);
            sb.AppendLine("# HELP eazystorage_disk_free_percent Available storage volume percentage.");
            sb.AppendLine("# TYPE eazystorage_disk_free_percent gauge");
            sb.Append("eazystorage_disk_free_percent ").AppendLine(freePercent.ToString("F2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static void WriteGauge(StringBuilder sb, string name, string help, long value)
    {
        sb.Append("# HELP ").Append(name).Append(' ').AppendLine(help);
        sb.Append("# TYPE ").Append(name).AppendLine(" gauge");
        sb.Append(name).Append(' ').AppendLine(value.ToString(CultureInfo.InvariantCulture));
    }

    private static string EscapeLabel(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
