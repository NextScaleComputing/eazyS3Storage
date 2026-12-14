namespace EazyStorage.Service.ViewModels.Dashboard;

public class BucketListItemViewModel
{
    public Guid Id { get; init; }
    public required string Name { get; init; }
    public DateTime CreatedUtc { get; init; }
    public int ObjectCount { get; init; }
    public long? QuotaBytes { get; init; }
    public long UsedBytes { get; init; }
}
