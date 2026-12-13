using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Service.Configuration;

public sealed class VersionRetentionOptions
{
    public const string SectionName = "Storage:VersionRetention";
    public bool Enabled { get; set; } = true;
    [Range(1, 36500)]
    public int RecentDays { get; set; } = 30;
    [Range(1, 10000)]
    public int MaxRecentVersions { get; set; } = 100;
    [Range(1, 10000)]
    public int MaxOlderVersions { get; set; } = 10;
}
