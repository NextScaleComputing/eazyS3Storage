using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(StartedUtc))]
public class CleanupRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    [MaxLength(32)]
    public string Status { get; set; } = "Running";
    public int PurgedObjects { get; set; }
    public int PrunedVersions { get; set; }
    public long ReclaimedBytes { get; set; }
    public int FailureCount { get; set; }
    [MaxLength(2048)]
    public string? Error { get; set; }
}
