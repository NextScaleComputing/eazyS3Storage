using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.Bucket.Controllers;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Core.Services;
using EazyStorage.Service.Storage;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    [Fact]
    public async Task BulkRestoreDeduplicatesSelectionAndCannotCrossBuckets()
    {
        var first = await UploadAsync("first.txt", "first");
        var second = await UploadAsync("second.txt", "second");
        await RecycleAsync(first.Id);
        await RecycleAsync(second.Id);
        var otherId = Guid.NewGuid();
        db.Buckets.Add(new Bucket { Id = otherId, Name = "other-bucket" });
        await db.SaveChangesAsync();
        using var content = new MemoryStream([1, 2, 3]);
        var other = await storage.PutAsync("other-bucket", "other.txt", "text/plain", content, Token);
        await RecycleAsync(other.Id);
        using var services = CreateOperationServices();
        var controller = CreateRecycleController(services);
        Assert.IsType<RedirectToActionResult>(await controller.RestoreSelected(bucketId,
            [first.Id, first.Id, second.Id, other.Id], Token));
        Assert.Equal(2, await db.Objects.CountAsync(x => x.BucketId == bucketId));
        Assert.True(await db.Objects.IgnoreQueryFilters().AnyAsync(x => x.Id == other.Id && x.DeletedUtc != null));
        Assert.Equal(2, await db.AuditLogs.CountAsync(x => x.Action == "ObjectRestored"));
        Assert.IsType<BadRequestObjectResult>(await controller.RestoreSelected(bucketId, [], Token));
    }

    [Fact]
    public async Task RecycleDateFiltersIncludeWholeUtcDaysAndTotalsIgnorePagination()
    {
        var first = await UploadAsync("first.txt", "123");
        var second = await UploadAsync("second.txt", "12345");
        await RecycleAsync(first.Id, Cutoff.AddHours(23));
        await RecycleAsync(second.Id, Cutoff.AddDays(1));
        using var services = CreateOperationServices();
        var controller = CreateRecycleController(services);
        var view = Assert.IsType<ViewResult>(await controller.Index(bucketId, Token,
            deletedFromUtc: Cutoff, deletedToUtc: Cutoff));
        var model = Assert.IsType<BucketRecycleViewModel>(view.Model);
        Assert.Equal(8, model.TotalRetainedBytes);
        Assert.Equal(3, model.FilteredRetainedBytes);
        Assert.Equal(first.Id, Assert.Single(model.Objects).Id);
        Assert.IsType<BadRequestObjectResult>(await controller.Index(bucketId, Token,
            deletedFromUtc: Cutoff.AddDays(1), deletedToUtc: Cutoff));
    }

    [Fact]
    public async Task CleanupPersistsRepeatedFailuresAndClearsThemAfterSuccessfulRetry()
    {
        var file = await UploadAsync("file.txt", "content");
        await RecycleAsync(file.Id, DateTime.UtcNow.AddDays(-31));
        objects.FailDeletePath = Assert.Single(objects.Files).Key;
        using var services = CreateOperationServices();
        var runner = CreateRunner(services, enabled: false);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var run = await runner.RunAsync(Token);
            Assert.Equal("CompletedWithFailures", run.Status);
            Assert.Equal(1, run.FailureCount);
            var failure = await db.CleanupFailures.AsNoTracking().SingleAsync();
            Assert.Equal(attempt, failure.ConsecutiveFailures);
            Assert.Equal(file.Id, failure.ObjectId);
        }
        objects.FailDeletePath = null;
        var success = await runner.RunAsync(Token);
        Assert.Equal("Completed", success.Status);
        Assert.Equal(1, success.PurgedObjects);
        Assert.Equal(7, success.ReclaimedBytes);
        Assert.Empty(await db.CleanupFailures.ToListAsync());
        Assert.Equal(4, await db.CleanupRuns.CountAsync());
        Assert.Equal(3, await db.AuditLogs.CountAsync(x => x.Action == "CleanupItemFailed"));
        Assert.Equal(4, await db.AuditLogs.CountAsync(x => x.Action == "CleanupRunFinished"));
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "ObjectPurged" && x.CorrelationId == success.Id.ToString()).ToListAsync());
    }

    [Fact]
    public async Task CleanupFinishesPendingVersionDeletionWhenNewRetentionIsDisabled()
    {
        var first = await UploadAsync("file.txt", "old");
        var oldId = first.CurrentVersionId!.Value;
        await UploadAsync("file.txt", "current");
        await SetVersionDateAsync(oldId, DateTime.UtcNow.AddDays(-1));
        objects.FailDeletePath = await db.ObjectVersionStorageLocations.Where(x => x.ObjectVersionId == oldId)
            .Select(x => x.PhysicalPath).SingleAsync();
        await Assert.ThrowsAsync<StorageCleanupException>(() => storage.PruneVersionsAsync(first.Id, DateTime.UtcNow.AddDays(-30), 1, 10, Token));
        objects.FailDeletePath = null;
        await RecycleAsync(first.Id, DateTime.UtcNow);
        using var services = CreateOperationServices();
        var run = await CreateRunner(services, enabled: false).RunAsync(Token);
        Assert.Equal(1, run.PrunedVersions);
        Assert.Equal(3, run.ReclaimedBytes);
        Assert.Single(await db.ObjectVersions.IgnoreQueryFilters().ToListAsync());
        Assert.Single(await db.Objects.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task DashboardDisplaysSummaryWithoutCleanupDetails()
    {
        using var services = CreateOperationServices();
        var controller = new EazyStorage.Service.Areas.DashBoard.Controllers.HomeController
        {
            ControllerContext = CreateControllerContext(services),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
        };

        var view = Assert.IsType<ViewResult>(await controller.Dashboard(Token));
        Assert.Equal("Index", view.ViewName);
        var model = Assert.IsType<DashboardViewModel>(view.Model);
        Assert.Equal(await db.Buckets.CountAsync(), model.BucketCount);
        Assert.Null(model.Cleanup);
    }

    [Fact]
    public async Task CleanupPageDisplaysPersistentFailureAlertAndPendingWork()
    {
        var file = await UploadAsync("file.txt", "content");
        await RecycleAsync(file.Id, DateTime.UtcNow.AddDays(-31));
        db.CleanupFailures.Add(new CleanupFailure
        {
            Operation = "Recycle", ObjectId = file.Id, BucketId = bucketId,
            ConsecutiveFailures = 3, LastError = "Test failure"
        });
        await db.SaveChangesAsync();
        using var services = CreateOperationServices();
        var controller = new EazyStorage.Service.Areas.DashBoard.Controllers.HomeController
        {
            ControllerContext = CreateControllerContext(services),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
        };
        var view = Assert.IsType<ViewResult>(await controller.Cleanup(Options.Create(new RecycleBinOptions()),
            Options.Create(new VersionRetentionOptions()), Token));
        Assert.Equal("CleanUp", view.ViewName);
        var model = Assert.IsType<DashboardViewModel>(view.Model);
        Assert.NotNull(model.Cleanup);
        Assert.Equal(1, model.Cleanup.ExpiredObjects);
        Assert.Equal(7, model.Cleanup.ExpiredLogicalBytes);
        Assert.Equal(1, model.Cleanup.RepeatedFailures);
        Assert.True(model.Cleanup.IsOverdue);
    }

    [Fact]
    public async Task WebBucketDeleteCannotBypassRecycledFiles()
    {
        var file = await UploadAsync("file.txt", "content");
        await RecycleAsync(file.Id);
        using var services = CreateOperationServices();
        var controller = new EazyStorage.Service.Areas.Buckets.Controllers.HomeController
        {
            ControllerContext = CreateControllerContext(services),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
        };
        Assert.IsType<RedirectToActionResult>(await controller.Delete(bucketId, Token));
        Assert.Single(await db.Buckets.ToListAsync());
        Assert.Single(await db.Objects.IgnoreQueryFilters().ToListAsync());
        Assert.NotNull(controller.TempData["BucketDeleteError"]);
    }

    [Fact]
    public async Task CleanupAccountsForPartialReclamationWithoutDoubleCountingOnRetry()
    {
        var file = await UploadAsync("file.txt", "old");
        await UploadAsync("file.txt", "current");
        await RecycleAsync(file.Id, DateTime.UtcNow.AddDays(-31));
        objects.BlobDeletesBeforeFailure = 1;
        using var services = CreateOperationServices();
        var runner = CreateRunner(services, enabled: false);
        var partial = await runner.RunAsync(Token);
        Assert.Equal("CompletedWithFailures", partial.Status);
        Assert.InRange(partial.ReclaimedBytes, 1, 9);
        Assert.Single(objects.Files);
        objects.BlobDeletesBeforeFailure = null;
        var success = await runner.RunAsync(Token);
        Assert.Equal(1, success.PurgedObjects);
        Assert.Equal(10, partial.ReclaimedBytes + success.ReclaimedBytes);
        Assert.Equal(10, await db.CleanupRuns.SumAsync(x => x.ReclaimedBytes));
        Assert.Empty(objects.Files);
    }

    private ServiceProvider CreateOperationServices() => new ServiceCollection()
        .AddSingleton<IUrlHelperFactory, UrlHelperFactory>()
        .AddDbContext<StorageDbContext>(options => options.UseMySql(db.Database.GetConnectionString(),
            new MariaDbServerVersion(new Version(11, 4, 0)), mysql => mysql.EnableRetryOnFailure()))
        .AddSingleton<IObjectStorage>(objects)
        .AddSingleton(mutationLock)
        .AddScoped<StorageOperationContext>()
        .AddScoped<IStorageService, StorageService>()
        .BuildServiceProvider();

    private static StorageCleanupRunner CreateRunner(ServiceProvider services, bool enabled) => new(
        services.GetRequiredService<IServiceScopeFactory>(), Options.Create(new RecycleBinOptions()),
        Options.Create(new VersionRetentionOptions { Enabled = enabled }), NullLogger<StorageCleanupRunner>.Instance);

    private static RecycleController CreateRecycleController(IServiceProvider services) => new(
        Options.Create(new RecycleBinOptions()), NullLogger<RecycleController>.Instance)
    {
        ControllerContext = CreateControllerContext(services),
        TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
    };

    private static ControllerContext CreateControllerContext(IServiceProvider services) => new(new ActionContext(
        new DefaultHttpContext { RequestServices = services }, new RouteData(), new ControllerActionDescriptor()));
}
