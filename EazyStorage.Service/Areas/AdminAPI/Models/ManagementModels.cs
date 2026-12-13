using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Service.Areas.AdminAPI.Models;

public sealed class CreateBucketRequest
{
    [Range(typeof(decimal), "0", "9223372036.854775807")]
    public decimal? QuotaGB { get; set; }
    [Required, StringLength(63, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;
}

public sealed class UpdateBucketRequest
{
    [Required, StringLength(63, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;
}

public sealed record BucketResponse(Guid Id, string Name, DateTime CreatedUtc, int ObjectCount, long? QuotaBytes = null, long UsedBytes = 0)
{
    public decimal? QuotaGB => QuotaBytes / 1000000000m;
}

public sealed class UpdateBucketQuotaRequest
{
    [Range(typeof(decimal), "0", "9223372036.854775807")]
    public decimal? QuotaGB { get; set; }
}
