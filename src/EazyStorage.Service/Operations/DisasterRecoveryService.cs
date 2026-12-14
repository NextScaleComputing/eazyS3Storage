using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.S3API;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Storage;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Operations;

public sealed record DrCheckItem(string Name, string Status, string Details);

public sealed record DrReadinessReport(
    string OverallStatus,
    DateTime GeneratedUtc,
    bool EncryptionEnabled,
    int UnresolvedIntegrityIssues,
    int UnresolvedCleanupFailures,
    DateTime? LastScrubCompletedUtc,
    IReadOnlyList<DrCheckItem> Checks);

public sealed record DrManifestExport(
    DateTime ExportedUtc,
    string HostName,
    bool EncryptionEnabled,
    int TotalBuckets,
    int TotalUsers,
    int TotalApiKeys,
    int ActiveObjects,
    int RecycledObjects,
    long TotalUsedBytes,
    IReadOnlyList<object> Buckets,
    IReadOnlyList<object> Users,
    IReadOnlyList<object> ApiKeys);

public sealed class DisasterRecoveryService(
    StorageDbContext db,
    IWebHostEnvironment environment,
    IConfiguration configuration,
    DiskSpaceGuard diskSpaceGuard,
    IBlobEncryptionService encryptionService)
{
    public async Task<DrReadinessReport> GetReadinessAsync(CancellationToken cancellationToken)
    {
        var checks = new List<DrCheckItem>();

        var dbHealthy = await db.Database.CanConnectAsync(cancellationToken);
        checks.Add(new DrCheckItem("MariaDB Connectivity", dbHealthy ? "Healthy" : "Degraded", dbHealthy ? "Database connection verified." : "Cannot connect to database."));

        var dbDpKeys = await db.DataProtectionKeys.CountAsync(cancellationToken);
        var dataRoot = Path.Combine(environment.ContentRootPath, "data");
        var dpKeysDir = Path.Combine(dataRoot, "DataProtection-Keys");
        var dpKeyFiles = Directory.Exists(dpKeysDir) ? Directory.GetFiles(dpKeysDir, "key-*.xml").Length : 0;
        var totalDpKeys = dbDpKeys + dpKeyFiles;
        checks.Add(new DrCheckItem(
            "DataProtection Key Persistence",
            totalDpKeys > 0 ? "Healthy" : "Warning",
            dbDpKeys > 0
                ? $"{dbDpKeys} DataProtection key(s) persisted in MariaDB (shared across all cluster nodes)."
                : dpKeyFiles > 0
                    ? $"{dpKeyFiles} persisted key file(s) found under {dpKeysDir}. Back up alongside MariaDB to preserve encrypted API keys."
                    : $"No DataProtection keys found in MariaDB or under {dpKeysDir} yet."));

        var disk = diskSpaceGuard.GetStatus();
        var diskStatus = disk.State is "Critical" or "Unavailable" ? "Degraded" : disk.State == "Warning" ? "Warning" : "Healthy";
        var diskDetails = disk.Capacity is { TotalBytes: > 0 } cap
            ? $"Available: {ByteSizeFormatter.Format(cap.AvailableBytes)} / {ByteSizeFormatter.Format(cap.TotalBytes)} ({(double)cap.AvailableBytes / cap.TotalBytes * 100.0:F1}% free). {disk.Message}"
            : disk.Message;
        checks.Add(new DrCheckItem("Storage Volume Space", diskStatus, diskDetails));

        checks.Add(new DrCheckItem(
            "SSE-S3 Blob Encryption at Rest",
            encryptionService.IsEnabled ? "Healthy" : "Warning",
            encryptionService.IsEnabled
                ? "AES-256-GCM chunked envelope encryption is active. Ensure Storage__Encryption__MasterKey is backed up securely."
                : "Disabled (blobs stored plaintext). Set Storage__Encryption__MasterKey to enable SSE-S3 encryption."));

        var usingDefaults = AdminCredentialValidator.IsUsingDefaultAdminPassword(configuration)
            || AdminCredentialValidator.IsUsingDefaultS3Key(configuration);
        checks.Add(new DrCheckItem(
            "Bootstrap Credential Hygiene",
            usingDefaults ? "Warning" : "Healthy",
            usingDefaults
                ? "Default fallback credential (P@ssw0rd@1) is still active for Admin or default S3 key."
                : "Custom environment credentials are configured."));

        var unresolvedIssues = await db.IntegrityScrubIssues.CountAsync(x => x.ResolvedUtc == null, cancellationToken);
        var lastScrub = await db.IntegrityScrubRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc)
            .FirstOrDefaultAsync(cancellationToken);
        checks.Add(new DrCheckItem(
            "Blob Integrity Scrubber",
            unresolvedIssues > 0 ? "Degraded" : lastScrub is null ? "Warning" : "Healthy",
            unresolvedIssues > 0
                ? $"{unresolvedIssues} unresolved integrity issue(s) detected."
                : lastScrub is null
                    ? "No integrity scrub run has completed yet."
                    : $"Last run {lastScrub.Status} at {lastScrub.CompletedUtc:u} ({lastScrub.BlobsChecked} blobs verified)."));

        var unresolvedCleanup = await db.CleanupFailures.CountAsync(cancellationToken);
        checks.Add(new DrCheckItem(
            "Recycle & Retention Cleanup",
            unresolvedCleanup > 0 ? "Warning" : "Healthy",
            unresolvedCleanup > 0 ? $"{unresolvedCleanup} unresolved cleanup failure(s)." : "No unresolved cleanup failures."));

        var clusterSetting = await db.ClusterSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken);
        var clusterNodes = await db.ClusterNodes.AsNoTracking().ToListAsync(cancellationToken);
        if (clusterNodes.Count > 1 || (clusterSetting?.DesiredReplicationFactor ?? 1) > 1)
        {
            var desired = clusterSetting?.DesiredReplicationFactor ?? 1;
            var healthyCount = clusterNodes.Count(x => x.Status == ClusterNodeStatus.Healthy);
            var offlineCount = clusterNodes.Count(x => x.Status == ClusterNodeStatus.Offline);
            var clusterStatus = healthyCount < (clusterSetting?.MinWriteQuorum ?? 1)
                ? "Degraded"
                : offlineCount > 0 || healthyCount < desired
                    ? "Warning"
                    : "Healthy";
            checks.Add(new DrCheckItem(
                "Cluster Replication Topology",
                clusterStatus,
                $"{healthyCount}/{clusterNodes.Count} node(s) healthy; target replication R={desired}, write quorum W={clusterSetting?.MinWriteQuorum ?? 1}."));
        }

        var overall = checks.Any(c => c.Status == "Degraded")
            ? "Degraded"
            : checks.Any(c => c.Status == "Warning")
                ? "Warning"
                : "Healthy";

        return new DrReadinessReport(
            overall,
            DateTime.UtcNow,
            encryptionService.IsEnabled,
            unresolvedIssues,
            unresolvedCleanup,
            lastScrub?.CompletedUtc,
            checks);
    }

    public async Task<DrManifestExport> ExportManifestAsync(CancellationToken cancellationToken)
    {
        var buckets = await db.Buckets.AsNoTracking().OrderBy(b => b.Name).ToListAsync(cancellationToken);
        var users = await db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync(cancellationToken);
        var keys = await db.ApiKeys.AsNoTracking().Include(k => k.BucketPermissions).ThenInclude(p => p.Bucket).OrderBy(k => k.Name).ToListAsync(cancellationToken);
        var activeObjects = await db.Objects.CountAsync(cancellationToken);
        var recycledObjects = await db.Objects.IgnoreQueryFilters().CountAsync(x => x.DeletedUtc != null, cancellationToken);

        return new DrManifestExport(
            DateTime.UtcNow,
            Environment.MachineName,
            encryptionService.IsEnabled,
            buckets.Count,
            users.Count,
            keys.Count,
            activeObjects,
            recycledObjects,
            buckets.Sum(b => b.UsedBytes),
            buckets.Select(b => (object)new
            {
                b.Id,
                b.Name,
                b.Description,
                b.QuotaBytes,
                b.UsedBytes,
                b.ObjectExpirationDays,
                b.RecycleRetentionDaysOverride,
                b.MaxRecentVersionsOverride,
                b.MaxOlderVersionsOverride,
                CorsRules = BucketCorsEvaluator.Parse(b.CorsRulesJson),
                b.CreatedUtc
            }).ToList(),
            users.Select(u => (object)new
            {
                u.Id,
                u.Username,
                u.DisplayName,
                Role = RoleNames.ToRoleName(u.Role),
                u.IsEnabled,
                u.IsSystemManaged,
                u.CreatedUtc,
                u.LastLoginUtc
            }).ToList(),
            keys.Select(k => (object)new
            {
                k.Id,
                k.Name,
                k.AccessKey,
                Status = ApiKeyService.GetStatus(k).ToString(),
                k.AllBuckets,
                GlobalPermission = k.GlobalPermission.ToString(),
                k.IsSystemManaged,
                k.ExpiresUtc,
                k.CreatedUtc,
                k.LastUsedUtc,
                BucketGrants = k.BucketPermissions.Select(g => new { g.BucketId, BucketName = g.Bucket?.Name, Permission = g.Permission.ToString() })
            }).ToList());
    }
}
