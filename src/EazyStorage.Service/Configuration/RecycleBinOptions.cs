using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Service.Configuration;

public sealed class RecycleBinOptions
{
    public const string SectionName = "Storage:RecycleBin";

    [Range(1, 36500)]
    public int RetentionDays { get; set; } = 30;

    [Range(1, 1440)]
    public int CleanupIntervalMinutes { get; set; } = 60;

    [Range(1, 100)]
    public int FailureAlertThreshold { get; set; } = 3;
}
