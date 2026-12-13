using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

public enum ClusterNodeStatus
{
    Healthy = 0,
    ReadOnly = 1,
    Draining = 2,
    Offline = 3
}

[Index(nameof(NodeId), IsUnique = true)]
[Index(nameof(Status), nameof(LastHeartbeatUtc))]
public class ClusterNode
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(64)]
    public required string NodeId { get; set; }

    public Guid InstanceId { get; set; }

    [MaxLength(512)]
    public string AdvertiseEndpoint { get; set; } = string.Empty;

    [MaxLength(64)]
    public string FailureDomain { get; set; } = "default";

    public ClusterNodeStatus Status { get; set; } = ClusterNodeStatus.Healthy;

    public long CapacityBytes { get; set; }

    public long FreeBytes { get; set; }

    [MaxLength(64)]
    public string? Version { get; set; }

    public DateTime JoinedUtc { get; set; } = DateTime.UtcNow;

    public DateTime LastHeartbeatUtc { get; set; } = DateTime.UtcNow;
}
