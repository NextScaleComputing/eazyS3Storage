namespace EazyStorage.Service.ViewModels.Dashboard;

public class DashboardViewModel
{
    public int BucketCount { get; init; }
    public int ObjectCount { get; init; }
    public int ApiKeyCount { get; init; }
    public int UserCount { get; init; }
    public int ClusterNodeCount { get; init; }
    public CleanupMonitoringViewModel? Cleanup { get; init; }
}
