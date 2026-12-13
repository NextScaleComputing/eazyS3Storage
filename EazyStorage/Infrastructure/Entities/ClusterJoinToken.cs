using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(TokenHash), IsUnique = true)]
[Index(nameof(ExpiresUtc))]
public class ClusterJoinToken
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(64)]
    public required string TokenHash { get; set; }

    [MaxLength(64)]
    public required string TargetNodeId { get; set; }

    [MaxLength(256)]
    public required string TargetAdvertiseIp { get; set; }

    [MaxLength(64)]
    public string FailureDomain { get; set; } = "default";

    [MaxLength(128)]
    public required string CreatedBy { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime ExpiresUtc { get; set; }

    public DateTime? ConsumedUtc { get; set; }

    [MaxLength(64)]
    public string? ConsumedByNodeId { get; set; }
}
