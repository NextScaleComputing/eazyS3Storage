using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using EazyStorage.Service.Areas.AdminAPI.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    [Fact]
    public async Task KeyHashLookupsAreCaseInsensitiveAndPreserveOriginalCasing()
    {
        var uploaded = await UploadAsync("Docs/Report.PDF", "v1");
        Assert.Equal("Docs/Report.PDF", uploaded.Key);
        Assert.Equal(ObjectHash.ComputeNormalized("docs/report.pdf"), uploaded.KeyHash);

        var fetched = await storage.GetAsync("test-bucket", "docs/report.pdf", Token);
        Assert.NotNull(fetched);
        Assert.Equal(uploaded.Id, fetched.Id);
        Assert.Equal("Docs/Report.PDF", fetched.Key);

        var updated = await UploadAsync("DOCS/report.pdf", "v2");
        Assert.Equal(uploaded.Id, updated.Id);
        Assert.Equal("Docs/Report.PDF", updated.Key);

        var versions = await storage.GetVersionsAsync("test-bucket", "docs/REPORT.pdf", Token);
        Assert.Equal(2, versions.Count);

        Assert.True(await storage.DeleteAsync("test-bucket", "DOCS/REPORT.PDF", Token));
        using var services = RecycleApiServices();
        var controller = new BucketsController(mutationLock) { ControllerContext = CreateControllerContext(services) };
        Assert.IsType<NoContentResult>(await controller.PurgeRecycledObject(bucketId, "docs/report.pdf", Token));
        Assert.False(await db.Objects.IgnoreQueryFilters().AnyAsync(x => x.Id == uploaded.Id, Token));
    }

    [Fact]
    public async Task FolderResolutionSharesFolderAcrossDifferentKeyCasings()
    {
        await UploadAsync("Docs/Sub/First.txt", "a");
        await UploadAsync("docs/sub/Second.txt", "b");

        var folders = await db.ObjectFolders.Where(x => x.BucketId == bucketId).OrderBy(x => x.Path).ToListAsync(Token);
        Assert.Equal(2, folders.Count);
        Assert.Equal("Docs", folders[0].Path);
        Assert.Equal(ObjectHash.ComputeNormalized("docs"), folders[0].PathHash);
        Assert.Equal("Docs/Sub", folders[1].Path);
        Assert.Equal(ObjectHash.ComputeNormalized("docs/sub"), folders[1].PathHash);
    }

    [Fact]
    public async Task HashReconcilerBackfillsActiveRecycledObjectsAndFolders()
    {
        var folder = new ObjectFolder { BucketId = bucketId, Name = "Legacy", Path = "Legacy", PathHash = null };
        var active = new StoredObject { Id = Guid.NewGuid(), BucketId = bucketId, Key = "Legacy/Active.txt", KeyHash = null };
        var recycled = new StoredObject { Id = Guid.NewGuid(), BucketId = bucketId, Key = "Legacy/Old.txt", KeyHash = null, DeletedUtc = Cutoff };
        db.ObjectFolders.Add(folder);
        db.Objects.AddRange(active, recycled);
        await db.SaveChangesAsync(Token);

        var count = await ObjectHashReconciler.ReconcileMissingHashesAsync(db, Token);
        Assert.Equal(3, count);

        db.ChangeTracker.Clear();
        Assert.Equal(ObjectHash.ComputeNormalized("legacy"), (await db.ObjectFolders.SingleAsync(x => x.Id == folder.Id, Token)).PathHash);
        Assert.Equal(ObjectHash.ComputeNormalized("legacy/active.txt"), (await db.Objects.SingleAsync(x => x.Id == active.Id, Token)).KeyHash);
        Assert.Equal(ObjectHash.ComputeNormalized("legacy/old.txt"), (await db.Objects.IgnoreQueryFilters().SingleAsync(x => x.Id == recycled.Id, Token)).KeyHash);
    }
}
