using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(StartedUtc))]
public class IntegrityScrubRun
{
    private ICollection<IntegrityScrubIssue>? issues;

    [Key]
    public Guid Id { get; set; }

    [MaxLength(64)]
    public string NodeId { get; set; } = ObjectVersionStorageLocation.DefaultNodeId;

    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? CompletedUtc { get; set; }

    public int BlobsChecked { get; set; }

    public int IssuesFound { get; set; }

    public long BytesVerified { get; set; }

    [MaxLength(32)]
    public required string Status { get; set; }

    [MaxLength(1024)]
    public string? ErrorMessage { get; set; }

    public virtual ICollection<IntegrityScrubIssue> Issues => issues ??= new List<IntegrityScrubIssue>();
}

[Index(nameof(DetectedUtc))]
[Index(nameof(ResolvedUtc))]
public class IntegrityScrubIssue
{
    [Key]
    public Guid Id { get; set; }

    public Guid ScrubRunId { get; set; }

    public Guid BucketId { get; set; }

    public Guid ObjectVersionId { get; set; }

    [MaxLength(64)]
    public string NodeId { get; set; } = ObjectVersionStorageLocation.DefaultNodeId;

    [MaxLength(1024)]
    public required string PhysicalPath { get; set; }

    [MaxLength(64)]
    public required string ExpectedBlobHash { get; set; }

    [MaxLength(64)]
    public string? ActualBlobHash { get; set; }

    [MaxLength(64)]
    public required string IssueType { get; set; }

    [MaxLength(1024)]
    public string? Details { get; set; }

    public DateTime DetectedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? ResolvedUtc { get; set; }

    public virtual IntegrityScrubRun? ScrubRun { get; set; }
}
