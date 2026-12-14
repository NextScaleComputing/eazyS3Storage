using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Models;

namespace EazyStorage.Service.Core.Interfaces;

public interface IStorageService
{
    Task<StoredObject?> GetAsync(string bucketName, string key, CancellationToken cancellationToken);
    Task<IReadOnlyList<ObjectVersion>> GetVersionsAsync(string bucketName, string key, CancellationToken cancellationToken);
    Task<ObjectVersion?> GetVersionAsync(string bucketName, string key, Guid versionId, CancellationToken cancellationToken);
    Task<StoredObject> PutAsync(string bucketName, string key, string contentType, Stream content, CancellationToken cancellationToken, string? sourceAccessKey = null, ObjectHttpMetadata? httpMetadata = null, string? expectedSha256 = null, string? compositeETag = null);
    Task<bool> DeleteAsync(string bucketName, string key, CancellationToken cancellationToken, string? actor = null);
    Task<bool> RestoreAsync(Guid bucketId, Guid objectId, CancellationToken cancellationToken);
    Task<bool> SetProtectionAsync(Guid bucketId, Guid objectId, bool isProtected, string reason, CancellationToken cancellationToken);
    Task<bool> SetObjectLockAsync(Guid bucketId, Guid objectId, ObjectLockMode lockMode, DateTime? retainUntilUtc, string reason, CancellationToken cancellationToken);
    Task<bool> PurgeAsync(Guid objectId, DateTime deletedBeforeUtc, CancellationToken cancellationToken);
    Task<CleanupResult> PurgeWithResultAsync(Guid objectId, DateTime deletedBeforeUtc, CancellationToken cancellationToken);
    Task<CleanupResult> PruneVersionsAsync(Guid objectId, DateTime recentCutoffUtc, int recentLimit, int olderLimit, CancellationToken cancellationToken);
    Task ReconcileBucketUsageAsync(CancellationToken cancellationToken);
}
