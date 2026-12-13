using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(ExpiresUtc))]
public class ClusterLease
{
    [Key]
    [MaxLength(64)]
    public required string Name { get; set; }

    [MaxLength(64)]
    public required string OwnerNodeId { get; set; }

    public Guid LeaseToken { get; set; } = Guid.NewGuid();

    public DateTime AcquiredUtc { get; set; } = DateTime.UtcNow;

    public DateTime ExpiresUtc { get; set; }
}
