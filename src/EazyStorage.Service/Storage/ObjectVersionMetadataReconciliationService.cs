using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Cluster;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Storage;

public sealed class ObjectVersionMetadataReconciliationService(
    IServiceScopeFactory scopeFactory,
    ILogger<ObjectVersionMetadataReconciliationService> logger,
    IOptions<ClusterOptions>? clusterOptions = null) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var localNodeId = clusterOptions?.Value.GetEffectiveNodeId() ?? ObjectVersionStorageLocation.DefaultNodeId;
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var objectStorage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
        var locations = await db.ObjectVersionStorageLocations
            .Where(location => !location.MetadataCheck
                && location.NodeId == localNodeId
                && location.ReplicaState == BlobReplicaState.Committed)
            .Include(location => location.ObjectVersion)
            .ThenInclude(version => version!.StoredObject)
            .ThenInclude(storedObject => storedObject!.Bucket)
            .ToListAsync(cancellationToken);

        foreach (var location in locations)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (!await objectStorage.ExistsAsync(location.PhysicalPath, cancellationToken))
                {
                    logger.LogWarning(
                        "Metadata sidecar was not created for object version {ObjectVersionId} because physical file {PhysicalPath} does not exist.",
                        location.ObjectVersionId,
                        location.PhysicalPath);
                    continue;
                }

                var metadata = CreateMetadata(location);
                var mergedMetadata = await MergeMetadataAsync(objectStorage, location.PhysicalPath, metadata, cancellationToken);
                await objectStorage.WriteMetadataAsync(location.PhysicalPath, mergedMetadata, cancellationToken);
                location.MetadataCheck = true;
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Could not reconcile metadata sidecar for object version {ObjectVersionId}.", location.ObjectVersionId);
            }
            catch (InvalidDataException ex)
            {
                logger.LogWarning(ex, "Metadata sidecar for object version {ObjectVersionId} is invalid.", location.ObjectVersionId);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static ObjectVersionStorageMetadata CreateMetadata(ObjectVersionStorageLocation location)
    {
        var version = location.ObjectVersion
            ?? throw new InvalidOperationException($"Storage location '{location.Id}' does not have an object version.");
        var storedObject = version.StoredObject
            ?? throw new InvalidOperationException($"Object version '{version.Id}' does not have a stored object.");
        var bucket = storedObject.Bucket
            ?? throw new InvalidOperationException($"Object version '{version.Id}' does not have a bucket.");
        var physicalFileName = Path.GetFileName(location.PhysicalPath);

        return new ObjectVersionStorageMetadata(
            SchemaVersion: 1,
            Bucket: bucket.Name,
            PhysicalFileName: physicalFileName,
            MetadataFileName: physicalFileName + ".mt",
            ContentSha256: version.BlobHash,
            ContentLength: version.Size,
            ObjectVersions:
            [
                new ObjectVersionRecoveryMetadata(
                    version.Id,
                    storedObject.Key.Replace('\\', '/'),
                    Path.GetFileName(storedObject.Key.Replace('\\', '/')),
                    version.ContentType,
                    version.CreatedUtc, version.ContentDisposition, version.CacheControl, version.UserMetadataJson)
            ]);
    }

    private static async Task<ObjectVersionStorageMetadata> MergeMetadataAsync(
        IObjectStorage objectStorage,
        string physicalPath,
        ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken)
    {
        var existingMetadata = await objectStorage.ReadMetadataAsync(physicalPath, cancellationToken);
        if (existingMetadata is null)
        {
            return metadata;
        }

        if (existingMetadata.SchemaVersion != metadata.SchemaVersion ||
            !string.Equals(existingMetadata.Bucket, metadata.Bucket, StringComparison.Ordinal) ||
            !string.Equals(existingMetadata.PhysicalFileName, metadata.PhysicalFileName, StringComparison.Ordinal) ||
            !string.Equals(existingMetadata.ContentSha256, metadata.ContentSha256, StringComparison.OrdinalIgnoreCase) ||
            existingMetadata.ContentLength != metadata.ContentLength)
        {
            throw new InvalidDataException($"Metadata for physical object '{physicalPath}' does not match its database record.");
        }

        return existingMetadata with
        {
            ObjectVersions = existingMetadata.ObjectVersions.Any(existingVersion =>
                existingVersion.ObjectVersionId == metadata.ObjectVersions[0].ObjectVersionId)
                ? existingMetadata.ObjectVersions
                : [.. existingMetadata.ObjectVersions, metadata.ObjectVersions[0]]
        };
    }
}
