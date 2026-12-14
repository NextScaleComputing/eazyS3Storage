using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Service.Configuration;

public sealed class DiskSpaceOptions
{
    public const string SectionName = "Storage:DiskSpace";
    [Range(1L, long.MaxValue)]
    public long MinimumFreeBytes { get; set; } = 1073741824;
    [Range(1, 99)]
    public int WarningFreePercent { get; set; } = 10;
    [Range(5, 3600)]
    public int CheckIntervalSeconds { get; set; } = 60;
}
