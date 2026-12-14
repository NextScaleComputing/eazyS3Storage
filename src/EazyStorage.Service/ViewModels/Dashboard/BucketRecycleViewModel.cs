namespace EazyStorage.Service.ViewModels.Dashboard;

public sealed class BucketRecycleViewModel
{
    public required Guid BucketId { get; init; }
    public required string BucketName { get; init; }
    public int RetentionDays { get; init; }
    public int CleanupIntervalMinutes { get; init; }
    public string? Search { get; init; }
    public Guid? FolderId { get; init; }
    public string? FolderPath { get; init; }
    public DateTime? DeletedFromUtc { get; init; }
    public DateTime? DeletedToUtc { get; init; }
    public long TotalRetainedBytes { get; init; }
    public long FilteredRetainedBytes { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalItems { get; init; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalItems / (double)PageSize));
    public required IReadOnlyList<RecycledObjectViewModel> Objects { get; init; }
}

public sealed class RecycledObjectViewModel
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public string? ShortName { get; init; }
    public DateTime DeletedUtc { get; init; }
    public int VersionCount { get; init; }
    public long TotalSize { get; init; }
    public string DisplayName => string.IsNullOrWhiteSpace(ShortName) ? Key.Split('/').Last() : ShortName;
}
