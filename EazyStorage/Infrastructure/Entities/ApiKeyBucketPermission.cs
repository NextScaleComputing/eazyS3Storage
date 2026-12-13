using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(ApiKeyId), nameof(BucketId), IsUnique = true)]
public class ApiKeyBucketPermission
{
    [Key]
    public Guid Id { get; set; }

    public Guid ApiKeyId { get; set; }

    public Guid BucketId { get; set; }

    public ApiKeyPermission Permission { get; set; } = ApiKeyPermission.ReadOnly;

    public virtual ApiKey? ApiKey { get; set; }

    public virtual Bucket? Bucket { get; set; }
}
