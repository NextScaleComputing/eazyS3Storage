using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.Bucket.Controllers;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    [Fact]
    public async Task ExplorerDerivesNestedFoldersFromObjectKeys()
    {
        await UploadAsync("photos/2026/image.jpg", "image");
        await UploadAsync("root.txt", "root");

        var root = await ExplorerAsync();
        var photos = Assert.Single(root.Folders);
        Assert.Equal("photos", photos.Name);
        Assert.Equal("root.txt", Assert.Single(root.Objects).Key);

        var year = Assert.Single((await ExplorerAsync(photos.Id)).Folders);
        Assert.Equal("2026", year.Name);
        var nested = await ExplorerAsync(year.Id);
        Assert.Empty(nested.Folders);
        Assert.Equal("photos/2026/image.jpg", Assert.Single(nested.Objects).Key);
        Assert.Equal(new[] { "photos", "2026" }, nested.Breadcrumbs.Select(x => x.Name));
    }

    [Fact]
    public async Task ExplorerHidesStaleFoldersButPreservesRecycledOnlyFolders()
    {
        var file = await UploadAsync("recycled/nested/file.txt", "content");
        await RecycleAsync(file.Id);
        db.ObjectFolders.Add(new ObjectFolder { BucketId = bucketId, Name = "stale", Path = "stale" });
        await db.SaveChangesAsync();
        await UploadAsync("visible/file.txt", "active");

        var root = await ExplorerAsync();

        Assert.Equal(new[] { "recycled", "visible" }, root.Folders.Select(x => x.Name));
        Assert.Equal(1, root.RecycledObjectCount);
        var recycled = root.Folders.Single(x => x.Name == "recycled");
        Assert.False(recycled.IsEmpty);
        var folder = await ExplorerAsync(recycled.Id);
        Assert.Empty(folder.Objects);
        Assert.Equal(1, folder.RecycledObjectCount);
        var nested = await ExplorerAsync(Assert.Single(folder.Folders).Id);
        Assert.Empty(nested.Objects);
        Assert.Empty(nested.Folders);
        Assert.Equal(1, nested.RecycledObjectCount);
        Assert.Equal(4, await db.ObjectFolders.CountAsync());
    }

    [Fact]
    public async Task ExplorerRequiresAnExactFolderPrefixInTheSameBucket()
    {
        await UploadAsync("documents/file.txt", "content");
        var otherBucket = new Bucket { Id = Guid.NewGuid(), Name = "other-bucket" };
        db.Buckets.Add(otherBucket);
        db.Objects.Add(new StoredObject { Id = Guid.NewGuid(), BucketId = otherBucket.Id, Key = "foreign/file.txt" });
        db.ObjectFolders.AddRange(
            new ObjectFolder { BucketId = bucketId, Name = "doc", Path = "doc" },
            new ObjectFolder { BucketId = bucketId, Name = "foreign", Path = "foreign" });
        await db.SaveChangesAsync();

        Assert.Equal("documents", Assert.Single((await ExplorerAsync()).Folders).Name);
    }

    [Fact]
    public async Task ExplorerRecycleCountAndListUseTheSameBucketAndExactDescendantPrefix()
    {
        var direct = await UploadAsync("doc/file.txt", "first");
        var nested = await UploadAsync("doc/nested/file.txt", "nested");
        var sibling = await UploadAsync("documents/file.txt", "sibling");
        var rootFile = await UploadAsync("root.txt", "root");
        await UploadAsync("doc/active.txt", "active");
        await RecycleAsync(direct.Id);
        await RecycleAsync(nested.Id);
        await RecycleAsync(sibling.Id);
        await RecycleAsync(rootFile.Id);
        var otherBucket = new Bucket { Id = Guid.NewGuid(), Name = "other-bucket" };
        db.Buckets.Add(otherBucket);
        db.Objects.Add(new StoredObject
        {
            Id = Guid.NewGuid(), BucketId = otherBucket.Id, Key = "doc/foreign.txt", DeletedUtc = Cutoff
        });
        await db.SaveChangesAsync();

        var root = await ExplorerAsync();
        Assert.Equal(4, root.RecycledObjectCount);
        var folderId = root.Folders.Single(x => x.Name == "doc").Id;
        var folder = await ExplorerAsync(folderId);
        Assert.Equal(2, folder.RecycledObjectCount);
        Assert.Equal("doc/active.txt", Assert.Single(folder.Objects).Key);
        using var services = CreateOperationServices();
        var controller = CreateRecycleController(services);
        var result = Assert.IsType<ViewResult>(await controller.Index(bucketId, Token, folderId: folderId));
        var model = Assert.IsType<BucketRecycleViewModel>(result.Model);
        Assert.Equal(folder.RecycledObjectCount, model.TotalItems);
        Assert.Equal(folderId, model.FolderId);
        Assert.Equal("doc", model.FolderPath);
        Assert.Equal(new[] { direct.Id, nested.Id }.Order(), model.Objects.Select(x => x.Id).Order());

        var searched = Assert.IsType<ViewResult>(await controller.Index(bucketId, Token, search: "nested", page: 999, folderId: folderId));
        var searchedModel = Assert.IsType<BucketRecycleViewModel>(searched.Model);
        Assert.Equal(nested.Id, Assert.Single(searchedModel.Objects).Id);
        Assert.Equal(1, searchedModel.Page);
        Assert.IsType<NotFoundResult>(await controller.Index(otherBucket.Id, Token, folderId: folderId));
        Assert.IsType<NotFoundResult>(await controller.Index(bucketId, Token, folderId: Guid.NewGuid()));
    }

    [Fact]
    public async Task ExplorerCannotDeleteAFolderThatHoldsOnlyRecycledObjects()
    {
        var file = await UploadAsync("recycled/file.txt", "content");
        await RecycleAsync(file.Id);
        var folder = Assert.Single((await ExplorerAsync()).Folders);
        using var services = CreateOperationServices();
        var controller = new ExplorerController
        {
            ControllerContext = CreateControllerContext(services),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
        };
        Assert.IsType<RedirectToActionResult>(await controller.DeleteFolder(bucketId, folder.Id, Token));
        Assert.NotNull(controller.TempData["FolderDeleteError"]);
        Assert.True(await db.ObjectFolders.AnyAsync(x => x.Id == folder.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplorerRecycleReturnsToTheSameRootOrFolder(bool nested)
    {
        var file = await UploadAsync(nested ? "folder/file.txt" : "file.txt", "content");
        var folderId = file.ParentObjectFolderId;
        var returnUrl = $"/Buckets/{bucketId}/Explorer" + (nested ? $"/{folderId}" : "");
        using var services = CreateOperationServices();
        var controller = CreateExplorerObjectController(services);
        var result = Assert.IsType<LocalRedirectResult>(await controller.Delete(bucketId, file.Id, Token, returnUrl));
        Assert.Equal(returnUrl, result.Url);
        var explorer = await ExplorerAsync(folderId);
        Assert.Empty(explorer.Objects);
        Assert.Equal(1, explorer.RecycledObjectCount);
        if (nested) Assert.Single((await ExplorerAsync()).Folders);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com/Explorer")]
    [InlineData("//example.com/Explorer")]
    [InlineData("/\\example.com/Explorer")]
    public async Task ExplorerRecyclePreservesDefaultRedirectForMissingOrUnsafeReturnUrls(string? returnUrl)
    {
        var file = await UploadAsync("file.txt", "content");
        using var services = CreateOperationServices();
        var result = Assert.IsType<RedirectToActionResult>(await CreateExplorerObjectController(services)
            .Delete(bucketId, file.Id, Token, returnUrl));
        Assert.Equal("Recycle", result.ControllerName);
        Assert.Equal("Index", result.ActionName);
        Assert.Equal(bucketId, result.RouteValues!["id"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplorerRecycleProtectedObjectPreservesContext(bool fromExplorer)
    {
        var file = await UploadAsync("file.txt", "content");
        await AdminStorage().SetProtectionAsync(bucketId, file.Id, true, "Retain", Token);
        using var services = CreateOperationServices();
        var controller = CreateExplorerObjectController(services);
        var returnUrl = $"/Buckets/{bucketId}/Explorer";
        var result = await controller.Delete(bucketId, file.Id, Token, fromExplorer ? returnUrl : null);
        if (fromExplorer)
            Assert.Equal(returnUrl, Assert.IsType<LocalRedirectResult>(result).Url);
        else
            Assert.Equal("ObjectDetails", Assert.IsType<RedirectToActionResult>(result).ActionName);
        Assert.NotNull(controller.TempData["ObjectError"]);
        Assert.Single(await db.Objects.ToListAsync());
    }

    private ObjectController CreateExplorerObjectController(IServiceProvider services)
    {
        var controller = new ObjectController(objects)
        {
            ControllerContext = CreateControllerContext(services),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
        };
        controller.Url = new UrlHelper(controller.ControllerContext);
        return controller;
    }

    private async Task<BucketExplorerViewModel> ExplorerAsync(Guid? folderId = null)
    {
        using var services = new ServiceCollection().AddSingleton(db).BuildServiceProvider();
        var controller = new ExplorerController
        {
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider()),
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        var result = Assert.IsType<ViewResult>(await controller.Index(bucketId, folderId, Token));
        return Assert.IsType<BucketExplorerViewModel>(result.Model);
    }
}
