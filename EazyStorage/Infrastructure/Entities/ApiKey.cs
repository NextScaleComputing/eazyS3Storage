using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

public enum ApiKeyPermission
{
    ReadOnly = 0,
    ReadWrite = 1,
    FullAccess = 2
}

[Index(nameof(AccessKey), IsUnique = true)]
[Index(nameof(IsSystemManaged))]
public class ApiKey
{
    private ICollection<ApiKeyBucketPermission>? bucketPermissions;

    [Key]
    public Guid Id { get; set; }

    [MaxLength(128)]
    public required string Name { get; set; }

    [MaxLength(500)]
    public string? Description { get; set; }

    [MaxLength(128)]
    public required string AccessKey { get; set; }

    [MaxLength(128)]
    public required string SecretHash { get; set; }

    [MaxLength(2048)]
    public required string SecretCiphertext { get; set; }

    [MaxLength(128)]
    public string? PreviousSecretHash { get; set; }

    [MaxLength(2048)]
    public string? PreviousSecretCiphertext { get; set; }

    public DateTime? PreviousSecretExpiresUtc { get; set; }

    public bool AllBuckets { get; set; }

    public ApiKeyPermission GlobalPermission { get; set; } = ApiKeyPermission.ReadOnly;

    public bool IsSystemManaged { get; set; }

    public bool IsSuspended { get; set; }

    public DateTime? ExpiresUtc { get; set; }

    public DateTime? RevokedUtc { get; set; }

    [MaxLength(256)]
    public string? RevokedReason { get; set; }

    [MaxLength(64)]
    public string? CreatedBy { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? LastUsedUtc { get; set; }

    public DateTime? LastRotatedUtc { get; set; }

    public virtual ICollection<ApiKeyBucketPermission> BucketPermissions =>
        bucketPermissions ??= new List<ApiKeyBucketPermission>();
}
