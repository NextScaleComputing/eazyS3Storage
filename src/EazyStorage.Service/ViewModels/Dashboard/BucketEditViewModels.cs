namespace EazyStorage.Service.ViewModels.Dashboard;

using System.ComponentModel.DataAnnotations;

public class RenameBucketViewModel
{
    [Required]
    [StringLength(63)]
    public string Name { get; set; } = string.Empty;
}

public class UpdateBucketDescriptionViewModel
{
    [StringLength(500)]
    public string? Description { get; set; }
}

public class BucketEditPageViewModel
{
    public long? QuotaBytes { get; init; }
    public long UsedBytes { get; init; }
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
}

public sealed class UpdateBucketQuotaViewModel
{
    [Range(typeof(decimal), "0", "9223372036.854775807")]
    public decimal? QuotaGB { get; set; }
    [Range(typeof(long), "0", "9223372036854775807")]
    public long? QuotaBytes { get; set; }
}
