using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(BucketId), nameof(PathHash), IsUnique = true)]
public class ObjectFolder
{
    private ICollection<ObjectFolder>? childObjectFolders;
    private ICollection<StoredObject>? storedObjects;

    [Key]
    public Guid Id { get; set; }

    public Guid BucketId { get; set; }

    public Guid? ParentObjectFolderId { get; set; }

    [MaxLength(255)]
    public required string Name { get; set; }

    [MaxLength(255)]
    public string? ShortName { get; set; }

    [MaxLength(1024)]
    public required string Path { get; set; }

    [MaxLength(64)]
    public string? PathHash { get; set; }

    public virtual Bucket? Bucket { get; set; }
    public virtual ObjectFolder? ParentObjectFolder { get; set; }
    public virtual ICollection<ObjectFolder> ChildObjectFolders => childObjectFolders ??= new List<ObjectFolder>();
    public virtual ICollection<StoredObject> StoredObjects => storedObjects ??= new List<StoredObject>();
}
