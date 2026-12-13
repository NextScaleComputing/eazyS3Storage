using EazyStorage.Infrastructure.Entities;

namespace EazyStorage.Service.Core.Models;

public sealed record BlobPlacement(string NodeId, string PhysicalPath, BlobReplicaState State);

public sealed record ReplicatedWriteResult(
    Core.Interfaces.StoredFile File,
    string PhysicalPath,
    IReadOnlyList<BlobPlacement> Placements);

public sealed record ClusterDeleteResult(
    IReadOnlyList<string> DeletedNodeIds,
    IReadOnlyList<string> UnreachableNodeIds,
    bool AnyExisted);

public sealed record ClusterLeaseHandle(string Name, string OwnerNodeId, Guid LeaseToken, DateTime ExpiresUtc);

public sealed class InsufficientReplicasException(int requiredQuorum, int achievedCount)
    : IOException($"Write quorum not met. Required {requiredQuorum} replica(s), but only {achievedCount} succeeded.")
{
    public int RequiredQuorum { get; } = requiredQuorum;
    public int AchievedCount { get; } = achievedCount;
}
