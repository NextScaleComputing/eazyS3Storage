using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(StoredObjectId), nameof(CreatedUtc))]
[Index(nameof(BlobHash))]
public class ObjectVersion
{
    private ICollection<ObjectVersionStorageLocation>? storageLocations;

    [Key]
    public Guid Id { get; set; }

    public Guid StoredObjectId { get; set; }

    [MaxLength(128)]
    public string? SourceAccessKey { get; set; }

    [MaxLength(64)]
    public required string BlobHash { get; set; }

    [MaxLength(32)]
    public required string Md5Hash { get; set; }

    [MaxLength(128)]
    public string? ETag { get; set; }

    public bool IsEncrypted { get; set; }

    public string EffectiveETag => string.IsNullOrEmpty(ETag) ? Md5Hash : ETag;

    [MaxLength(255)]
    public required string ContentType { get; set; }
    [MaxLength(2048)]
    public string? ContentDisposition { get; set; }
    [MaxLength(2048)]
    public string? CacheControl { get; set; }
    public string? UserMetadataJson { get; set; }
    public long Size { get; set; }
    public DateTime? PurgePendingUtc { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public virtual StoredObject? StoredObject { get; set; }
    public virtual ICollection<ObjectVersionStorageLocation> StorageLocations => storageLocations ??= new List<ObjectVersionStorageLocation>();
}
