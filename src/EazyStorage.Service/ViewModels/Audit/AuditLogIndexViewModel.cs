namespace EazyStorage.Service.ViewModels.Audit;

public sealed class AuditLogIndexViewModel
{
    public string? Action { get; init; }
    public string? Actor { get; init; }
    public string? CorrelationId { get; init; }
    public Guid? BucketId { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public IReadOnlyList<AuditLogListItemViewModel> Entries { get; init; } = [];
}

public sealed class AuditLogListItemViewModel
{
    public DateTime OccurredUtc { get; init; }
    public required string Action { get; init; }
    public string? Actor { get; init; }
    public string? CorrelationId { get; init; }
    public Guid? BucketId { get; init; }
    public Guid? ObjectId { get; init; }
    public Guid? ObjectVersionId { get; init; }
    public string? ClientIpAddress { get; init; }
    public string? Details { get; init; }
}
