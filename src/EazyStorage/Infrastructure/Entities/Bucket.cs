using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(Name), IsUnique = true)]
public class Bucket
{
    private ICollection<StoredObject>? objects;
    private ICollection<ObjectFolder>? objectFolders;

    [Key]
    public Guid Id { get; set; }

    [MaxLength(63)]
    public required string Name { get; set; }

    [MaxLength(500)]
    public string? Description { get; set; }

    public long? QuotaBytes { get; set; }
    public long UsedBytes { get; set; }
    public int? ObjectExpirationDays { get; set; }
    public int? RecycleRetentionDaysOverride { get; set; }
    public int? MaxRecentVersionsOverride { get; set; }
    public int? MaxOlderVersionsOverride { get; set; }
    public string? CorsRulesJson { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public virtual ICollection<StoredObject> Objects => objects ??= new List<StoredObject>();
    public virtual ICollection<ObjectFolder> ObjectFolders => objectFolders ??= new List<ObjectFolder>();
}
