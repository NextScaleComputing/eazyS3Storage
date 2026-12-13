using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(Operation), nameof(ObjectId), IsUnique = true)]
[Index(nameof(ConsecutiveFailures))]
public class CleanupFailure
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(32)]
    public required string Operation { get; set; }
    public Guid BucketId { get; set; }
    public Guid ObjectId { get; set; }
    public DateTime FirstFailedUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastFailedUtc { get; set; } = DateTime.UtcNow;
    public int ConsecutiveFailures { get; set; }
    [MaxLength(2048)]
    public required string LastError { get; set; }
}
