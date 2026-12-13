namespace EazyStorage.Service.ViewModels.Dashboard;

public sealed class BucketStorageUsageViewModel
{
    public long UsedBytes { get; init; }
    public long? QuotaBytes { get; init; }
    public double PercentUsed => QuotaBytes is > 0
        ? Math.Clamp(100d * UsedBytes / QuotaBytes.Value, 0, 100)
        : QuotaBytes == 0 ? 100 : 0;
    public bool IsFull => QuotaBytes.HasValue && UsedBytes >= QuotaBytes.Value;
}
