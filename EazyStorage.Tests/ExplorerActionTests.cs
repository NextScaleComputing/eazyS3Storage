using EazyStorage.Service.Areas.Bucket.Controllers;
using Xunit;

namespace EazyStorage.Tests;

public sealed class ExplorerActionTests
{
    [Fact]
    public void ExplorerDoesNotExposeManualFolderCreation()
    {
        Assert.Null(typeof(ExplorerController).GetMethod("CreateFolder"));
    }
}
