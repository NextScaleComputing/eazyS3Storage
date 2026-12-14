using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Operations;

public sealed class SystemMonitoringService(
    StorageDbContext db,
    DiskSpaceGuard diskSpaceGuard,
    IHostEnvironment environment,
    IOptions<RecycleBinOptions> recycleOptions,
    IOptions<VersionRetentionOptions> retentionOptions,
    HealthCheckService? healthCheckService = null)
{
    private static readonly DateTime ProcessStartedUtc = DateTime.UtcNow;

    public async Task<SystemOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var health = await GetHealthAsync(cancellationToken);
        var storage = await GetStorageSummaryAsync(now, cancellationToken);
        var users = await GetUsersSummaryAsync(now, cancellationToken);
        var apiKeys = await GetApiKeysSummaryAsync(now, cancellationToken);
        var cleanup = await GetCleanupSummaryAsync(now, cancellationToken);
        var integrity = await GetIntegritySummaryAsync(cancellationToken);

        return new SystemOverviewResponse(
            GetSystemInfo(now),
            health,
            GetDiskStatus(),
            storage,
            users,
            apiKeys,
            cleanup,
            integrity);
    }

    public async Task<SystemHealthResponse> GetHealthAsync(CancellationToken cancellationToken)
    {
        var checkedUtc = DateTime.UtcNow;
        if (healthCheckService is null)
            return new SystemHealthResponse("Unknown", checkedUtc, 0, []);

        var report = await healthCheckService.CheckHealthAsync(cancellationToken);
        var entries = report.Entries
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => new HealthCheckEntryResponse(
                x.Key,
                x.Value.Status.ToString(),
                x.Value.Description,
                Math.Round(x.Value.Duration.TotalMilliseconds, 2),
                x.Value.Exception?.Message))
            .ToList();

        return new SystemHealthResponse(
            report.Status.ToString(),
            checkedUtc,
            Math.Round(report.TotalDuration.TotalMilliseconds, 2),
            entries);
    }

    public DiskSpaceApiResponse GetDiskStatus()
    {
        var status = diskSpaceGuard.GetStatus();
        long? total = status.Capacity?.TotalBytes;
        long? available = status.Capacity?.AvailableBytes;
        long? used = total.HasValue && available.HasValue ? Math.Max(0, total.Value - available.Value) : null;
        double? freePercent = total is > 0 && available.HasValue
            ? Math.Round((double)available.Value / total.Value * 100.0, 2)
            : null;

        return new DiskSpaceApiResponse(
            status.State,
            status.Message,
            total,
            available,
            used,
            freePercent,
            status.MinimumFreeBytes,
            status.WarningFreePercent);
    }

    public async Task<StorageBreakdownResponse> GetStorageBreakdownAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var summary = await GetStorageSummaryAsync(now, cancellationToken);
        var buckets = await GetBucketMetricsAsync(cancellationToken);
        return new StorageBreakdownResponse(summary, buckets);
    }

    public async Task<CleanupMonitoringApiResponse> GetCleanupStatusAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var summary = await GetCleanupSummaryAsync(now, cancellationToken);
        var runs = await db.CleanupRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc)
            .Take(20)
            .Select(x => ToCleanupRunResponse(x))
            .ToListAsync(cancellationToken);
        var failures = await db.CleanupFailures.AsNoTracking()
            .OrderByDescending(x => x.ConsecutiveFailures)
            .ThenByDescending(x => x.LastFailedUtc)
            .Take(50)
            .Select(x => new CleanupFailureApiResponse(
                x.Id, x.Operation, x.ObjectId, x.BucketId,
                x.ConsecutiveFailures, x.FirstFailedUtc, x.LastFailedUtc, x.LastError))
            .ToListAsync(cancellationToken);

        return new CleanupMonitoringApiResponse(summary, BuildCleanupPolicy(), runs, failures);
    }

    public async Task<AuditLogPageResponse> QueryAuditLogsAsync(
        AuditLogQueryRequest request,
        CancellationToken cancellationToken)
    {
        var query = ApplyAuditFilters(db.AuditLogs.AsNoTracking(), request);
        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(x => x.OccurredUtc)
            .Skip(request.Offset)
            .Take(request.Limit)
            .Select(x => new AuditLogItemResponse(
                x.Id, x.OccurredUtc, x.Action, x.Actor, x.CorrelationId,
                x.BucketId, x.ObjectId, x.ObjectVersionId, x.ClientIpAddress, x.Details))
            .ToListAsync(cancellationToken);
        var actions = await db.AuditLogs.AsNoTracking()
            .Select(x => x.Action)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

        return new AuditLogPageResponse(totalCount, request.Limit, request.Offset, items, actions);
    }

    private SystemInfoResponse GetSystemInfo(DateTime now)
    {
        var version = typeof(SystemMonitoringService).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        var uptimeSeconds = Math.Max(0, (long)(now - ProcessStartedUtc).TotalSeconds);
        return new SystemInfoResponse(
            version,
            environment.EnvironmentName,
            Environment.MachineName,
            now,
            ProcessStartedUtc,
            uptimeSeconds);
    }

    private async Task<StorageSummaryResponse> GetStorageSummaryAsync(DateTime now, CancellationToken cancellationToken)
    {
        var bucketStats = await db.Buckets.AsNoTracking()
            .Select(b => new { b.UsedBytes, b.QuotaBytes })
            .ToListAsync(cancellationToken);
        var activeObjects = await db.Objects.CountAsync(cancellationToken);
        var recycledObjects = await db.Objects.IgnoreQueryFilters().CountAsync(x => x.DeletedUtc != null, cancellationToken);
        var totalVersions = await db.ObjectVersions.IgnoreQueryFilters().CountAsync(cancellationToken);
        var protectedObjects = await db.Objects.IgnoreQueryFilters().CountAsync(x => x.IsProtected, cancellationToken);
        var lockedObjects = await db.Objects.IgnoreQueryFilters().CountAsync(
            x => x.LockMode != ObjectLockMode.None && x.RetainUntilUtc != null && x.RetainUntilUtc > now,
            cancellationToken);
        var activeMultiparts = await db.MultipartUploads.CountAsync(cancellationToken);

        return new StorageSummaryResponse(
            bucketStats.Count,
            activeObjects,
            recycledObjects,
            totalVersions,
            protectedObjects,
            lockedObjects,
            activeMultiparts,
            bucketStats.Sum(x => x.UsedBytes),
            bucketStats.Sum(x => x.QuotaBytes ?? 0));
    }

    private async Task<List<BucketStorageMetricsResponse>> GetBucketMetricsAsync(CancellationToken cancellationToken)
    {
        var buckets = await db.Buckets.AsNoTracking()
            .OrderBy(x => x.Name)
            .Select(b => new { b.Id, b.Name, b.CreatedUtc, b.UsedBytes, b.QuotaBytes })
            .ToListAsync(cancellationToken);
        var objectStats = await db.Objects.IgnoreQueryFilters().AsNoTracking()
            .GroupBy(x => x.BucketId)
            .Select(g => new
            {
                BucketId = g.Key,
                Active = g.Count(x => x.DeletedUtc == null),
                Recycled = g.Count(x => x.DeletedUtc != null),
                Protected = g.Count(x => x.IsProtected)
            })
            .ToDictionaryAsync(x => x.BucketId, cancellationToken);
        var versionStats = await db.ObjectVersions.IgnoreQueryFilters().AsNoTracking()
            .GroupBy(x => x.StoredObject!.BucketId)
            .Select(g => new { BucketId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.BucketId, cancellationToken);

        return buckets.Select(b =>
        {
            objectStats.TryGetValue(b.Id, out var obj);
            versionStats.TryGetValue(b.Id, out var ver);
            double? usagePercent = b.QuotaBytes is > 0
                ? Math.Round((double)b.UsedBytes / b.QuotaBytes.Value * 100.0, 2)
                : null;
            return new BucketStorageMetricsResponse(
                b.Id, b.Name, b.CreatedUtc,
                obj?.Active ?? 0, obj?.Recycled ?? 0, obj?.Protected ?? 0,
                ver?.Count ?? 0, b.UsedBytes, b.QuotaBytes,
                b.QuotaBytes / 1000000000m, usagePercent);
        }).ToList();
    }

    private async Task<UsersSummaryResponse> GetUsersSummaryAsync(DateTime now, CancellationToken cancellationToken)
    {
        var users = await db.Users.AsNoTracking()
            .Select(u => new { u.Role, u.IsEnabled, u.LockoutEndUtc })
            .ToListAsync(cancellationToken);
        var byRole = Enum.GetValues<UserRole>()
            .ToDictionary(RoleNames.ToRoleName, role => users.Count(u => u.Role == role));

        return new UsersSummaryResponse(
            users.Count,
            users.Count(u => u.IsEnabled),
            users.Count(u => !u.IsEnabled),
            users.Count(u => u.LockoutEndUtc is { } end && end > now),
            byRole);
    }

    private async Task<ApiKeysSummaryResponse> GetApiKeysSummaryAsync(DateTime now, CancellationToken cancellationToken)
    {
        var keys = await db.ApiKeys.AsNoTracking().ToListAsync(cancellationToken);
        var statuses = keys.Select(k => ApiKeyService.GetStatus(k, now)).ToList();

        return new ApiKeysSummaryResponse(
            keys.Count,
            statuses.Count(s => s == ApiKeyLifecycleStatus.Active),
            statuses.Count(s => s == ApiKeyLifecycleStatus.Suspended),
            statuses.Count(s => s == ApiKeyLifecycleStatus.Expired),
            statuses.Count(s => s == ApiKeyLifecycleStatus.Revoked),
            keys.Count(k => ApiKeyService.HasActiveGraceSecret(k, now)));
    }

    private async Task<CleanupSummaryResponse> GetCleanupSummaryAsync(DateTime now, CancellationToken cancellationToken)
    {
        var cutoff = now.AddDays(-recycleOptions.Value.RetentionDays);
        var expired = db.Objects.IgnoreQueryFilters()
            .Where(x => !x.IsProtected && x.DeletedUtc != null && x.DeletedUtc <= cutoff);
        var lastRun = await db.CleanupRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc)
            .Select(x => ToCleanupRunResponse(x))
            .FirstOrDefaultAsync(cancellationToken);

        return new CleanupSummaryResponse(
            await expired.CountAsync(cancellationToken),
            await expired.SelectMany(x => x.Versions).SumAsync(x => (long?)x.Size, cancellationToken) ?? 0,
            await db.ObjectVersions.IgnoreQueryFilters()
                .CountAsync(x => x.PurgePendingUtc != null && !x.StoredObject!.IsProtected, cancellationToken),
            await db.CleanupRuns.SumAsync(x => (long?)x.ReclaimedBytes, cancellationToken) ?? 0,
            await db.CleanupFailures.CountAsync(cancellationToken),
            await db.CleanupFailures.CountAsync(
                x => x.ConsecutiveFailures >= recycleOptions.Value.FailureAlertThreshold,
                cancellationToken),
            lastRun);
    }

    private async Task<IntegritySummaryResponse> GetIntegritySummaryAsync(CancellationToken cancellationToken)
    {
        var unresolved = await db.IntegrityScrubIssues.CountAsync(x => x.ResolvedUtc == null, cancellationToken);
        var lastRun = await db.IntegrityScrubRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc)
            .Select(x => new { x.StartedUtc, x.CompletedUtc, x.Status, x.BlobsChecked, x.IssuesFound })
            .FirstOrDefaultAsync(cancellationToken);

        return new IntegritySummaryResponse(
            unresolved,
            lastRun?.StartedUtc,
            lastRun?.CompletedUtc,
            lastRun?.Status,
            lastRun?.BlobsChecked ?? 0,
            lastRun?.IssuesFound ?? 0);
    }

    private CleanupPolicyApiResponse BuildCleanupPolicy() => new(
        recycleOptions.Value.RetentionDays,
        recycleOptions.Value.CleanupIntervalMinutes,
        recycleOptions.Value.FailureAlertThreshold,
        retentionOptions.Value.Enabled,
        retentionOptions.Value.RecentDays,
        retentionOptions.Value.MaxRecentVersions,
        retentionOptions.Value.MaxOlderVersions);

    private static IQueryable<AuditLog> ApplyAuditFilters(IQueryable<AuditLog> query, AuditLogQueryRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.Action))
            query = query.Where(x => x.Action == request.Action.Trim());
        if (!string.IsNullOrWhiteSpace(request.Actor))
            query = query.Where(x => x.Actor == request.Actor.Trim());
        if (!string.IsNullOrWhiteSpace(request.CorrelationId))
            query = query.Where(x => x.CorrelationId == request.CorrelationId.Trim());
        if (request.BucketId is not null)
            query = query.Where(x => x.BucketId == request.BucketId);
        if (request.FromUtc is not null)
            query = query.Where(x => x.OccurredUtc >= request.FromUtc.Value.ToUniversalTime());
        if (request.ToUtc is not null)
            query = query.Where(x => x.OccurredUtc <= request.ToUtc.Value.ToUniversalTime());
        return query;
    }

    internal static CleanupRunApiResponse ToCleanupRunResponse(CleanupRun run) => new(
        run.Id, run.StartedUtc, run.CompletedUtc, run.Status,
        run.PurgedObjects, run.PrunedVersions, run.ReclaimedBytes,
        run.FailureCount, run.Error);
}
