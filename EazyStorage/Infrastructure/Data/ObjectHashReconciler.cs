using EazyStorage.Infrastructure.Helper;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Data;

public static class ObjectHashReconciler
{
    private const int BatchSize = 500;

    public static async Task<int> ReconcileMissingHashesAsync(
        StorageDbContext db,
        CancellationToken cancellationToken = default)
    {
        var updatedObjects = await BackfillObjectKeyHashesAsync(db, cancellationToken);
        var updatedFolders = await BackfillFolderPathHashesAsync(db, cancellationToken);
        return updatedObjects + updatedFolders;
    }

    private static async Task<int> BackfillObjectKeyHashesAsync(
        StorageDbContext db,
        CancellationToken cancellationToken)
    {
        var total = 0;
        while (true)
        {
            var batch = await db.Objects.IgnoreQueryFilters()
                .Where(x => x.KeyHash == null)
                .OrderBy(x => x.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0) return total;

            foreach (var item in batch) item.KeyHash = ObjectHash.ComputeNormalized(item.Key);
            await db.SaveChangesAsync(cancellationToken);
            total += batch.Count;
        }
    }

    private static async Task<int> BackfillFolderPathHashesAsync(
        StorageDbContext db,
        CancellationToken cancellationToken)
    {
        var total = 0;
        while (true)
        {
            var batch = await db.ObjectFolders
                .Where(x => x.PathHash == null)
                .OrderBy(x => x.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0) return total;

            foreach (var folder in batch) folder.PathHash = ObjectHash.ComputeNormalized(folder.Path);
            await db.SaveChangesAsync(cancellationToken);
            total += batch.Count;
        }
    }
}
