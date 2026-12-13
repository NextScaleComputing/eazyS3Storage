using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Data;

public static class ObjectFolderResolver
{
    public static async Task<ObjectFolder?> GetParentObjectFolderAsync(
        StorageDbContext db,
        Guid bucketId,
        string key,
        CancellationToken cancellationToken)
    {
        var segments = key.Split('/');
        if (segments.Length == 1) return null;

        var folderEntries = Enumerable.Range(1, segments.Length - 1)
            .Select(length =>
            {
                var path = string.Join('/', segments[..length]);
                return (Name: segments[length - 1], Path: path, PathHash: ObjectHash.ComputeNormalized(path));
            })
            .ToList();
        var pathHashes = folderEntries.Select(x => x.PathHash).ToList();
        var existingFolders = await db.ObjectFolders
            .Where(x => x.BucketId == bucketId && x.PathHash != null && pathHashes.Contains(x.PathHash))
            .ToDictionaryAsync(x => x.PathHash!, cancellationToken);

        ObjectFolder? parent = null;
        foreach (var entry in folderEntries)
        {
            if (!existingFolders.TryGetValue(entry.PathHash, out var folder))
            {
                folder = new ObjectFolder
                {
                    BucketId = bucketId,
                    ParentObjectFolder = parent,
                    Name = entry.Name,
                    Path = entry.Path,
                    PathHash = entry.PathHash
                };
                db.ObjectFolders.Add(folder);
                existingFolders.Add(entry.PathHash, folder);
            }

            parent = folder;
        }

        return parent;
    }

    /// <summary>
    /// Finds stored objects whose key implies a folder but that have no ParentObjectFolder set
    /// (e.g. rows created before the ObjectFolder hierarchy existed) and links them to the
    /// resolved/created folder chain.
    /// </summary>
    public static async Task<int> ReconcileMissingObjectFoldersAsync(
        StorageDbContext db,
        CancellationToken cancellationToken = default)
    {
        var candidates = await db.Objects
            .Where(x => x.ParentObjectFolderId == null && x.Key.Contains("/"))
            .Select(x => new { x.Id, x.BucketId, x.Key })
            .ToListAsync(cancellationToken);

        var updatedCount = 0;
        foreach (var candidate in candidates)
        {
            var parentObjectFolder = await GetParentObjectFolderAsync(db, candidate.BucketId, candidate.Key, cancellationToken);
            if (parentObjectFolder is null) continue;

            var storedObject = await db.Objects.SingleAsync(x => x.Id == candidate.Id, cancellationToken);
            storedObject.ParentObjectFolder = parentObjectFolder;
            updatedCount++;
        }

        if (updatedCount > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return updatedCount;
    }
}
