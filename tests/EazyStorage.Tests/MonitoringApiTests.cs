using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Operations;
using EazyStorage.Service.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace EazyStorage.Tests;

public sealed class MonitoringApiTests : IAsyncLifetime
{
    private SqliteConnection connection = null!;
    private StorageDbContext db = null!;
    private SystemMonitoringService service = null!;

    public async Task InitializeAsync()
    {
        connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<StorageDbContext>()
            .UseSqlite(connection)
            .Options;
        db = new StorageDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var diskGuard = new DiskSpaceGuard(
            new FakeVolumeReader(100_000_000_000, 40_000_000_000),
            Options.Create(new DiskSpaceOptions { MinimumFreeBytes = 1_000_000_000, WarningFreePercent = 10 }));

        service = new SystemMonitoringService(
            db,
            diskGuard,
            new FakeHostEnvironment(),
            Options.Create(new RecycleBinOptions { RetentionDays = 30, CleanupIntervalMinutes = 60, FailureAlertThreshold = 3 }),
            Options.Create(new VersionRetentionOptions { Enabled = true, RecentDays = 30, MaxRecentVersions = 100, MaxOlderVersions = 10 }));
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task OverviewAndStorageBreakdownReturnSystemMetrics()
    {
        var bucket = new Bucket { Id = Guid.NewGuid(), Name = "media", UsedBytes = 250_000_000, QuotaBytes = 1_000_000_000 };
        var activeObj = new StoredObject { Id = Guid.NewGuid(), BucketId = bucket.Id, Key = "a.txt", IsProtected = true };
        var recycledObj = new StoredObject { Id = Guid.NewGuid(), BucketId = bucket.Id, Key = "b.txt", DeletedUtc = DateTime.UtcNow.AddDays(-40) };
        var version1 = new ObjectVersion { Id = Guid.NewGuid(), StoredObjectId = activeObj.Id, Size = 150_000_000, ContentType = "text/plain", BlobHash = "h1", Md5Hash = "m1" };
        var version2 = new ObjectVersion { Id = Guid.NewGuid(), StoredObjectId = recycledObj.Id, Size = 100_000_000, ContentType = "text/plain", BlobHash = "h2", Md5Hash = "m2" };

        db.Buckets.Add(bucket);
        db.Objects.AddRange(activeObj, recycledObj);
        db.ObjectVersions.AddRange(version1, version2);
        db.Users.Add(new User { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", SecurityStamp = "stamp", Role = UserRole.Admin, IsEnabled = true });
        db.ApiKeys.Add(new ApiKey { Id = Guid.NewGuid(), Name = "ci", AccessKey = "AKIA123", SecretHash = "sh", SecretCiphertext = "sc", AllBuckets = true });
        await db.SaveChangesAsync();

        activeObj.CurrentVersionId = version1.Id;
        recycledObj.CurrentVersionId = version2.Id;
        await db.SaveChangesAsync();

        var overview = await service.GetOverviewAsync(CancellationToken.None);
        Assert.Equal("Healthy", overview.Disk.State);
        Assert.Equal(40.0, overview.Disk.FreePercent);
        Assert.Equal(1, overview.Storage.BucketCount);
        Assert.Equal(1, overview.Storage.ActiveObjects);
        Assert.Equal(1, overview.Storage.RecycledObjects);
        Assert.Equal(2, overview.Storage.TotalVersions);
        Assert.Equal(1, overview.Storage.ProtectedObjects);
        Assert.Equal(1, overview.Users.Total);
        Assert.Equal(1, overview.ApiKeys.Active);
        Assert.Equal(1, overview.Cleanup.ExpiredObjects);

        var breakdown = await service.GetStorageBreakdownAsync(CancellationToken.None);
        var metric = Assert.Single(breakdown.Buckets);
        Assert.Equal("media", metric.Name);
        Assert.Equal(25.0, metric.UsagePercent);
        Assert.Equal(1, metric.ActiveObjects);
        Assert.Equal(1, metric.RecycledObjects);
    }

    [Fact]
    public async Task QueryAuditLogsFiltersAndPaginates()
    {
        var bucketId = Guid.NewGuid();
        db.AuditLogs.AddRange(
            new AuditLog { Id = Guid.NewGuid(), Action = "BucketCreated", Actor = "admin", BucketId = bucketId, OccurredUtc = DateTime.UtcNow.AddMinutes(-2) },
            new AuditLog { Id = Guid.NewGuid(), Action = "ApiKeyCreated", Actor = "admin", OccurredUtc = DateTime.UtcNow.AddMinutes(-1) },
            new AuditLog { Id = Guid.NewGuid(), Action = "BucketCreated", Actor = "ops", BucketId = bucketId, OccurredUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var page = await service.QueryAuditLogsAsync(new AuditLogQueryRequest { Action = "BucketCreated", Limit = 1, Offset = 0 }, CancellationToken.None);
        Assert.Equal(2, page.TotalCount);
        Assert.Single(page.Items);
        Assert.Equal("ops", page.Items[0].Actor);
        Assert.Contains("ApiKeyCreated", page.AvailableActions);
        Assert.Contains("BucketCreated", page.AvailableActions);
    }

    private sealed class FakeVolumeReader(long totalBytes, long availableBytes) : IStorageVolumeReader
    {
        public StorageVolumeCapacity Read() => new("data", totalBytes, availableBytes);
    }

    private sealed class FakeHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "EazyStorage";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
