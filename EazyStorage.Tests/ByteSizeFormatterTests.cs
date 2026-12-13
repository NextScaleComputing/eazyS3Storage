using EazyStorage.Service;
using Xunit;

namespace EazyStorage.Tests;

public class ByteSizeFormatterTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(999, "999 B")]
    [InlineData(1_000, "1 KB")]
    [InlineData(1_500, "1.5 KB")]
    [InlineData(1_536, "1.54 KB")]
    [InlineData(999_999, "1 MB")]
    [InlineData(795_048_329, "795.05 MB")]
    [InlineData(1_000_000_000, "1 GB")]
    [InlineData(1_500_000_000, "1.5 GB")]
    [InlineData(2_500_000_000_000, "2.5 TB")]
    [InlineData(-1_500, "-1.5 KB")]
    public void FormatsBytesIntoHumanReadableUnits(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSizeFormatter.Format(bytes));
    }
}
