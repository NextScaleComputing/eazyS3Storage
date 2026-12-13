using System.Collections.Concurrent;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public sealed class ClusterBlobRouter(
    StorageDbContext db,
    IObjectStorage localStorage,
    IClusterPeerClient peerClient,
    IOptions<ClusterOptions> options,
    ILogger<ClusterBlobRouter> logger) : IClusterBlobRouter
{
    public string LocalNodeId => options.Value.GetEffectiveNodeId();

    public bool IsClusterEnabled => options.Value.Enabled;

    public async Task<ReplicatedWriteResult> WriteReplicatedAsync(
        Guid bucketId,
        Stream content,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine("Buckets", bucketId.ToString("N"), ".tmp", Guid.NewGuid().ToString("N"));
        var stored = await localStorage.WriteAsync(tempPath, content, cancellationToken);
        var path = SingleNodeClusterBlobRouter.BuildContentAddressedPath(bucketId, stored.ETag);
        var movedLocally = false;

        try
        {
            if (!string.IsNullOrWhiteSpace(expectedSha256)
                && !string.Equals(stored.ETag, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new StorageContentHashMismatchException();
            }

            if (!IsClusterEnabled)
            {
                await localStorage.MoveAsync(tempPath, path, cancellationToken);
                movedLocally = true;
                return new ReplicatedWriteResult(stored, path, [new BlobPlacement(LocalNodeId, path, BlobReplicaState.Committed)]);
            }

            var (desiredReplicas, minQuorum) = await LoadReplicationPolicyAsync(cancellationToken);
            var candidates = await SelectTargetNodesAsync(desiredReplicas, stored.Length, cancellationToken);
            var localSelected = candidates.Any(x => string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal));
            var remoteTargets = candidates.Where(x => !string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal)).ToList();

            var placements = new ConcurrentBag<BlobPlacement>();
            string readSourcePath = tempPath;
            if (localSelected)
            {
                await localStorage.MoveAsync(tempPath, path, cancellationToken);
                movedLocally = true;
                readSourcePath = path;
                placements.Add(new BlobPlacement(LocalNodeId, path, BlobReplicaState.Committed));
            }

            if (remoteTargets.Count > 0)
            {
                await ReplicateToPeersAsync(remoteTargets, readSourcePath, path, stored.ETag, placements, cancellationToken);
            }

            var placedList = placements.OrderBy(x => x.NodeId, StringComparer.Ordinal).ToList();
            if (placedList.Count < minQuorum)
            {
                await CleanupFailedWriteAsync(path, placedList, cancellationToken);
                throw new InsufficientReplicasException(minQuorum, placedList.Count);
            }

            return new ReplicatedWriteResult(stored, path, placedList);
        }
        catch
        {
            if (!movedLocally)
                await SafeDeleteLocalAsync(tempPath);
            throw;
        }
        finally
        {
            if (!movedLocally)
                await SafeDeleteLocalAsync(tempPath);
        }
    }

    public async Task WriteMetadataOnReplicasAsync(
        IReadOnlyList<BlobPlacement> placements,
        ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken)
    {
        var committed = placements.Where(x => x.State == BlobReplicaState.Committed).ToList();
        if (committed.Count == 0) return;

        var endpoints = await LoadEndpointMapAsync(committed.Select(x => x.NodeId), cancellationToken);
        foreach (var placement in committed)
        {
            if (string.Equals(placement.NodeId, LocalNodeId, StringComparison.Ordinal))
            {
                await localStorage.WriteMetadataAsync(placement.PhysicalPath, metadata, cancellationToken);
                continue;
            }

            if (endpoints.TryGetValue(placement.NodeId, out var endpoint) && !string.IsNullOrWhiteSpace(endpoint))
            {
                try
                {
                    await peerClient.WriteMetadataAsync(endpoint, placement.PhysicalPath, metadata, cancellationToken);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to write metadata sidecar on peer {NodeId} for {Path}.", placement.NodeId, placement.PhysicalPath);
                }
            }
        }
    }

    public async Task<Stream?> OpenReadAsync(ObjectVersion version, CancellationToken cancellationToken)
    {
        var committed = version.StorageLocations
            .Where(x => x.ReplicaState == BlobReplicaState.Committed)
            .ToList();
        if (committed.Count == 0)
            committed = version.StorageLocations.ToList();

        var local = committed.FirstOrDefault(x => string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal));
        if (local is not null)
        {
            var localStream = await localStorage.OpenReadAsync(local.PhysicalPath, cancellationToken);
            if (localStream is not null) return localStream;
        }

        if (!IsClusterEnabled) return null;

        var remoteLocations = committed
            .Where(x => !string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal))
            .ToList();
        if (remoteLocations.Count == 0) return null;

        var nodes = await LoadReachableNodeMapAsync(remoteLocations.Select(x => x.NodeId), cancellationToken);
        foreach (var location in remoteLocations)
        {
            if (!nodes.TryGetValue(location.NodeId, out var endpoint)) continue;
            try
            {
                var remoteStream = await peerClient.OpenContentReadAsync(endpoint, location.PhysicalPath, version.Size, cancellationToken);
                if (remoteStream is not null) return remoteStream;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Peer read failed from node {NodeId} for {Path}; trying next replica.", location.NodeId, location.PhysicalPath);
            }
        }

        return null;
    }

    public async Task<Stream?> OpenNodeReadAsync(string nodeId, string physicalPath, CancellationToken cancellationToken)
    {
        if (string.Equals(nodeId, LocalNodeId, StringComparison.Ordinal))
            return await localStorage.OpenReadAsync(physicalPath, cancellationToken);

        var endpoints = await LoadReachableNodeMapAsync([nodeId], cancellationToken);
        if (!endpoints.TryGetValue(nodeId, out var endpoint)) return null;
        return await peerClient.OpenContentReadAsync(endpoint, physicalPath, null, cancellationToken);
    }

    public async Task<bool> ExistsOnAnyReplicaAsync(ObjectVersion version, CancellationToken cancellationToken)
    {
        var committed = version.StorageLocations
            .Where(x => x.ReplicaState == BlobReplicaState.Committed)
            .ToList();

        var local = committed.FirstOrDefault(x => string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal));
        if (local is not null && await localStorage.ExistsAsync(local.PhysicalPath, cancellationToken))
            return true;

        if (!IsClusterEnabled) return false;

        var remoteLocations = committed.Where(x => !string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal)).ToList();
        var endpoints = await LoadReachableNodeMapAsync(remoteLocations.Select(x => x.NodeId), cancellationToken);
        foreach (var location in remoteLocations)
        {
            if (!endpoints.TryGetValue(location.NodeId, out var endpoint)) continue;
            try
            {
                if (await peerClient.ExistsAsync(endpoint, location.PhysicalPath, cancellationToken))
                    return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Exists check failed on peer {NodeId} for {Path}.", location.NodeId, location.PhysicalPath);
            }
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
        var distinctNodes = nodeIds.Count == 0
            ? [LocalNodeId]
            : nodeIds.Distinct(StringComparer.Ordinal).ToList();
        var deleted = new List<string>();
        var unreachable = new List<string>();
        var anyExisted = false;

        var remoteNodeIds = distinctNodes.Where(x => !string.Equals(x, LocalNodeId, StringComparison.Ordinal)).ToList();
        var endpoints = remoteNodeIds.Count > 0
            ? await LoadReachableNodeMapAsync(remoteNodeIds, cancellationToken)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var nodeId in distinctNodes)
        {
            if (string.Equals(nodeId, LocalNodeId, StringComparison.Ordinal))
            {
                var existed = await localStorage.ExistsAsync(physicalPath, cancellationToken);
                if (deleteSidecar) await localStorage.DeleteAsync(physicalPath + ".mt", cancellationToken);
                await localStorage.DeleteAsync(physicalPath, cancellationToken);
                anyExisted |= existed;
                deleted.Add(nodeId);
                continue;
            }

            if (!endpoints.TryGetValue(nodeId, out var endpoint))
            {
                unreachable.Add(nodeId);
                continue;
            }

            try
            {
                var response = await peerClient.DeleteBlobAsync(endpoint, physicalPath, deleteSidecar, cancellationToken);
                if (response is null)
                {
                    unreachable.Add(nodeId);
                }
                else
                {
                    anyExisted |= response.Existed;
                    deleted.Add(nodeId);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Delete failed on peer {NodeId} for {Path}; will queue pending deletion.", nodeId, physicalPath);
                unreachable.Add(nodeId);
            }
        }

        return new ClusterDeleteResult(deleted, unreachable, anyExisted);
    }

    public async Task<bool> DeleteFromNodeAsync(
        string nodeId,
        string physicalPath,
        bool deleteSidecar,
        CancellationToken cancellationToken)
    {
        if (string.Equals(nodeId, LocalNodeId, StringComparison.Ordinal))
        {
            if (deleteSidecar) await localStorage.DeleteAsync(physicalPath + ".mt", cancellationToken);
            await localStorage.DeleteAsync(physicalPath, cancellationToken);
            return true;
        }

        var endpoints = await LoadReachableNodeMapAsync([nodeId], cancellationToken);
        if (!endpoints.TryGetValue(nodeId, out var endpoint)) return false;

        try
        {
            var result = await peerClient.DeleteBlobAsync(endpoint, physicalPath, deleteSidecar, cancellationToken);
            return result is not null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Delete failed on node {NodeId} for {Path}.", nodeId, physicalPath);
            return false;
        }
    }

    public async Task<bool> PullReplicaAsync(
        string targetNodeId,
        string sourceNodeId,
        Guid bucketId,
        string physicalPath,
        string expectedBlobHash,
        ObjectVersionStorageMetadata? metadata,
        CancellationToken cancellationToken)
    {
        var endpoints = await LoadReachableNodeMapAsync([sourceNodeId, targetNodeId], cancellationToken);

        if (string.Equals(targetNodeId, LocalNodeId, StringComparison.Ordinal))
        {
            if (!endpoints.TryGetValue(sourceNodeId, out var sourceEndpoint)) return false;
            await using var rawStream = await peerClient.OpenRawReadAsync(sourceEndpoint, physicalPath, cancellationToken);
            if (rawStream is null) return false;
            await StorePulledLocallyAsync(physicalPath, rawStream, expectedBlobHash, metadata, cancellationToken);
            return true;
        }

        if (!endpoints.TryGetValue(targetNodeId, out var targetEndpoint)) return false;

        if (string.Equals(sourceNodeId, LocalNodeId, StringComparison.Ordinal))
        {
            await using var rawStream = await OpenLocalRawStreamAsync(physicalPath, cancellationToken);
            if (rawStream is null) return false;
            await peerClient.PutRawBlobAsync(targetEndpoint, physicalPath, rawStream, expectedBlobHash, cancellationToken);
            if (metadata is not null)
                await peerClient.WriteMetadataAsync(targetEndpoint, physicalPath, metadata, cancellationToken);
            return true;
        }

        if (!endpoints.TryGetValue(sourceNodeId, out var peerSourceEndpoint)) return false;
        var pullRequest = new PeerPullRequest(sourceNodeId, peerSourceEndpoint, bucketId, physicalPath, expectedBlobHash, metadata);
        return await peerClient.PullBlobAsync(targetEndpoint, pullRequest, cancellationToken);
    }

    private async Task StorePulledLocallyAsync(
        string physicalPath,
        Stream rawStream,
        string expectedBlobHash,
        ObjectVersionStorageMetadata? metadata,
        CancellationToken cancellationToken)
    {
        if (localStorage is IRawObjectStorage rawStorage)
        {
            await rawStorage.WriteRawAndVerifyAsync(physicalPath, rawStream, expectedBlobHash, cancellationToken);
        }
        else
        {
            var temp = physicalPath + ".pull-" + Guid.NewGuid().ToString("N");
            var stored = await localStorage.WriteAsync(temp, rawStream, cancellationToken);
            if (!string.Equals(stored.ETag, expectedBlobHash, StringComparison.OrdinalIgnoreCase))
            {
                await localStorage.DeleteAsync(temp, CancellationToken.None);
                throw new StorageContentHashMismatchException();
            }
            await localStorage.MoveAsync(temp, physicalPath, cancellationToken);
        }

        if (metadata is not null)
            await localStorage.WriteMetadataAsync(physicalPath, metadata, cancellationToken);
    }

    private async Task ReplicateToPeersAsync(
        IReadOnlyList<ClusterNode> remoteTargets,
        string localSourcePath,
        string targetPath,
        string expectedSha256,
        ConcurrentBag<BlobPlacement> placements,
        CancellationToken cancellationToken)
    {
        var tasks = remoteTargets.Select(async peer =>
        {
            try
            {
                await using var rawStream = await OpenLocalRawStreamAsync(localSourcePath, cancellationToken);
                if (rawStream is null) return;
                await peerClient.PutRawBlobAsync(peer.AdvertiseEndpoint, targetPath, rawStream, expectedSha256, cancellationToken);
                placements.Add(new BlobPlacement(peer.NodeId, targetPath, BlobReplicaState.Committed));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Peer replication failed to node {NodeId} ({Endpoint}) for {Path}.", peer.NodeId, peer.AdvertiseEndpoint, targetPath);
            }
        });

        await Task.WhenAll(tasks);
    }

    private async Task CleanupFailedWriteAsync(
        string physicalPath,
        IReadOnlyList<BlobPlacement> writtenPlacements,
        CancellationToken cancellationToken)
    {
        foreach (var placement in writtenPlacements)
        {
            var referenced = await db.ObjectVersionStorageLocations.IgnoreQueryFilters()
                .AnyAsync(x => x.NodeId == placement.NodeId && x.PhysicalPath == physicalPath, cancellationToken);
            if (referenced) continue;
            try { await DeleteFromNodeAsync(placement.NodeId, physicalPath, deleteSidecar: false, CancellationToken.None); }
            catch { /* Best-effort cleanup of failed quorum write */ }
        }
    }

    private async Task<(int DesiredReplicas, int MinWriteQuorum)> LoadReplicationPolicyAsync(CancellationToken cancellationToken)
    {
        var setting = await db.ClusterSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId, cancellationToken);
        var desired = Math.Clamp(setting?.DesiredReplicationFactor ?? 1, 1, 5);
        var quorum = Math.Clamp(setting?.MinWriteQuorum ?? 1, 1, desired);
        return (desired, quorum);
    }

    private async Task<List<ClusterNode>> SelectTargetNodesAsync(int desiredCount, long requiredBytes, CancellationToken cancellationToken)
    {
        var healthy = await db.ClusterNodes.AsNoTracking()
            .Where(x => x.Status == ClusterNodeStatus.Healthy)
            .ToListAsync(cancellationToken);

        var eligible = healthy
            .Where(x => string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(x.AdvertiseEndpoint))
            .Where(x => x.FreeBytes == 0 || x.FreeBytes >= requiredBytes)
            .ToList();

        var selected = new List<ClusterNode>(desiredCount);
        var usedDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var local = eligible.FirstOrDefault(x => string.Equals(x.NodeId, LocalNodeId, StringComparison.Ordinal));
        if (local is not null)
        {
            selected.Add(local);
            usedDomains.Add(local.FailureDomain);
            eligible.Remove(local);
        }

        // First pass: prefer distinct failure domains, ordered by free space descending.
        foreach (var node in eligible.OrderByDescending(x => x.FreeBytes).ToList())
        {
            if (selected.Count >= desiredCount) break;
            if (usedDomains.Add(node.FailureDomain))
            {
                selected.Add(node);
                eligible.Remove(node);
            }
        }

        // Second pass: fill remaining slots by free space descending.
        foreach (var node in eligible.OrderByDescending(x => x.FreeBytes))
        {
            if (selected.Count >= desiredCount) break;
            selected.Add(node);
        }

        return selected;
    }

    private async Task<Dictionary<string, string>> LoadEndpointMapAsync(IEnumerable<string> nodeIds, CancellationToken cancellationToken)
    {
        var ids = nodeIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return new Dictionary<string, string>(StringComparer.Ordinal);
        return await db.ClusterNodes.AsNoTracking()
            .Where(x => ids.Contains(x.NodeId) && x.AdvertiseEndpoint != "")
            .ToDictionaryAsync(x => x.NodeId, x => x.AdvertiseEndpoint, StringComparer.Ordinal, cancellationToken);
    }

    private async Task<Dictionary<string, string>> LoadReachableNodeMapAsync(IEnumerable<string> nodeIds, CancellationToken cancellationToken)
    {
        var ids = nodeIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return new Dictionary<string, string>(StringComparer.Ordinal);
        return await db.ClusterNodes.AsNoTracking()
            .Where(x => ids.Contains(x.NodeId) && x.Status != ClusterNodeStatus.Offline && x.AdvertiseEndpoint != "")
            .ToDictionaryAsync(x => x.NodeId, x => x.AdvertiseEndpoint, StringComparer.Ordinal, cancellationToken);
    }

    private Task<Stream?> OpenLocalRawStreamAsync(string path, CancellationToken cancellationToken) =>
        localStorage is IRawObjectStorage rawStorage
            ? rawStorage.OpenRawReadAsync(path, cancellationToken)
            : localStorage.OpenReadAsync(path, cancellationToken);

    private async Task SafeDeleteLocalAsync(string path)
    {
        try { await localStorage.DeleteAsync(path, CancellationToken.None); }
        catch { /* Best-effort local temp cleanup */ }
    }
}
