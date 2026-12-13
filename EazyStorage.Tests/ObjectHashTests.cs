using EazyStorage.Infrastructure.Helper;
using Xunit;

namespace EazyStorage.Tests;

public sealed class ObjectHashTests
{
    [Fact]
    public void ComputeNormalizedProducesSameLowercaseSha256HexRegardlessOfCase()
    {
        var upper = ObjectHash.ComputeNormalized("Docs/Report.PDF");
        var lower = ObjectHash.ComputeNormalized("docs/report.pdf");
        var mixed = ObjectHash.ComputeNormalized("dOcS/rEpOrT.pDf");

        Assert.Equal(64, upper.Length);
        Assert.Equal(lower, upper);
        Assert.Equal(lower, mixed);
        Assert.Equal(ObjectHash.Compute("docs/report.pdf"), lower);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ComputeNormalizedRejectsEmptyOrWhitespace(string value)
    {
        Assert.Throws<ArgumentException>(() => ObjectHash.ComputeNormalized(value));
    }
}
