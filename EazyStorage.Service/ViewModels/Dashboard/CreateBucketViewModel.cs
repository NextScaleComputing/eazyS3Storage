using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Service.ViewModels.Dashboard;

public class CreateBucketViewModel
{
    [Required, StringLength(63)]
    public string Name { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Description { get; set; }

    [Range(0, double.MaxValue)]
    public decimal? QuotaGB { get; set; } = 1000m;
}
