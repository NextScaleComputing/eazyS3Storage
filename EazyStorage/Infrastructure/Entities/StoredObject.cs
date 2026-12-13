using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

public enum ObjectLockMode
{
    None = 0,
    Governance = 1,
    Compliance = 2
}

[Index(nameof(BucketId), nameof(KeyHash), IsUnique = true)]
[Index(nameof(ParentObjectFolderId))]
[Index(nameof(DeletedUtc))]
public class StoredObject
{
    private ICollection<ObjectTag>? tags;
    private ICollection<ObjectVersion>? versions;

    [Key]
    public Guid Id { get; set; }

    public Guid BucketId { get; set; }

    public Guid? ParentObjectFolderId { get; set; }

    [MaxLength(1024)]
    public required string Key { get; set; }

    [MaxLength(64)]
    public string? KeyHash { get; set; }

    [MaxLength(255)]
    public string? ShortName { get; set; }

    public Guid? CurrentVersionId { get; set; }

    public DateTime? DeletedUtc { get; set; }
    public bool IsProtected { get; set; }
    public ObjectLockMode LockMode { get; set; } = ObjectLockMode.None;
    public DateTime? RetainUntilUtc { get; set; }
    public DateTime? ProtectionChangedUtc { get; set; }
    [MaxLength(256)]
    public string? ProtectionChangedBy { get; set; }
    [MaxLength(512)]
    public string? ProtectionReason { get; set; }

    public bool IsActivelyProtected(DateTime? utcNow = null) =>
        IsProtected || (LockMode != ObjectLockMode.None && RetainUntilUtc is { } retain && retain > (utcNow ?? DateTime.UtcNow));

    public bool IsUnderComplianceLock(DateTime? utcNow = null) =>
        LockMode == ObjectLockMode.Compliance && RetainUntilUtc is { } retain && retain > (utcNow ?? DateTime.UtcNow);

    public virtual Bucket? Bucket { get; set; }
    public virtual ObjectFolder? ParentObjectFolder { get; set; }
    public virtual ObjectVersion? CurrentVersion { get; set; }
    public virtual ICollection<ObjectTag> Tags => tags ??= new List<ObjectTag>();
    public virtual ICollection<ObjectVersion> Versions => versions ??= new List<ObjectVersion>();
}
