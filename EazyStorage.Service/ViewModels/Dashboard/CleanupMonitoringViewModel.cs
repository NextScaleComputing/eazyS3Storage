using EazyStorage.Infrastructure.Entities;

namespace EazyStorage.Service.ViewModels.Dashboard;

public sealed class CleanupMonitoringViewModel
{
    public int ExpiredObjects { get; init; }
    public long ExpiredLogicalBytes { get; init; }
    public int PendingVersions { get; init; }
    public long ReclaimedBytes { get; init; }
    public int UnresolvedFailures { get; init; }
    public int RepeatedFailures { get; init; }
    public int FailureAlertThreshold { get; init; }
    public int CleanupIntervalMinutes { get; init; }
    public bool RetentionEnabled { get; init; }
    public int RecentDays { get; init; }
    public int RecentLimit { get; init; }
    public int OlderLimit { get; init; }
    public IReadOnlyList<CleanupRun> Runs { get; init; } = [];
    public IReadOnlyList<CleanupFailure> Failures { get; init; } = [];
    public bool IsOverdue => Runs.Count == 0 || DateTime.UtcNow - Runs[0].StartedUtc > TimeSpan.FromMinutes(CleanupIntervalMinutes * 2);
}
