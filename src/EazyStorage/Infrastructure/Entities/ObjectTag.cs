using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(StoredObjectId), nameof(Key), nameof(Value), IsUnique = true)]
public class ObjectTag
{
    [Key]
    public Guid Id { get; set; }

    public Guid StoredObjectId { get; set; }

    [MaxLength(128)]
    public required string Key { get; set; }

    [MaxLength(1024)]
    public required string Value { get; set; }

    public virtual StoredObject? StoredObject { get; set; }
}
