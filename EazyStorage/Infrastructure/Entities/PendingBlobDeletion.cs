using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(NodeId), nameof(NextAttemptUtc))]
public class PendingBlobDeletion
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(64)]
    public required string NodeId { get; set; }

    public Guid BucketId { get; set; }

    [MaxLength(2048)]
    public required string PhysicalPath { get; set; }

    public bool DeleteMetadataSidecar { get; set; } = true;

    public int AttemptCount { get; set; }

    [MaxLength(1024)]
    public string? LastError { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime NextAttemptUtc { get; set; } = DateTime.UtcNow;
}
