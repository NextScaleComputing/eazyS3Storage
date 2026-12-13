using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Core.Services;

public sealed partial class StorageService
{
    public async Task<IReadOnlyList<ObjectVersion>> GetVersionsAsync(string bucketName, string key, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key)) return [];
        var keyHash = ObjectHash.ComputeNormalized(key);
        return await db.ObjectVersions
            .Include(x => x.StoredObject)
            .Include(x => x.StorageLocations)
            .Where(x => x.StoredObject!.Bucket!.Name == bucketName && x.StoredObject.KeyHash == keyHash)
            .OrderByDescending(x => x.CreatedUtc)
            .ToListAsync(cancellationToken);
    }

    public Task<ObjectVersion?> GetVersionAsync(string bucketName, string key, Guid versionId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key)) return Task.FromResult<ObjectVersion?>(null);
        var keyHash = ObjectHash.ComputeNormalized(key);
        return db.ObjectVersions
            .Include(x => x.StoredObject)
            .ThenInclude(x => x!.Bucket)
            .Include(x => x.StorageLocations)
            .SingleOrDefaultAsync(x => x.Id == versionId && x.StoredObject!.Bucket!.Name == bucketName && x.StoredObject.KeyHash == keyHash, cancellationToken);
    }
}