using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Service.Areas.AdminAPI.Models;

public sealed record SystemInfoResponse(
    string Version,
    string Environment,
    string MachineName,
    DateTime ServerTimeUtc,
    DateTime StartedUtc,
    long UptimeSeconds);

public sealed record HealthCheckEntryResponse(
    string Name,
    string Status,
    string? Description,
    double DurationMs,
    string? Error);

public sealed record SystemHealthResponse(
    string Status,
    DateTime CheckedUtc,
    double TotalDurationMs,
    IReadOnlyList<HealthCheckEntryResponse> Entries);

public sealed record DiskSpaceApiResponse(
    string State,
    string Message,
    long? TotalBytes,
    long? AvailableBytes,
    long? UsedBytes,
    double? FreePercent,
    long MinimumFreeBytes,
    int WarningFreePercent);

public sealed record BucketStorageMetricsResponse(
    Guid Id,
    string Name,
    DateTime CreatedUtc,
    int ActiveObjects,
    int RecycledObjects,
    int ProtectedObjects,
    int VersionCount,
    long UsedBytes,
    long? QuotaBytes,
    decimal? QuotaGB,
    double? UsagePercent);

public sealed record StorageSummaryResponse(
    int BucketCount,
    int ActiveObjects,
    int RecycledObjects,
    int TotalVersions,
    int ProtectedObjects,
    int LockedObjects,
    int ActiveMultipartUploads,
    long TotalUsedBytes,
    long TotalQuotaBytes);

public sealed record StorageBreakdownResponse(
    StorageSummaryResponse Summary,
    IReadOnlyList<BucketStorageMetricsResponse> Buckets);

public sealed record UsersSummaryResponse(
    int Total,
    int Enabled,
    int Disabled,
    int LockedOut,
    IReadOnlyDictionary<string, int> ByRole);

public sealed record ApiKeysSummaryResponse(
    int Total,
    int Active,
    int Suspended,
    int Expired,
    int Revoked,
    int ActiveGraceSecrets);

public sealed record CleanupRunApiResponse(
    Guid Id,
    DateTime StartedUtc,
    DateTime? CompletedUtc,
    string Status,
    int PurgedObjects,
    int PrunedVersions,
    long ReclaimedBytes,
    int FailureCount,
    string? Error);

public sealed record CleanupFailureApiResponse(
    Guid Id,
    string Operation,
    Guid ObjectId,
    Guid BucketId,
    int ConsecutiveFailures,
    DateTime FirstFailedUtc,
    DateTime LastFailedUtc,
    string LastError);

public sealed record CleanupPolicyApiResponse(
    int RecycleRetentionDays,
    int CleanupIntervalMinutes,
    int FailureAlertThreshold,
    bool VersionRetentionEnabled,
    int RecentDays,
    int MaxRecentVersions,
    int MaxOlderVersions);

public sealed record CleanupSummaryResponse(
    int ExpiredObjects,
    long ExpiredLogicalBytes,
    int PendingPurgeVersions,
    long TotalReclaimedBytes,
    int UnresolvedFailures,
    int RepeatedFailures,
    CleanupRunApiResponse? LastRun);

public sealed record CleanupMonitoringApiResponse(
    CleanupSummaryResponse Summary,
    CleanupPolicyApiResponse Policy,
    IReadOnlyList<CleanupRunApiResponse> Runs,
    IReadOnlyList<CleanupFailureApiResponse> Failures);

public sealed record IntegritySummaryResponse(
    int UnresolvedIssues,
    DateTime? LastRunStartedUtc,
    DateTime? LastRunCompletedUtc,
    string? LastRunStatus,
    int LastRunBlobsChecked,
    int LastRunIssuesFound);

public sealed record SystemOverviewResponse(
    SystemInfoResponse System,
    SystemHealthResponse Health,
    DiskSpaceApiResponse Disk,
    StorageSummaryResponse Storage,
    UsersSummaryResponse Users,
    ApiKeysSummaryResponse ApiKeys,
    CleanupSummaryResponse Cleanup,
    IntegritySummaryResponse Integrity);

public sealed class AuditLogQueryRequest
{
    public string? Action { get; set; }
    public string? Actor { get; set; }
    public string? CorrelationId { get; set; }
    public Guid? BucketId { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }

    [Range(1, 500)]
    public int Limit { get; set; } = 100;

    [Range(0, int.MaxValue)]
    public int Offset { get; set; } = 0;
}

public sealed record AuditLogItemResponse(
    Guid Id,
    DateTime OccurredUtc,
    string Action,
    string Actor,
    string? CorrelationId,
    Guid? BucketId,
    Guid? ObjectId,
    Guid? ObjectVersionId,
    string? ClientIpAddress,
    string? Details);

public sealed record AuditLogPageResponse(
    int TotalCount,
    int Limit,
    int Offset,
    IReadOnlyList<AuditLogItemResponse> Items,
    IReadOnlyList<string> AvailableActions);

public sealed class BucketObjectQueryRequest
{
    public string? Prefix { get; set; }
    public string? Search { get; set; }

    [Range(1, 500)]
    public int Limit { get; set; } = 100;

    [Range(0, int.MaxValue)]
    public int Offset { get; set; } = 0;
}

public sealed record BucketObjectSummaryResponse(
    Guid Id,
    Guid BucketId,
    string Key,
    string? ContentType,
    long Size,
    int VersionCount,
    bool IsProtected,
    string LockMode,
    DateTime? RetainUntilUtc,
    DateTime? LastModifiedUtc);

public sealed record BucketObjectPageResponse(
    Guid BucketId,
    string BucketName,
    int TotalCount,
    int Limit,
    int Offset,
    IReadOnlyList<BucketObjectSummaryResponse> Items);

public sealed record RecycledObjectSummaryResponse(
    Guid Id,
    Guid BucketId,
    string Key,
    long TotalBytes,
    int VersionCount,
    bool IsProtected,
    string LockMode,
    DateTime? RetainUntilUtc,
    DateTime DeletedUtc);

public sealed record RecycledObjectPageResponse(
    Guid BucketId,
    string BucketName,
    int TotalCount,
    int Limit,
    int Offset,
    IReadOnlyList<RecycledObjectSummaryResponse> Items);
