using System.Globalization;

namespace EazyStorage.Service;

public static class ByteSizeFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Format(long bytes)
    {
        if (bytes == 0)
            return "0 B";

        var negative = bytes < 0;
        double value = negative ? -(double)bytes : bytes;
        var unitIndex = 0;

        while (value >= 1000d && unitIndex < Units.Length - 1)
        {
            value /= 1000d;
            unitIndex++;
        }

        if (unitIndex > 0 && Math.Round(value, 2, MidpointRounding.AwayFromZero) >= 1000d && unitIndex < Units.Length - 1)
        {
            value /= 1000d;
            unitIndex++;
        }

        var prefix = negative ? "-" : string.Empty;
        return unitIndex == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{prefix}{value:0} {Units[unitIndex]}")
            : string.Create(CultureInfo.InvariantCulture, $"{prefix}{value:0.##} {Units[unitIndex]}");
    }
}
