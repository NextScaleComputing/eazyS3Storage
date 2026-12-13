using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Data.Migrations;
using EazyStorage.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace EazyStorage.Tests;

public sealed class StorageUserRemovalTests
{
    [Fact]
    public void RemovalMigrationDropsOnlyTheUsersTable()
    {
        var migration = new RemoveUsers();
        Assert.Equal("Users", Assert.Single(migration.UpOperations.OfType<DropTableOperation>()).Name);
    }

    [Fact]
    public void RemovalMigrationDropsOnlyBucketOwnershipColumn()
    {
        var migration = new RemoveUsers();
        var column = Assert.Single(migration.UpOperations.OfType<DropColumnOperation>());
        Assert.Equal(("Buckets", "ResponsibleUserId"), (column.Table, column.Name));
    }

    [Fact]
    public void CurrentStorageModelHasEnterpriseUsersAndApiKeysTables()
    {
        using var db = CreateContext();
        Assert.Contains(db.Model.GetEntityTypes(), entity => entity.GetTableName() == "Users");
        Assert.Contains(db.Model.GetEntityTypes(), entity => entity.GetTableName() == "ApiKeys");
        Assert.Contains(db.Model.GetEntityTypes(), entity => entity.GetTableName() == "ApiKeyBucketPermissions");
    }

    [Fact]
    public void CurrentBucketModelHasNoUserOwnership()
    {
        using var db = CreateContext();
        Assert.Null(db.Model.FindEntityType(typeof(Bucket))!.FindProperty("ResponsibleUserId"));
    }

    private static StorageDbContext CreateContext() => new(new DbContextOptionsBuilder<StorageDbContext>()
        .UseMySql("Server=127.0.0.1;Database=model_only;User ID=unused;Password=unused",
            new MariaDbServerVersion(new Version(11, 4, 0))).Options);
}
