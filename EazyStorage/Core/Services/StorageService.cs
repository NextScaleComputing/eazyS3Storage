using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Core.Services;

public sealed partial class StorageService(
    StorageDbContext db,
    IObjectStorage objects,
    StorageMutationLock mutationLock,
    StorageOperationContext? operationContext = null,
    IClusterBlobRouter? blobRouter = null) : IStorageService
{
    private IClusterBlobRouter Router => blobRouter ??= new SingleNodeClusterBlobRouter(objects);

    public Task<StoredObject?> GetAsync(string bucketName, string key, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key)) return Task.FromResult<StoredObject?>(null);
        var keyHash = ObjectHash.ComputeNormalized(key);
        return db.Objects
            .Include(x => x.CurrentVersion)
            .ThenInclude(x => x!.StorageLocations)
            .SingleOrDefaultAsync(x => x.Bucket!.Name == bucketName && x.KeyHash == keyHash, cancellationToken);
    }

    public async Task<StoredObject> PutAsync(
        string bucketName,
        string key,
        string contentType,
        Stream content,
        CancellationToken cancellationToken,
        string? sourceAccessKey = null,
        ObjectHttpMetadata? httpMetadata = null,
        string? expectedSha256 = null,
        string? compositeETag = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        httpMetadata?.Validate();

        var bucket = await db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Name == bucketName, cancellationToken)
            ?? throw new KeyNotFoundException($"Bucket '{bucketName}' was not found.");
        var replicated = await Router.WriteReplicatedAsync(bucket.Id, content, expectedSha256, cancellationToken);
        var stored = replicated.File;
        var path = replicated.PhysicalPath;

        try
        {
            using var mutation = await mutationLock.AcquireAsync(bucket.Id, cancellationToken);
            var committed = await CommitUploadedVersionAsync(
                bucket.Id, bucket.Name, key, contentType, stored, path, replicated.Placements,
                sourceAccessKey, httpMetadata, compositeETag, cancellationToken);

            var metadata = await CreateMetadataAsync(bucket.Name, key, path, stored, committed.Version, cancellationToken);
            await Router.WriteMetadataOnReplicasAsync(replicated.Placements, metadata, cancellationToken);
            return committed.StoredObject;
        }
        catch
        {
            await CleanupUnreferencedPlacementsAsync(bucket.Id, path, replicated.Placements);
            throw;
        }
    }

    private async Task<(StoredObject StoredObject, ObjectVersion Version)> CommitUploadedVersionAsync(
        Guid bucketId,
        string bucketName,
        string key,
        string contentType,
        StoredFile stored,
        string path,
        IReadOnlyList<BlobPlacement> placements,
        string? sourceAccessKey,
        ObjectHttpMetadata? httpMetadata,
        string? compositeETag,
        CancellationToken cancellationToken)
    {
        return await GaleraRetryHelper.ExecuteAsync(async () =>
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                await ReserveBucketQuotaAtomicallyAsync(bucketId, bucketName, stored.Length, cancellationToken);

                var keyHash = ObjectHash.ComputeNormalized(key);
                var existing = await db.Objects
                    .IgnoreQueryFilters()
                    .SingleOrDefaultAsync(x => x.BucketId == bucketId && x.KeyHash == keyHash, cancellationToken);
                if (existing?.DeletedUtc is not null && !await HasAllVersionFilesAsync(existing.Id, cancellationToken))
                    throw new IOException("This recycled file is being permanently removed. Retry the upload after cleanup completes.");
                if (existing?.DeletedUtc is not null)
                    await RepairVersionMetadataAsync(existing.Id, bucketName, existing.Key, cancellationToken);

                var parentObjectFolder = await ObjectFolderResolver.GetParentObjectFolderAsync(db, bucketId, existing?.Key ?? key, cancellationToken);
                existing = UpsertStoredObject(bucketId, key, keyHash, parentObjectFolder, existing, sourceAccessKey);

                var version = CreateObjectVersion(existing.Id, contentType, stored, sourceAccessKey, httpMetadata, compositeETag);
                var now = DateTime.UtcNow;
                db.ObjectVersions.Add(version);
                foreach (var placement in placements)
                {
                    db.ObjectVersionStorageLocations.Add(new ObjectVersionStorageLocation
                    {
                        Id = Guid.NewGuid(),
                        ObjectVersionId = version.Id,
                        ObjectVersion = version,
                        NodeId = placement.NodeId,
                        ReplicaState = placement.State,
                        PhysicalPath = placement.PhysicalPath,
                        MetadataCheck = true,
                        LastVerifiedUtc = now,
                        CreatedUtc = now
                    });
                }

                // Save parent/version/locations before assigning CurrentVersion reverse FK.
                await db.SaveChangesAsync(cancellationToken);
                existing.CurrentVersion = version;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (existing, version);
            });
        }, cancellationToken);
    }

    private async Task ReserveBucketQuotaAtomicallyAsync(
        Guid bucketId,
        string bucketName,
        long contentLength,
        CancellationToken cancellationToken)
    {
        var updated = await db.Buckets
            .Where(b => b.Id == bucketId
                && (b.QuotaBytes == null || (contentLength <= b.QuotaBytes && b.UsedBytes <= b.QuotaBytes - contentLength)))
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.UsedBytes, b => b.UsedBytes + contentLength), cancellationToken);

        if (updated == 0)
        {
            var current = await db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bucketId, cancellationToken)
                ?? throw new KeyNotFoundException($"Bucket '{bucketName}' was not found.");
            throw new StorageQuotaExceededException(current.QuotaBytes ?? 0, current.UsedBytes);
        }

        var tracked = db.ChangeTracker.Entries<Bucket>().FirstOrDefault(e => e.Entity.Id == bucketId);
        if (tracked is not null)
            await tracked.ReloadAsync(cancellationToken);
    }

    private StoredObject UpsertStoredObject(
        Guid bucketId,
        string key,
        string keyHash,
        ObjectFolder? parentObjectFolder,
        StoredObject? existing,
        string? sourceAccessKey)
    {
        if (existing is null)
        {
            var created = new StoredObject
            {
                Id = Guid.NewGuid(),
                BucketId = bucketId,
                Key = key,
                KeyHash = keyHash,
                ParentObjectFolder = parentObjectFolder
            };
            db.Objects.Add(created);
            return created;
        }

        existing.KeyHash = keyHash;
        existing.ParentObjectFolder = parentObjectFolder;
        if (existing.DeletedUtc is not null)
            AddLifecycleAudit("ObjectRestored", existing, actor: sourceAccessKey, details: "Restored by upload.");
        existing.DeletedUtc = null;
        return existing;
    }

    private static ObjectVersion CreateObjectVersion(
        Guid storedObjectId,
        string contentType,
        StoredFile stored,
        string? sourceAccessKey,
        ObjectHttpMetadata? httpMetadata,
        string? compositeETag) => new()
        {
            Id = Guid.NewGuid(),
            StoredObjectId = storedObjectId,
            BlobHash = stored.ETag,
            Md5Hash = stored.Md5,
            ETag = string.IsNullOrWhiteSpace(compositeETag) ? stored.Md5 : compositeETag,
            IsEncrypted = stored.IsEncrypted,
            ContentType = contentType,
            ContentDisposition = httpMetadata?.ContentDisposition,
            CacheControl = httpMetadata?.CacheControl,
            UserMetadataJson = httpMetadata?.ToJson(),
            Size = stored.Length,
            SourceAccessKey = sourceAccessKey
        };

    private async Task CleanupUnreferencedPlacementsAsync(Guid bucketId, string path, IReadOnlyList<BlobPlacement> placements)
    {
        foreach (var placement in placements)
        {
            try
            {
                var referenced = await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
                    .AnyAsync(x => x.NodeId == placement.NodeId && x.PhysicalPath == path, CancellationToken.None);
                if (!referenced)
                    await Router.DeleteFromNodeAsync(placement.NodeId, path, deleteSidecar: false, CancellationToken.None);
            }
            catch
            {
                // Best-effort cleanup after failed DB commit.
            }
        }
    }

    private async Task<ObjectVersionStorageMetadata> CreateMetadataAsync(
        string bucket,
        string storageKey,
        string physicalPath,
        StoredFile stored,
        ObjectVersion version,
        CancellationToken cancellationToken)
    {
        var physicalFileName = Path.GetFileName(physicalPath);
        var objectVersion = new ObjectVersionRecoveryMetadata(
            version.Id,
            storageKey.Replace('\\', '/'),
            Path.GetFileName(storageKey.Replace('\\', '/')),
            version.ContentType,
            version.CreatedUtc, version.ContentDisposition, version.CacheControl, version.UserMetadataJson);
        var existingMetadata = await objects.ReadMetadataAsync(physicalPath, cancellationToken);

        if (existingMetadata is null)
        {
            return new ObjectVersionStorageMetadata(
                SchemaVersion: 1,
                Bucket: bucket,
                PhysicalFileName: physicalFileName,
                MetadataFileName: physicalFileName + ".mt",
                ContentSha256: stored.ETag,
                ContentLength: stored.Length,
                ObjectVersions: [objectVersion]);
        }

        if (existingMetadata.SchemaVersion != 1 ||
            !string.Equals(existingMetadata.Bucket, bucket, StringComparison.Ordinal) ||
            !string.Equals(existingMetadata.PhysicalFileName, physicalFileName, StringComparison.Ordinal) ||
            !string.Equals(existingMetadata.ContentSha256, stored.ETag, StringComparison.OrdinalIgnoreCase) ||
            existingMetadata.ContentLength != stored.Length)
        {
            throw new InvalidDataException($"Metadata for physical object '{physicalPath}' does not match the uploaded content.");
        }

        return existingMetadata with
        {
            ObjectVersions = existingMetadata.ObjectVersions.Any(x => x.ObjectVersionId == version.Id)
                ? existingMetadata.ObjectVersions
                : [.. existingMetadata.ObjectVersions, objectVersion]
        };
    }

    public async Task<bool> DeleteAsync(string bucketName, string key, CancellationToken cancellationToken, string? actor = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var keyHash = ObjectHash.ComputeNormalized(key);
        var bucketId = await db.Buckets.AsNoTracking()
            .Where(x => x.Name == bucketName)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (bucketId is null) return false;

        using var mutation = await mutationLock.AcquireAsync(bucketId.Value, cancellationToken);
        var existing = await db.Objects.SingleOrDefaultAsync(x => x.BucketId == bucketId.Value && x.KeyHash == keyHash, cancellationToken);
        if (existing is null) return false;
        await db.Entry(existing).ReloadAsync(cancellationToken);
        if (existing.DeletedUtc is not null) return false;
        var now = DateTime.UtcNow;
        if (existing.IsActivelyProtected(now))
        {
            var reason = existing.IsUnderComplianceLock(now)
                ? $"Object is under WORM Compliance lock until {existing.RetainUntilUtc:u}."
                : existing.LockMode == ObjectLockMode.Governance && existing.RetainUntilUtc > now
                    ? $"Object is under WORM Governance lock until {existing.RetainUntilUtc:u}."
                    : "File protection is enabled.";
            AddLifecycleAudit("ObjectDeleteBlocked", existing, actor, reason);
            await db.SaveChangesAsync(cancellationToken);
            throw new StorageObjectProtectedException(reason);
        }
        existing.DeletedUtc = now;
        AddLifecycleAudit("ObjectDeleted", existing, actor);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task ReconcileBucketUsageAsync(CancellationToken cancellationToken)
    {
        var buckets = await db.Buckets.ToListAsync(cancellationToken);
        foreach (var bucket in buckets)
        {
            using var mutation = await mutationLock.AcquireAsync(bucket.Id, cancellationToken);
            var actual = await db.ObjectVersions.IgnoreQueryFilters()
                .Where(x => x.StoredObject!.BucketId == bucket.Id)
                .SumAsync(x => (long?)x.Size, cancellationToken) ?? 0;
            if (bucket.UsedBytes != actual)
                bucket.UsedBytes = actual;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string GetContentAddressedPath(Guid bucketId, string blobHash)
    {
        if (blobHash.Length < 6)
        {
            throw new InvalidOperationException("The object storage returned an invalid blob hash.");
        }

        return Path.Combine(
            "Buckets",
            bucketId.ToString("N"),
            blobHash[..2],
            blobHash[2..4],
            blobHash[4..6],
            blobHash);
    }
}
