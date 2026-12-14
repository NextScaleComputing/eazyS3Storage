using EazyStorage.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Data;

public static class DatabaseSeeder
{
    public static Task EnsureDatabaseDeletedAsync(StorageDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.EnsureDeletedAsync(cancellationToken);
    }

    public static Task MigrateDbContextAsync(StorageDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.MigrateAsync(cancellationToken);
    }

    public static async Task CreateSampleDataAsync(
        StorageDbContext db,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var bucket = await db.Buckets.SingleOrDefaultAsync(x => x.Name == "sample-bucket", cancellationToken);
        if (bucket is null)
        {
            bucket = new Bucket
            {
                Id = Guid.NewGuid(),
                Name = "sample-bucket"
            };
            db.Buckets.Add(bucket);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

}
