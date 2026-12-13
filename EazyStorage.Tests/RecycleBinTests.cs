using System.Text;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Services;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests : IAsyncLifetime
{
    private readonly MemoryObjectStorage objects = new();
    private readonly StorageMutationLock mutationLock = new();
    private readonly StorageDbContext db;
    private readonly StorageService storage;
    private readonly Guid bucketId = Guid.NewGuid();
    private static readonly CancellationToken Token = CancellationToken.None;
    private static readonly DateTime Cutoff = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public RecycleBinTests()
    {
        var connection = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable("EAZYSTORAGE_TEST_MARIADB")
            ?? "Server=127.0.0.1;Port=13307;User ID=root;Password=recycle-tests-only")
        {
            Database = "recycle_test_" + Guid.NewGuid().ToString("N")
        };
        db = new StorageDbContext(new DbContextOptionsBuilder<StorageDbContext>()
            .UseMySql(connection.ConnectionString, new MariaDbServerVersion(new Version(11, 4, 0)),
                options => options.EnableRetryOnFailure()).Options);
        storage = new StorageService(db, objects, mutationLock);
    }

    public async Task InitializeAsync()
    {
        await db.Database.EnsureCreatedAsync();
        db.Buckets.Add(new Bucket { Id = bucketId, Name = "test-bucket" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
        mutationLock.Dispose();
    }

    [Fact]
    public async Task DeleteHidesAllVersionsAndDoesNotExtendRetention()
    {
        var file = await UploadAsync("file.txt", "first");
        await UploadAsync("file.txt", "second");
        var before = DateTime.UtcNow;
        Assert.True(await storage.DeleteAsync("test-bucket", "file.txt", Token));
        db.ChangeTracker.Clear();
        var deleted = await db.Objects.IgnoreQueryFilters().SingleAsync();
        Assert.InRange(deleted.DeletedUtc!.Value, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
        Assert.False(await storage.DeleteAsync("test-bucket", "file.txt", Token));
        Assert.Equal(deleted.DeletedUtc, await db.Objects.IgnoreQueryFilters().Select(x => x.DeletedUtc).SingleAsync());
        Assert.Null(await storage.GetAsync("test-bucket", "file.txt", Token));
        Assert.Empty(await storage.GetVersionsAsync("test-bucket", "file.txt", Token));
        Assert.Empty(await db.ObjectVersionStorageLocations.ToListAsync());
        Assert.Equal(2, await db.ObjectVersions.IgnoreQueryFilters().CountAsync(x => x.StoredObjectId == file.Id));
        Assert.Equal(2, objects.Files.Count);
    }

    [Fact]
    public async Task RestorePreservesVersionsAndRecreatesDeletedFolders()
    {
        var file = await UploadAsync("folder/file.txt", "first");
        await UploadAsync("folder/file.txt", "second");
        await RecycleAsync(file.Id);
        await db.ObjectFolders.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        Assert.True(await storage.RestoreAsync(bucketId, file.Id, Token));
        db.ChangeTracker.Clear();
        var restored = await storage.GetAsync("test-bucket", "folder/file.txt", Token);
        Assert.NotNull(restored);
        Assert.Null(restored.DeletedUtc);
        Assert.NotNull(restored.ParentObjectFolderId);
        Assert.Equal(2, (await storage.GetVersionsAsync("test-bucket", "folder/file.txt", Token)).Count);
        Assert.Equal("folder", (await db.ObjectFolders.SingleAsync()).Path);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task PurgeHonorsRetentionBoundary(int secondsFromCutoff, bool shouldPurge)
    {
        var file = await UploadAsync("file.txt", "content");
        await RecycleAsync(file.Id, Cutoff.AddSeconds(secondsFromCutoff));
        Assert.Equal(shouldPurge, await storage.PurgeAsync(file.Id, Cutoff, Token));
        Assert.Equal(shouldPurge ? 0 : 1, await db.Objects.IgnoreQueryFilters().CountAsync());
        Assert.Equal(shouldPurge ? 0 : 1, await db.ObjectVersions.IgnoreQueryFilters().CountAsync());
        Assert.Equal(shouldPurge ? 0 : 1, await db.ObjectVersionStorageLocations.IgnoreQueryFilters().CountAsync());
        Assert.Equal(shouldPurge ? 0 : 1, objects.Files.Count);
        Assert.Equal(shouldPurge ? 0 : 1, objects.Metadata.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PurgePreservesBlobsReferencedByActiveOrRecycledFiles(bool recycleOtherFile)
    {
        var first = await UploadAsync("first.txt", "shared");
        var second = await UploadAsync("second.txt", "shared");
        await RecycleAsync(first.Id);
        if (recycleOtherFile) await RecycleAsync(second.Id, Cutoff.AddDays(1));
        Assert.True(await storage.PurgeAsync(first.Id, Cutoff, Token));
        Assert.Single(objects.Files);
        var metadata = Assert.Single(objects.Metadata).Value;
        var version = Assert.Single(metadata.ObjectVersions);
        Assert.Equal(second.CurrentVersionId, version.ObjectVersionId);
        Assert.Single(await db.ObjectVersions.IgnoreQueryFilters().ToListAsync());
        if (recycleOtherFile) Assert.True(await storage.RestoreAsync(bucketId, second.Id, Token));
    }

    [Fact]
    public async Task PurgeRechecksStateAfterRestore()
    {
        var file = await UploadAsync("file.txt", "content");
        await RecycleAsync(file.Id);
        Assert.True(await storage.RestoreAsync(bucketId, file.Id, Token));
        Assert.False(await storage.PurgeAsync(file.Id, Cutoff, Token));
        Assert.Single(objects.Files);
        Assert.NotNull(await storage.GetAsync("test-bucket", "file.txt", Token));
    }

    [Fact]
    public async Task RestoreCannotCrossBucketBoundaries()
    {
        var file = await UploadAsync("file.txt", "content");
        await RecycleAsync(file.Id);
        Assert.False(await storage.RestoreAsync(Guid.NewGuid(), file.Id, Token));
        Assert.Empty(await db.Objects.ToListAsync());
    }

    [Fact]
    public async Task UploadToRecycledKeyRestoresOldVersions()
    {
        var original = await UploadAsync("file.txt", "old");
        await RecycleAsync(original.Id);
        var uploaded = await UploadAsync("file.txt", "new");
        Assert.Equal(original.Id, uploaded.Id);
        Assert.Null(uploaded.DeletedUtc);
        Assert.Equal(2, (await storage.GetVersionsAsync("test-bucket", "file.txt", Token)).Count);
    }

    [Fact]
    public async Task InterruptedPurgeRemainsRetryableAndCannotRestoreMissingVersions()
    {
        var file = await UploadAsync("file.txt", "first");
        await UploadAsync("file.txt", "second");
        await RecycleAsync(file.Id);
        objects.BlobDeletesBeforeFailure = 1;
        await Assert.ThrowsAnyAsync<IOException>(() => storage.PurgeAsync(file.Id, Cutoff, Token));
        Assert.Single(await db.Objects.IgnoreQueryFilters().ToListAsync());
        Assert.Single(objects.Files);
        Assert.False(await storage.RestoreAsync(bucketId, file.Id, Token));
        await Assert.ThrowsAsync<IOException>(() => UploadAsync("file.txt", "new content"));
        objects.BlobDeletesBeforeFailure = null;
        Assert.True(await storage.PurgeAsync(file.Id, Cutoff, Token));
        Assert.Empty(objects.Files);
        Assert.Empty(objects.Metadata);
    }

    [Fact]
    public async Task RestoreRepairsMetadataAfterInterruptedSharedBlobPurge()
    {
        var file = await UploadAsync("file.txt", "shared");
        await UploadAsync("other.txt", "shared");
        await UploadAsync("file.txt", "unique");
        await RecycleAsync(file.Id);
        var uniquePath = objects.Files.Single(x => Encoding.UTF8.GetString(x.Value) == "unique").Key;
        objects.FailDeletePath = uniquePath;
        await Assert.ThrowsAnyAsync<IOException>(() => storage.PurgeAsync(file.Id, Cutoff, Token));
        objects.FailDeletePath = null;
        Assert.True(await storage.RestoreAsync(bucketId, file.Id, Token));
        Assert.Equal(2, objects.Files.Count);
        Assert.Equal(3, objects.Metadata.Values.Sum(x => x.ObjectVersions.Count));
    }

    [Fact]
    public async Task BucketDeletionCannotBypassRecycleRetention()
    {
        var file = await UploadAsync("file.txt", "content");
        await RecycleAsync(file.Id);
        using var services = new ServiceCollection().AddSingleton(db).BuildServiceProvider();
        var controller = new EazyStorage.Service.Areas.AdminAPI.Controllers.BucketsController(mutationLock)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        Assert.IsType<ConflictObjectResult>(await controller.Delete(bucketId, Token));
        Assert.Single(await db.Buckets.ToListAsync());
        Assert.Single(await db.Objects.IgnoreQueryFilters().ToListAsync());
        Assert.Single(objects.Files);
    }

    [Fact]
    public async Task RecycleListIncludesDeletedVersionsAndSearchesPaths()
    {
        var file = await UploadAsync("folder/file.txt", "first");
        await UploadAsync("folder/file.txt", "second");
        await RecycleAsync(file.Id);
        await UploadAsync("active.txt", "visible");
        using var services = new ServiceCollection().AddSingleton(db).BuildServiceProvider();
        var controller = new EazyStorage.Service.Areas.Bucket.Controllers.RecycleController(
            Options.Create(new RecycleBinOptions()),
            NullLogger<EazyStorage.Service.Areas.Bucket.Controllers.RecycleController>.Instance)
        {
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider()),
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        var result = Assert.IsType<ViewResult>(await controller.Index(bucketId, Token, "folder/", 999));
        var model = Assert.IsType<BucketRecycleViewModel>(result.Model);
        Assert.Equal(1, model.Page);
        Assert.Equal(1, model.TotalItems);
        Assert.Equal(30, model.RetentionDays);
        var item = Assert.Single(model.Objects);
        Assert.Equal(2, item.VersionCount);
        Assert.Equal(11, item.TotalSize);
        Assert.Equal(file.Id, item.Id);
    }

    private async Task<StoredObject> UploadAsync(string key, string content)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        var file = await storage.PutAsync("test-bucket", key, "text/plain", stream, Token);
        db.ChangeTracker.Clear();
        return file;
    }

    private async Task RecycleAsync(Guid objectId, DateTime? deletedUtc = null)
    {
        await db.Objects.IgnoreQueryFilters().Where(x => x.Id == objectId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.DeletedUtc, deletedUtc ?? Cutoff.AddDays(-1)));
        db.ChangeTracker.Clear();
    }

    private sealed class TestTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}
