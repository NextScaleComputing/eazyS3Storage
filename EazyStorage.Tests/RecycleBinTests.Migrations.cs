using System.Text;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    [Fact]
    public async Task UserRemovalMigrationPreservesExistingBucketsAndApiKeys()
    {
        var connection = new MySqlConnectionStringBuilder(db.Database.GetConnectionString() ?? throw new InvalidOperationException("A test connection string is required."))
        {
            Database = "recycle_migration_" + Guid.NewGuid().ToString("N")
        };
        await using var migrated = new StorageDbContext(new DbContextOptionsBuilder<StorageDbContext>()
            .UseMySql(connection.ConnectionString, new MariaDbServerVersion(new Version(11, 4, 0))).Options);
        var migrator = migrated.GetService<IMigrator>();
        var bucketId = Guid.NewGuid();
        var keyId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        try
        {
            await migrator.MigrateAsync("20261025024026_AddUserLoginLockout", Token);
            await migrated.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Users (Id, Name, PasswordHash, CreatedUtc, FailedLoginAttempts) VALUES ({ownerId}, 'old-admin', 'unused-hash', {DateTime.UtcNow}, 0)", Token);
            await migrated.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Buckets (Id, Name, CreatedUtc, ResponsibleUserId) VALUES ({bucketId}, 'preserved-bucket', {DateTime.UtcNow}, {ownerId})", Token);
            await migrated.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ApiKeys (Id, AccessKey, SecretHash, BucketId, AllowEdit, CreatedUtc) VALUES ({keyId}, 'preserved-access', 'preserved-hash', {bucketId}, true, {DateTime.UtcNow})", Token);

            await migrator.MigrateAsync(cancellationToken: Token);

            var bucket = await migrated.Buckets.SingleAsync(Token);
            Assert.Equal((bucketId, "preserved-bucket"), (bucket.Id, bucket.Name));
        }
        finally
        {
            await migrated.Database.EnsureDeletedAsync(Token);
        }
    }

    [Fact]
    public async Task FullMigrationChainSupportsFoldersQuotasAndCleanupSnapshots()
    {
        var connection = new MySqlConnectionStringBuilder(db.Database.GetConnectionString() ?? throw new InvalidOperationException("A test connection string is required."))
        {
            Database = "recycle_migration_" + Guid.NewGuid().ToString("N")
        };
        await using var migrated = new StorageDbContext(new DbContextOptionsBuilder<StorageDbContext>()
            .UseMySql(connection.ConnectionString, new MariaDbServerVersion(new Version(11, 4, 0)),
                options => options.EnableRetryOnFailure()).Options);
        using var mutations = new StorageMutationLock();
        try
        {
            await migrated.Database.MigrateAsync();
            var bucket = new Bucket { Id = Guid.NewGuid(), Name = "migrated", QuotaBytes = 10 };
            migrated.Buckets.Add(bucket);
            await migrated.SaveChangesAsync();
            var service = new StorageService(migrated, new MemoryObjectStorage(), mutations);
            using var content = new MemoryStream(Encoding.UTF8.GetBytes("content"));
            await service.PutAsync(bucket.Name, "folder/file.txt", "text/plain", content, Token);
            var folder = await migrated.ObjectFolders.SingleAsync();
            folder.ShortName = "Folder display name";
            await migrated.SaveChangesAsync();
            Assert.Equal("Folder display name", await migrated.ObjectFolders.Select(x => x.ShortName).SingleAsync());
            Assert.Empty(await migrated.CleanupRuns.ToListAsync());
            Assert.Empty(await migrated.CleanupFailures.ToListAsync());
            Assert.Empty(await migrated.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await migrated.Database.EnsureDeletedAsync();
        }
    }
}
