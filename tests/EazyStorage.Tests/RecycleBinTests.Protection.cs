using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    private StorageService AdminStorage() => new(db, objects, mutationLock,
        new StorageOperationContext { Actor = "admin", IsAdministrator = true, CorrelationId = "protection-test" });

    [Fact]
    public async Task ProtectionRequiresAdministratorAndReason()
    {
        var file = await UploadAsync("file.txt", "important");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => storage.SetProtectionAsync(bucketId, file.Id, true, "important", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => AdminStorage().SetProtectionAsync(bucketId, file.Id, true, " ", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => AdminStorage().SetProtectionAsync(bucketId, file.Id, true, new string('x', 513), Token));
        Assert.False(await db.Objects.Select(x => x.IsProtected).SingleAsync());
    }

    [Fact]
    public async Task ProtectionBlocksApiDeletionAndPruningAndSurvivesUploads()
    {
        var file = await UploadAsync("file.txt", "first");
        await UploadAsync("file.txt", "second");
        var admin = AdminStorage();
        Assert.True(await admin.SetProtectionAsync(bucketId, file.Id, true, "Legal documents", Token));
        Assert.True(await admin.SetProtectionAsync(bucketId, file.Id, true, "Idempotent", Token));
        await Assert.ThrowsAsync<StorageObjectProtectedException>(() => storage.DeleteAsync("test-bucket", "file.txt", Token, "s3-key"));
        await UploadAsync("file.txt", "third");
        Assert.Equal(default, await storage.PruneVersionsAsync(file.Id, DateTime.UtcNow.AddDays(-30), 1, 1, Token));
        Assert.True(await db.Objects.Select(x => x.IsProtected).SingleAsync());
        Assert.Equal(3, await db.ObjectVersions.CountAsync());
        var enabled = await db.AuditLogs.SingleAsync(x => x.Action == "ObjectProtectionEnabled");
        Assert.Equal("admin", enabled.Actor);
        Assert.Equal("protection-test", enabled.CorrelationId);
        Assert.Contains("Legal documents", enabled.Details);
        Assert.Equal("s3-key", (await db.AuditLogs.SingleAsync(x => x.Action == "ObjectDeleteBlocked")).Actor);
        Assert.True(await admin.SetProtectionAsync(bucketId, file.Id, false, "Approved removal", Token));
        Assert.True(await storage.DeleteAsync("test-bucket", "file.txt", Token));
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "ObjectProtectionDisabled").ToListAsync());
    }

    [Fact]
    public async Task ProtectionCannotBeEnabledForRecycledOrPendingRemovalFiles()
    {
        var file = await UploadAsync("file.txt", "first");
        await UploadAsync("file.txt", "second");
        await RecycleAsync(file.Id);
        await Assert.ThrowsAsync<StorageProtectionConflictException>(() => AdminStorage().SetProtectionAsync(bucketId, file.Id, true, "Too late", Token));
        Assert.True(await storage.RestoreAsync(bucketId, file.Id, Token));
        await db.ObjectVersions.Where(x => x.Id != db.Objects.Select(o => o.CurrentVersionId).First())
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.PurgePendingUtc, DateTime.UtcNow));
        await Assert.ThrowsAsync<StorageProtectionConflictException>(() => AdminStorage().SetProtectionAsync(bucketId, file.Id, true, "Pending", Token));
    }

    [Fact]
    public async Task ProtectedStateDefensivelyPreventsWholeObjectPurge()
    {
        var file = await UploadAsync("file.txt", "important");
        await RecycleAsync(file.Id);
        await db.Objects.IgnoreQueryFilters().Where(x => x.Id == file.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.IsProtected, true));
        db.ChangeTracker.Clear();
        Assert.False(await storage.PurgeAsync(file.Id, Cutoff, Token));
        Assert.Single(objects.Files);
        Assert.Equal(1, await db.Objects.IgnoreQueryFilters().CountAsync());
    }
}
