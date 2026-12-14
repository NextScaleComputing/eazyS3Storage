using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.AdminAPI.Controllers;
using EazyStorage.Service.Core.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    private ServiceProvider RecycleApiServices() => new ServiceCollection()
        .AddSingleton(db).AddSingleton<IStorageService>(AdminStorage()).BuildServiceProvider();

    [Fact]
    public async Task AdminPurgeRemovesFreshlyRecycledVersionsBeforeBucketDeletion()
    {
        var file = await UploadAsync("integration-test.txt", "first");
        await UploadAsync("integration-test.txt", "second");
        Assert.True(await storage.DeleteAsync("test-bucket", "integration-test.txt", Token));
        using var services = RecycleApiServices();
        var controller = new BucketsController(mutationLock) { ControllerContext = CreateControllerContext(services) };
        Assert.IsType<ConflictObjectResult>(await controller.Delete(bucketId, Token));
        Assert.IsType<NoContentResult>(await controller.PurgeRecycledObject(bucketId, "integration-test.txt", Token));
        Assert.IsType<NoContentResult>(await controller.PurgeRecycledObject(bucketId, "integration-test.txt", Token));
        Assert.False(await db.Objects.IgnoreQueryFilters().AnyAsync(x => x.Id == file.Id));
        Assert.Empty(await db.ObjectVersions.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await db.ObjectVersionStorageLocations.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(objects.Files);
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "ObjectPurged").ToListAsync());

        // Each HTTP request gets a fresh scoped context in production. Bulk purge bypasses
        // tracking, so do not carry its stale object graph into the bucket-delete request.
        db.ChangeTracker.Clear();
        Assert.IsType<NoContentResult>(await controller.Delete(bucketId, Token));
        Assert.False(await db.Buckets.AnyAsync(x => x.Id == bucketId));
    }

    [Fact]
    public async Task AdminPurgeRejectsActiveProtectedAndUnspecifiedObjects()
    {
        var file = await UploadAsync("file.txt", "important");
        using var services = RecycleApiServices();
        var controller = new BucketsController(mutationLock) { ControllerContext = CreateControllerContext(services) };
        Assert.IsType<BadRequestObjectResult>(await controller.PurgeRecycledObject(bucketId, " ", Token));
        Assert.IsType<NotFoundResult>(await controller.PurgeRecycledObject(Guid.NewGuid(), "file.txt", Token));
        Assert.IsType<ConflictObjectResult>(await controller.PurgeRecycledObject(bucketId, "file.txt", Token));
        Assert.True(await storage.DeleteAsync("test-bucket", "file.txt", Token));
        await db.Objects.IgnoreQueryFilters().Where(x => x.Id == file.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.IsProtected, true));
        Assert.IsType<ConflictObjectResult>(await controller.PurgeRecycledObject(bucketId, "file.txt", Token));
        Assert.Single(objects.Files);
        Assert.True(await db.Objects.IgnoreQueryFilters().AnyAsync(x => x.Id == file.Id));
    }

    [Fact]
    public async Task AdminPurgeIsScopedAndPreservesSharedBlobs()
    {
        var target = await UploadAsync("target.txt", "shared");
        var remaining = await UploadAsync("remaining.txt", "shared");
        var otherBucketId = Guid.NewGuid();
        db.Buckets.Add(new Bucket { Id = otherBucketId, Name = "other-bucket" });
        await db.SaveChangesAsync();
        Assert.True(await storage.DeleteAsync("test-bucket", "target.txt", Token));
        using var services = RecycleApiServices();
        var controller = new BucketsController(mutationLock) { ControllerContext = CreateControllerContext(services) };
        Assert.IsType<NoContentResult>(await controller.PurgeRecycledObject(otherBucketId, "target.txt", Token));
        Assert.True(await db.Objects.IgnoreQueryFilters().AnyAsync(x => x.Id == target.Id));
        Assert.IsType<NoContentResult>(await controller.PurgeRecycledObject(bucketId, "target.txt", Token));
        Assert.False(await db.Objects.IgnoreQueryFilters().AnyAsync(x => x.Id == target.Id));
        Assert.True(await db.Objects.AnyAsync(x => x.Id == remaining.Id));
        Assert.Single(objects.Files);
        Assert.IsType<ConflictObjectResult>(await controller.Delete(bucketId, Token));
    }
}
