using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Models;

namespace EazyStorage.Service.Core.Interfaces;

public interface IClusterBlobRouter
{
    string LocalNodeId { get; }
    bool IsClusterEnabled { get; }

    Task<ReplicatedWriteResult> WriteReplicatedAsync(
        Guid bucketId,
        Stream content,
        string? expectedSha256,
        CancellationToken cancellationToken);

    Task WriteMetadataOnReplicasAsync(
        IReadOnlyList<BlobPlacement> placements,
        ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken);

    Task<Stream?> OpenReadAsync(ObjectVersion version, CancellationToken cancellationToken);

    Task<Stream?> OpenNodeReadAsync(string nodeId, string physicalPath, CancellationToken cancellationToken);

    Task<bool> ExistsOnAnyReplicaAsync(ObjectVersion version, CancellationToken cancellationToken);

    Task<ClusterDeleteResult> DeleteFromReplicasAsync(
        Guid bucketId,
        string physicalPath,
        IReadOnlyList<string> nodeIds,
        bool deleteSidecar,
        CancellationToken cancellationToken);

    Task<bool> DeleteFromNodeAsync(
        string nodeId,
        string physicalPath,
        bool deleteSidecar,
        CancellationToken cancellationToken);

    Task<bool> PullReplicaAsync(
        string targetNodeId,
        string sourceNodeId,
        Guid bucketId,
        string physicalPath,
        string expectedBlobHash,
        ObjectVersionStorageMetadata? metadata,
        CancellationToken cancellationToken);
}
