using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Entities;

[Index(nameof(BucketId), nameof(CreatedUtc))]
[Index(nameof(ExpiresUtc))]
public class MultipartUpload
{
    private ICollection<MultipartUploadPart>? parts;

    [Key]
    public Guid Id { get; set; }

    public Guid BucketId { get; set; }

    [MaxLength(1024)]
    public required string Key { get; set; }

    [MaxLength(255)]
    public required string ContentType { get; set; }

    [MaxLength(2048)]
    public string? ContentDisposition { get; set; }

    [MaxLength(2048)]
    public string? CacheControl { get; set; }

    public string? UserMetadataJson { get; set; }

    [MaxLength(128)]
    public string? SourceAccessKey { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime ExpiresUtc { get; set; }

    public virtual Bucket? Bucket { get; set; }

    public virtual ICollection<MultipartUploadPart> Parts => parts ??= new List<MultipartUploadPart>();
}

[Index(nameof(MultipartUploadId), nameof(PartNumber), IsUnique = true)]
public class MultipartUploadPart
{
    [Key]
    public Guid Id { get; set; }

    public Guid MultipartUploadId { get; set; }

    public int PartNumber { get; set; }

    public long Size { get; set; }

    [MaxLength(32)]
    public required string Md5Hash { get; set; }

    [MaxLength(64)]
    public string NodeId { get; set; } = ObjectVersionStorageLocation.DefaultNodeId;

    [MaxLength(1024)]
    public required string PhysicalPath { get; set; }

    public DateTime UploadedUtc { get; set; } = DateTime.UtcNow;

    public virtual MultipartUpload? MultipartUpload { get; set; }
}
