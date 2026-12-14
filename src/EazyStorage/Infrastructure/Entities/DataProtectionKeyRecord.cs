using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(FriendlyName), IsUnique = true)]
public class DataProtectionKeyRecord
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(256)]
    public required string FriendlyName { get; set; }

    public required string Xml { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
