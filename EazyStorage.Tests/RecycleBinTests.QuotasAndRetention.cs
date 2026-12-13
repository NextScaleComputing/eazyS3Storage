using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    [Fact]
    public async Task QuotaIncludesDuplicateVersionsAndRecycledFilesUntilPurge()
    {
        await SetQuotaAsync(10);
        var first = await UploadAsync("first.txt", "12345");
        await UploadAsync("first.txt", "12345");
        Assert.Single(objects.Files);
        await RecycleAsync(first.Id);
        await Assert.ThrowsAsync<StorageQuotaExceededException>(() => UploadAsync("new.txt", "x"));
        Assert.Single(objects.Files);
        Assert.Equal(2, await db.ObjectVersions.IgnoreQueryFilters().CountAsync());
        Assert.Equal(1, await db.Objects.IgnoreQueryFilters().CountAsync());
        await storage.PurgeAsync(first.Id, Cutoff, Token);
        await UploadAsync("new.txt", "1234567890");
        Assert.Equal(10, await db.ObjectVersions.IgnoreQueryFilters().SumAsync(x => x.Size));
    }

    [Fact]
    public async Task ZeroQuotaRejectsContentButAllowsZeroByteObjects()
    {
        await SetQuotaAsync(0);
        await Assert.ThrowsAsync<StorageQuotaExceededException>(() => UploadAsync("file.txt", "x"));
        Assert.Empty(objects.Files);
        Assert.Empty(await db.Objects.IgnoreQueryFilters().ToListAsync());
        await UploadAsync("empty.txt", "");
        Assert.Single(objects.Files);
        Assert.Single(await db.Objects.ToListAsync());
    }

    [Fact]
    public async Task UnlimitedQuotaDoesNotRestrictUploadsAndRestoreDoesNotAddUsage()
    {
        var file = await UploadAsync("file.txt", "123456");
        await RecycleAsync(file.Id);
        await SetQuotaAsync(1);
        Assert.True(await storage.RestoreAsync(bucketId, file.Id, Token));
        Assert.Equal(6, await db.ObjectVersions.IgnoreQueryFilters().SumAsync(x => x.Size));
        await SetQuotaAsync(null);
        await UploadAsync("second.txt", "more content");
        Assert.Equal(2, await db.Objects.CountAsync());
    }

    [Fact]
    public async Task RetentionKeeps100RecentPlus10OlderIncludingOldCurrentVersion()
    {
        var recentIds = new List<Guid>();
        var olderIds = new List<Guid>();
        Guid objectId = default;
        Guid currentId = default;
        for (var index = 0; index < 115; index++)
        {
            var file = await UploadAsync("file.txt", "shared");
            objectId = file.Id;
            currentId = file.CurrentVersionId!.Value;
            (index < 103 ? recentIds : olderIds).Add(currentId);
        }
        var cutoff = Cutoff;
        await db.ObjectVersions.Where(x => recentIds.Contains(x.Id))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.CreatedUtc, cutoff));
        await db.ObjectVersions.Where(x => olderIds.Contains(x.Id))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.CreatedUtc, cutoff.AddSeconds(-1)));
        await db.ObjectVersions.Where(x => x.Id == currentId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.CreatedUtc, cutoff.AddDays(-30)));
        db.ChangeTracker.Clear();
        var result = await storage.PruneVersionsAsync(objectId, cutoff, 100, 10, Token);
        Assert.Equal(5, result.VersionsRemoved);
        Assert.Equal(0, result.ReclaimedBytes);
        Assert.Equal(100, await db.ObjectVersions.CountAsync(x => recentIds.Contains(x.Id)));
        Assert.Equal(10, await db.ObjectVersions.CountAsync(x => olderIds.Contains(x.Id)));
        Assert.True(await db.ObjectVersions.AnyAsync(x => x.Id == currentId));
        Assert.Equal(currentId, (await db.Objects.AsNoTracking().SingleAsync()).CurrentVersionId);
        Assert.Single(objects.Files);
        Assert.Equal(110, Assert.Single(objects.Metadata).Value.ObjectVersions.Count);
    }

    [Fact]
    public async Task PruningReclaimsOnlyUnsharedHistoricalContent()
    {
        var first = await UploadAsync("file.txt", "shared");
        var oldestSharedId = first.CurrentVersionId!.Value;
        var unique = await UploadAsync("file.txt", "unique-history");
        var uniqueId = unique.CurrentVersionId!.Value;
        var retained = await UploadAsync("file.txt", "shared");
        var retainedId = retained.CurrentVersionId!.Value;
        await UploadAsync("other.txt", "shared");
        var current = await UploadAsync("file.txt", "current");
        var cutoff = DateTime.UtcNow.AddDays(-30);
        await SetVersionDateAsync(oldestSharedId, cutoff.AddDays(-3));
        await SetVersionDateAsync(uniqueId, cutoff.AddDays(-2));
        await SetVersionDateAsync(retainedId, cutoff.AddDays(-1));
        var result = await storage.PruneVersionsAsync(first.Id, cutoff, 100, 1, Token);
        Assert.Equal(2, result.VersionsRemoved);
        Assert.Equal("unique-history".Length, result.ReclaimedBytes);
        Assert.Equal(2, objects.Files.Count);
        Assert.Equal(2, await db.ObjectVersions.CountAsync(x => x.StoredObjectId == first.Id));
        Assert.Equal(current.CurrentVersionId, (await db.Objects.AsNoTracking().SingleAsync(x => x.Id == first.Id)).CurrentVersionId);
        Assert.DoesNotContain(objects.Metadata.Values.SelectMany(x => x.ObjectVersions), x => x.ObjectVersionId == uniqueId || x.ObjectVersionId == oldestSharedId);
    }

    [Fact]
    public async Task FailedPruningHidesPendingVersionAndRetriesAfterRecycling()
    {
        var first = await UploadAsync("file.txt", "old");
        var oldId = first.CurrentVersionId!.Value;
        await UploadAsync("file.txt", "current");
        await SetVersionDateAsync(oldId, DateTime.UtcNow.AddDays(-1));
        objects.FailDeletePath = await db.ObjectVersionStorageLocations.Where(x => x.ObjectVersionId == oldId)
            .Select(x => x.PhysicalPath).SingleAsync();
        await Assert.ThrowsAsync<StorageCleanupException>(() => storage.PruneVersionsAsync(first.Id, DateTime.UtcNow.AddDays(-30), 1, 10, Token));
        Assert.Null(await storage.GetVersionAsync("test-bucket", "file.txt", oldId, Token));
        Assert.True(await db.ObjectVersions.IgnoreQueryFilters().AnyAsync(x => x.Id == oldId && x.PurgePendingUtc != null));
        await RecycleAsync(first.Id, DateTime.UtcNow);
        objects.FailDeletePath = null;
        var result = await storage.PruneVersionsAsync(first.Id, DateTime.UtcNow.AddDays(-30), 100, 10, Token);
        Assert.Equal(1, result.VersionsRemoved);
        Assert.True(await storage.RestoreAsync(bucketId, first.Id, Token));
        Assert.Single(await storage.GetVersionsAsync("test-bucket", "file.txt", Token));
    }

    [Fact]
    public async Task RecycledFilesAreNotNewlyPruned()
    {
        var file = await UploadAsync("file.txt", "old");
        await UploadAsync("file.txt", "new");
        await RecycleAsync(file.Id);
        var result = await storage.PruneVersionsAsync(file.Id, DateTime.UtcNow.AddDays(-30), 1, 1, Token);
        Assert.Equal(0, result.VersionsRemoved);
        Assert.Equal(2, await db.ObjectVersions.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task LifecycleAuditsCaptureApiAndWebIdentitiesAndAreNotDuplicated()
    {
        var file = await UploadAsync("file.txt", "content");
        var audited = new StorageService(db, objects, mutationLock, new StorageOperationContext
        {
            Actor = "admin", CorrelationId = "test-correlation", ClientIpAddress = "127.0.0.1"
        });
        Assert.True(await audited.DeleteAsync("test-bucket", "file.txt", Token, "test-api-key"));
        Assert.False(await audited.DeleteAsync("test-bucket", "file.txt", Token, "test-api-key"));
        Assert.True(await audited.RestoreAsync(bucketId, file.Id, Token));
        db.ChangeTracker.Clear();
        var deleted = await db.AuditLogs.SingleAsync(x => x.Action == "ObjectDeleted");
        Assert.Equal("test-api-key", deleted.Actor);
        Assert.Equal(file.Id, deleted.ObjectId);
        Assert.Equal("127.0.0.1", deleted.ClientIpAddress);
        Assert.Equal("test-correlation", deleted.CorrelationId);
        Assert.Equal("admin", (await db.AuditLogs.SingleAsync(x => x.Action == "ObjectRestored")).Actor);
        await RecycleAsync(file.Id);
        var purged = await audited.PurgeWithResultAsync(file.Id, Cutoff, Token);
        Assert.Equal(7, purged.ReclaimedBytes);
        Assert.Equal("system:cleanup", (await db.AuditLogs.SingleAsync(x => x.Action == "ObjectPurged")).Actor);
    }

    private async Task SetQuotaAsync(long? quota)
    {
        await db.Buckets.Where(x => x.Id == bucketId).ExecuteUpdateAsync(update => update.SetProperty(x => x.QuotaBytes, quota));
        db.ChangeTracker.Clear();
    }

    private async Task SetVersionDateAsync(Guid versionId, DateTime createdUtc)
    {
        await db.ObjectVersions.IgnoreQueryFilters().Where(x => x.Id == versionId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.CreatedUtc, createdUtc));
        db.ChangeTracker.Clear();
    }
}
