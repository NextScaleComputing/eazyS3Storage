using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;

namespace EazyStorage.Service.Core.Services;

public sealed class SingleNodeClusterBlobRouter(
    IObjectStorage localStorage,
    string localNodeId = ObjectVersionStorageLocation.DefaultNodeId) : IClusterBlobRouter
{
    public string LocalNodeId { get; } = string.IsNullOrWhiteSpace(localNodeId)
        ? ObjectVersionStorageLocation.DefaultNodeId
        : localNodeId;

    public bool IsClusterEnabled => false;

    public async Task<ReplicatedWriteResult> WriteReplicatedAsync(
        Guid bucketId,
        Stream content,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine("Buckets", bucketId.ToString("N"), ".tmp", Guid.NewGuid().ToString("N"));
        var stored = await localStorage.WriteAsync(tempPath, content, cancellationToken);
        try
        {
            if (!string.IsNullOrWhiteSpace(expectedSha256)
                && !string.Equals(stored.ETag, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                await localStorage.DeleteAsync(tempPath, CancellationToken.None);
                throw new StorageContentHashMismatchException();
            }

            var path = BuildContentAddressedPath(bucketId, stored.ETag);
            await localStorage.MoveAsync(tempPath, path, cancellationToken);
            var placement = new BlobPlacement(LocalNodeId, path, BlobReplicaState.Committed);
            return new ReplicatedWriteResult(stored, path, [placement]);
        }
        catch
        {
            await localStorage.DeleteAsync(tempPath, CancellationToken.None);
            throw;
        }
    }

    public async Task WriteMetadataOnReplicasAsync(
        IReadOnlyList<BlobPlacement> placements,
        ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken)
    {
        foreach (var placement in placements.Where(x => x.State == BlobReplicaState.Committed))
            await localStorage.WriteMetadataAsync(placement.PhysicalPath, metadata, cancellationToken);
    }

    public async Task<Stream?> OpenReadAsync(ObjectVersion version, CancellationToken cancellationToken)
    {
        var location = version.StorageLocations
            .FirstOrDefault(x => x.ReplicaState == BlobReplicaState.Committed)
            ?? version.StorageLocations.FirstOrDefault();
        return location is null ? null : await localStorage.OpenReadAsync(location.PhysicalPath, cancellationToken);
    }

    public Task<Stream?> OpenNodeReadAsync(string nodeId, string physicalPath, CancellationToken cancellationToken) =>
        localStorage.OpenReadAsync(physicalPath, cancellationToken);

    public async Task<bool> ExistsOnAnyReplicaAsync(ObjectVersion version, CancellationToken cancellationToken)
    {
        foreach (var location in version.StorageLocations.Where(x => x.ReplicaState == BlobReplicaState.Committed))
        {
            if (await localStorage.ExistsAsync(location.PhysicalPath, cancellationToken))
                return true;
        }
        return false;
    }

    public async Task<ClusterDeleteResult> DeleteFromReplicasAsync(
        Guid bucketId,
        string physicalPath,
        IReadOnlyList<string> nodeIds,
        bool deleteSidecar,
        CancellationToken cancellationToken)
    {
        var existed = await localStorage.ExistsAsync(physicalPath, cancellationToken);
        if (deleteSidecar) await localStorage.DeleteAsync(physicalPath + ".mt", cancellationToken);
        await localStorage.DeleteAsync(physicalPath, cancellationToken);
        return new ClusterDeleteResult([LocalNodeId], [], existed);
    }

    public async Task<bool> DeleteFromNodeAsync(
        string nodeId,
        string physicalPath,
        bool deleteSidecar,
        CancellationToken cancellationToken)
    {
        if (deleteSidecar) await localStorage.DeleteAsync(physicalPath + ".mt", cancellationToken);
        await localStorage.DeleteAsync(physicalPath, cancellationToken);
        return true;
    }

    public Task<bool> PullReplicaAsync(
        string targetNodeId,
        string sourceNodeId,
        Guid bucketId,
        string physicalPath,
        string expectedBlobHash,
        ObjectVersionStorageMetadata? metadata,
        CancellationToken cancellationToken) => Task.FromResult(false);

    public static string BuildContentAddressedPath(Guid bucketId, string blobHash)
    {
        if (blobHash.Length < 6)
            throw new InvalidOperationException("The stored object hash is too short to form a storage path.");
        return Path.Combine("Buckets", bucketId.ToString("N"), blobHash[..2], blobHash[2..4], blobHash[4..6], blobHash);
    }
}
