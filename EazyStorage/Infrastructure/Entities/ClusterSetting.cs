using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Infrastructure.Entities;

public class ClusterSetting
{
    public const int SingletonId = 1;

    [Key]
    public int Id { get; set; } = SingletonId;

    public Guid ClusterId { get; set; } = Guid.NewGuid();

    public int DesiredReplicationFactor { get; set; } = 1;

    public int MinWriteQuorum { get; set; } = 1;

    public long BackfillMaxBytesPerSecond { get; set; } = 50L * 1024 * 1024;

    public int BackfillMaxConcurrency { get; set; } = 2;

    public int HeartbeatTimeoutSeconds { get; set; } = 45;

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
