using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(OccurredUtc))]
[Index(nameof(Action), nameof(OccurredUtc))]
[Index(nameof(BucketId), nameof(OccurredUtc))]
[Index(nameof(ObjectId), nameof(OccurredUtc))]
[Index(nameof(CorrelationId))]
public class AuditLog
{
    [Key]
    public Guid Id { get; set; }

    public DateTime OccurredUtc { get; set; } = DateTime.UtcNow;

    [MaxLength(128)]
    public required string Action { get; set; }

    [MaxLength(256)]
    public string? Actor { get; set; }

    [MaxLength(128)]
    public string? CorrelationId { get; set; }

    public Guid? BucketId { get; set; }
    public Guid? ObjectId { get; set; }
    public Guid? ObjectVersionId { get; set; }

    [MaxLength(64)]
    public string? ClientIpAddress { get; set; }

    [MaxLength(2048)]
    public string? Details { get; set; }
}
