namespace EazyStorage.Service.Core.Models;

public static class BucketQuota
{
    public const decimal BytesPerGB = 1000000000m;
    public static long? Resolve(decimal? quotaGB, long? quotaBytes = null)
    {
        if (quotaGB.HasValue && quotaBytes.HasValue) throw new ArgumentException("Specify either QuotaGB or QuotaBytes, not both.");
        if (quotaBytes < 0 || quotaGB < 0) throw new ArgumentException("Quota cannot be negative.");
        if (!quotaGB.HasValue) return quotaBytes;
        if (quotaGB.Value > long.MaxValue / BytesPerGB) throw new ArgumentException("Quota exceeds the supported size.");
        return checked((long)decimal.Floor(quotaGB.Value * BytesPerGB));
    }
}
