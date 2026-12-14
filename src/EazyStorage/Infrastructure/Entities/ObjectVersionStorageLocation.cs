using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

public enum BlobReplicaState
{
    Pending = 0,
    Committed = 1,
    Corrupt = 2,
    Deleting = 3
}

[Index(nameof(ObjectVersionId), nameof(NodeId), IsUnique = true)]
[Index(nameof(NodeId), nameof(ReplicaState))]
[Index(nameof(MetadataCheck))]
public class ObjectVersionStorageLocation
{
    public const string DefaultNodeId = "node-1";

    [Key]
    public Guid Id { get; set; }

    public Guid ObjectVersionId { get; set; }

    [MaxLength(64)]
    public string NodeId { get; set; } = DefaultNodeId;

    public BlobReplicaState ReplicaState { get; set; } = BlobReplicaState.Committed;

    [MaxLength(2048)]
    public required string PhysicalPath { get; set; }

    public bool MetadataCheck { get; set; }

    public DateTime? LastVerifiedUtc { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public virtual ObjectVersion? ObjectVersion { get; set; }
}
