using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

public enum UserRole
{
    Viewer = 0,
    Operator = 1,
    Admin = 2
}

[Index(nameof(Username), IsUnique = true)]
public class User
{
    [Key]
    public Guid Id { get; set; }

    [MaxLength(64)]
    public required string Username { get; set; }

    [MaxLength(128)]
    public string? DisplayName { get; set; }

    [MaxLength(512)]
    public required string PasswordHash { get; set; }

    public UserRole Role { get; set; } = UserRole.Viewer;

    public bool IsEnabled { get; set; } = true;

    public bool IsSystemManaged { get; set; }

    [MaxLength(64)]
    public required string SecurityStamp { get; set; }

    public int FailedLoginAttempts { get; set; }

    public DateTime? LockoutEndUtc { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? LastLoginUtc { get; set; }
}
